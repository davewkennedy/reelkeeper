using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

/// <summary>Ctrl+C on the real reelkeeper.exe (CAT-F-007 "cancel", NF-N-002): the process is started on its OWN hidden
/// console, a real CTRL_C_EVENT is sent to that console, and the process must exit 130 with the catalog intact; a
/// re-run then finishes the rest without duplicates.
/// The event is sent by a separate PowerShell helper that attaches to the child's console, so the test host's own console
/// (if it has one) is never touched.</summary>
public class CtrlCTests
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessW(string? app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? cwd, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    const uint CREATE_NEW_CONSOLE = 0x10, CREATE_UNICODE_ENVIRONMENT = 0x400;
    const int STARTF_USESHOWWINDOW = 1;

    const string Sender = @"
param([int]$ChildPid, [string]$ReadyFile, [string]$GoFile)
Add-Type -TypeDefinition @'
using System; using System.Runtime.InteropServices;
public static class K {
  [DllImport(""kernel32.dll"")] public static extern bool FreeConsole();
  [DllImport(""kernel32.dll"", SetLastError = true)] public static extern bool AttachConsole(uint pid);
  [DllImport(""kernel32.dll"")] public static extern bool SetConsoleCtrlHandler(IntPtr h, bool add);
  [DllImport(""kernel32.dll"")] public static extern bool GenerateConsoleCtrlEvent(uint ev, uint group);
}
'@
[void][K]::FreeConsole()
if (-not [K]::AttachConsole([uint32]$ChildPid)) { [Console]::Error.WriteLine('AttachConsole error ' + [Runtime.InteropServices.Marshal]::GetLastWin32Error()); exit 7 }
[void][K]::SetConsoleCtrlHandler([IntPtr]::Zero, $true)   # this helper ignores the event itself
Set-Content -Path $ReadyFile -Value 'ready'                 # attached: the test may start its clock
$t = [Diagnostics.Stopwatch]::StartNew()
while (-not (Test-Path $GoFile)) { if ($t.Elapsed.TotalSeconds -gt 120) { exit 9 }; Start-Sleep -Milliseconds 20 }
if (-not [K]::GenerateConsoleCtrlEvent(1, 0)) { exit 8 }  # CTRL_BREAK_EVENT (a CTRL_C_EVENT is dropped when the test host itself runs with Ctrl+C ignored, which children inherit); .NET raises CancelKeyPress for both
Start-Sleep -Milliseconds 700
exit 0
";

    sealed class Child : IDisposable
    {
        public IntPtr Handle; public int Pid;
        public void Dispose() { if (Handle != IntPtr.Zero) { CloseHandle(Handle); Handle = IntPtr.Zero; } }
        public bool WaitExit(int ms, out uint code) { code = 0; if (WaitForSingleObject(Handle, (uint)ms) != 0) return false; GetExitCodeProcess(Handle, out code); return true; }
        public void Kill() => TerminateProcess(Handle, 99);
    }

    static Child StartOnOwnConsole(string catalog, params string[] args)
    {
        var cmd = new StringBuilder($"\"{Cli.Exe}\" --catalog \"{catalog}\"");
        foreach (var a in args) cmd.Append(" \"").Append(a).Append('"');
        // the child's environment: ours without REELKEEPER_CATALOG (the catalog comes only from --catalog)
        var env = new StringBuilder();
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (!string.Equals((string)e.Key, "REELKEEPER_CATALOG", StringComparison.OrdinalIgnoreCase)) env.Append((string)e.Key).Append('=').Append((string?)e.Value).Append('\0');
        env.Append('\0');
        var envPtr = Marshal.StringToHGlobalUni(env.ToString());
        try
        {
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), dwFlags = STARTF_USESHOWWINDOW, wShowWindow = 0 /* SW_HIDE */ };
            if (!CreateProcessW(null, cmd, IntPtr.Zero, IntPtr.Zero, false, CREATE_NEW_CONSOLE | CREATE_UNICODE_ENVIRONMENT, envPtr, TestEnv.RepoRoot, ref si, out var pi))
                throw new InvalidOperationException("CreateProcess failed: " + Marshal.GetLastWin32Error());
            CloseHandle(pi.hThread);
            return new Child { Handle = pi.hProcess, Pid = pi.dwProcessId };
        }
        finally { Marshal.FreeHGlobal(envPtr); }
    }

    /// <summary>Starts the helper, which attaches to the child's console and waits for the go file, so the event
    /// goes out the instant the test wants it (PowerShell's own start-up takes seconds).</summary>
    sealed class CtrlCSender : IDisposable
    {
        readonly TestEnv.TempDir dir = new("dr-ctrlc");
        readonly Process helper;
        public CtrlCSender(int childPid)
        {
            var ps1 = dir.Combine("send.ps1");
            File.WriteAllText(ps1, Sender);
            helper = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{ps1}\" -ChildPid {childPid} -ReadyFile \"{dir.Combine("ready")}\" -GoFile \"{dir.Combine("go")}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            helper.OutputDataReceived += (_, _) => { }; helper.ErrorDataReceived += (_, _) => { };
            helper.BeginOutputReadLine(); helper.BeginErrorReadLine();
            var sw = Stopwatch.StartNew();
            while (!File.Exists(dir.Combine("ready")))
            {
                if (helper.HasExited) Assert.Fail($"the Ctrl+C helper exited {helper.ExitCode} before it was ready (7 = could not attach to the child's console)");
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(60), "the Ctrl+C helper never became ready");
                Thread.Sleep(20);
            }
        }
        public void Send()
        {
            File.WriteAllText(dir.Combine("go"), "go");
            Assert.True(helper.WaitForExit(30_000), "the Ctrl+C helper did not finish");
            // the helper shares the console, so a break event ends it too (STATUS_CONTROL_C_EXIT): that is fine; 8 = the event was refused
            Assert.True(helper.ExitCode is 0 or unchecked((int)0xC000013A), $"the Ctrl+C helper exited {helper.ExitCode} (8 = event refused)");
        }
        public void Dispose() { try { if (!helper.HasExited) helper.Kill(); } catch (InvalidOperationException) { } helper.Dispose(); dir.Dispose(); }
    }

    [CliFact("NF-N-002,CAT-F-007")]
    public void CtrlCDuringAnImportExits130LeavesTheCatalogIntactAndARerunFinishes()
    {
        using var videos = new TestEnv.TempDir("dr-ctrlc-videos");
        var clips = Directory.GetFiles(TestEnv.FixturesDir, "DAY_*.MOV", SearchOption.AllDirectories).OrderBy(p => p).ToList();
        Assert.True(clips.Count >= 40, $"need the daily fixtures (found {clips.Count})");
        foreach (var f in clips) TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        using var cat = new Cat();
        cat.Create();

        using var child = StartOnOwnConsole(cat.Folder, "import", videos.Path, "--quiet", "--no-wait");
        using var sender = new CtrlCSender(child.Pid);
        Thread.Sleep(2500);                                       // well into the import
        Assert.False(child.WaitExit(0, out _), "the import finished before Ctrl+C: nothing to cancel (raise the clip count)");
        sender.Send();
        if (!child.WaitExit(60_000, out var code)) { child.Kill(); Assert.Fail("reelkeeper.exe did not exit within 60 s of Ctrl+C"); }
        Assert.True(code == 130, $"exit code after Ctrl+C was {code}, expected 130");
        CrashTests.AssertHealthy(cat.Folder, "after Ctrl+C");
        var some = cat.Total();
        Assert.InRange(some, 0, clips.Count - 1);                // an interrupted run does not claim to have finished

        // a re-run finishes the rest, no duplicates
        var r = cat.Run(TimeSpan.FromMinutes(3), "import", videos.Path, "--json", "--quiet", "--no-wait");
        Assert.True(r.ExitCode == 0, $"the finishing import exited {r.ExitCode}: {Cat.Trim(r.All)}");
        Assert.Equal(clips.Count, cat.Total());
        CrashTests.AssertHealthy(cat.Folder, "after the finishing import");
    }
}
