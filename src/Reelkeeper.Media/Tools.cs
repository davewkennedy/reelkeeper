// Project Reelkeeper: finding and running ffmpeg/ffprobe (owner: Dale). SDD 4.11, 4.13.
// Lookup order: REELKEEPER_FFMPEG_DIR (dev override), then <app folder>\tools (the bundled LGPL build),
// then PATH. Every process gets a hard timeout (30 s default) and is killed with its tree after it;
// output is read asynchronously so a chatty process can't deadlock on a full pipe.
using System.Diagnostics;
using System.Text;

namespace Reelkeeper.Media;

public sealed class ToolNotFoundException(string tool) :
    Exception($"{tool} not found: set {MediaTools.FfmpegDirVariable}, bundle it in the app's tools folder, or put it on PATH");

public static class ToolLocator
{
    /// <summary>Full path of ffmpeg / ffprobe ("ffmpeg" or "ffprobe"), or throws ToolNotFoundException.</summary>
    public static string Find(string tool, string? appDir = null)
    {
        var exe = OperatingSystem.IsWindows() ? tool + ".exe" : tool;
        var env = Environment.GetEnvironmentVariable(MediaTools.FfmpegDirVariable);
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(Path.Combine(env, exe))) return Path.Combine(env, exe);
        var bundled = Path.Combine(appDir ?? AppContext.BaseDirectory, "tools", exe);
        if (File.Exists(bundled)) return bundled;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            try
            {
                var p = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(p)) return p;
            }
            catch (ArgumentException) { /* a malformed PATH entry */ }
        }
        throw new ToolNotFoundException(tool);
    }
}

public sealed record ToolResult(int ExitCode, string StdOut, string StdErr, bool TimedOut);

public static class ToolRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Runs a tool with an argument list (no shell, no quoting problems). Never throws for the
    /// tool's own failure: inspect ExitCode / TimedOut. Cancellation kills the process.</summary>
    public static async Task<ToolResult> RunAsync(string exe, IEnumerable<string> args, TimeSpan? timeout,
                                                  CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (stdout) stdout.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (stderr) { if (stderr.Length < 64_000) stderr.AppendLine(e.Data); } };
        p.Start();
        try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (Exception) { /* not allowed: fine */ }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? DefaultTimeout);
        bool timedOut = false;
        try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (Exception) { /* already gone */ }
            try { p.WaitForExit(2000); } catch (Exception) { /* */ }
            cancellationToken.ThrowIfCancellationRequested();   // the caller cancelled: propagate
            timedOut = true;
        }
        if (!timedOut) p.WaitForExit();   // flush the async readers
        lock (stdout) lock (stderr)
            return new ToolResult(timedOut ? -1 : p.ExitCode, stdout.ToString(), stderr.ToString(), timedOut);
    }
}
