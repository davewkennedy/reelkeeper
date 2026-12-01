using System.Diagnostics;
using System.Text;

namespace Reelkeeper.TestKit;

/// <summary>Where things are, a temp folder that cleans itself up, and a
/// small process runner for CLI end-to-end tests.</summary>
public static class TestEnv
{
    static string? _root;

    /// <summary>The repo root: the folder holding docs/SRS.txt, found by
    /// walking up from the test binaries (or REELKEEPER_ROOT).</summary>
    public static string RepoRoot
    {
        get
        {
            if (_root != null) return _root;
            var env = Environment.GetEnvironmentVariable("REELKEEPER_ROOT");
            if (!string.IsNullOrEmpty(env)) return _root = env;
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "docs", "SRS.txt")))
                    return _root = d.FullName;
            throw new InvalidOperationException(
                "repo root (docs/SRS.txt) not found above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>Generated test videos (tools/fixtures output). Tests that need
    /// them call this and Assert on missing fixtures with a clear message;
    /// they never silently skip.</summary>
    public static string FixturesDir =>
        Environment.GetEnvironmentVariable("REELKEEPER_FIXTURES")
        ?? Path.Combine(RepoRoot, "tools", "fixtures", "out");

    /// <summary>Copy a file and make the copy writable: File.Copy keeps the READ-ONLY attribute of the source, and
    /// test-all hands the tests a read-only fixture copy.</summary>
    public static void CopyFile(string source, string destination, bool overwrite = false)
    {
        if (overwrite && File.Exists(destination)) File.SetAttributes(destination, FileAttributes.Normal);
        File.Copy(source, destination, overwrite);
        File.SetAttributes(destination, FileAttributes.Normal);
    }

    /// <summary>A fresh empty folder under the system temp, deleted on Dispose.</summary>
    public sealed class TempDir : IDisposable
    {
        public string Path { get; }
        public TempDir(string prefix = "reelkeeper-test")
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                $"{prefix}-{Guid.NewGuid():N}"[..(prefix.Length + 13)]);
            Directory.CreateDirectory(Path);
        }
        public string Combine(params string[] parts) =>
            System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { /* a still-open file: leave it for the OS */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    public sealed record ProcResult(int ExitCode, string Stdout, string Stderr, bool TimedOut)
    {
        public string All => Stdout + Stderr;
    }

    /// <summary>Run a program, capture output, kill it on timeout.</summary>
    public static ProcResult Run(string exe, IEnumerable<string> args,
        string? workDir = null, int timeoutMs = 120_000,
        IDictionary<string, string?>? env = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (workDir != null) psi.WorkingDirectory = workDir;
        if (env != null) foreach (var (k, v) in env) { if (v == null) psi.Environment.Remove(k); else psi.Environment[k] = v; }   // null = unset
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var so = new StringBuilder();
        var se = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (so) so.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (se) se.AppendLine(e.Data); };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var timedOut = !p.WaitForExit(timeoutMs);
        if (timedOut)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            p.WaitForExit();
        }
        else p.WaitForExit();   // flush the async readers
        return new ProcResult(timedOut ? -1 : p.ExitCode, so.ToString(), se.ToString(), timedOut);
    }
}
