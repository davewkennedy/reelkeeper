using System.Diagnostics;
using System.Text.Json;

namespace Reelkeeper.TestKit;

/// <summary>Black-box runs of the real reelkeeper command-line tool (the built
/// reelkeeper.exe under src/Reelkeeper.Cli/bin). Exit codes per SDD 4.12/4.13:
/// 0 ok, 4 import finished with failed files, 5 catalog locked, 130 cancelled.
/// Reference Reelkeeper.Cli from the test project (ReferenceOutputAssembly=false)
/// so the tool is built before the tests run.</summary>
public static class Cli
{
    /// <summary>The newest built reelkeeper.exe, or a failure that says to build it.</summary>
    public static string Exe
    {
        get
        {
            var bin = Path.Combine(TestEnv.RepoRoot, "src", "Reelkeeper.Cli", "bin");
            var found = Directory.Exists(bin)
                ? Directory.GetFiles(bin, "reelkeeper.exe", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            return found ?? throw new FileNotFoundException(
                "reelkeeper.exe is not built: build src/Reelkeeper.Cli first (reference it from the test project)");
        }
    }

    public sealed record Result(int ExitCode, string Stdout, string Stderr, bool TimedOut)
    {
        /// <summary>Stdout parsed as JSON (only meaningful with --json: stdout carries JSON only).</summary>
        public JsonDocument Json() => JsonDocument.Parse(Stdout);
        public string All => Stdout + Stderr;
    }

    /// <summary>Environment for a CLI run: the catalog comes ONLY from --catalog
    /// (a stray REELKEEPER_CATALOG must not leak in); FFmpeg is found as in
    /// production (REELKEEPER_FFMPEG_DIR, then the app's tools folder, then PATH).</summary>
    static Dictionary<string, string?> Env(string? catalog) =>
        new() { ["REELKEEPER_CATALOG"] = catalog };          // null = removed from the child's environment

    /// <summary>Run to completion: reelkeeper --catalog DIR args... (add "--json" yourself).</summary>
    public static Result Run(string? catalog, params string[] args) =>
        Run(catalog, TimeSpan.FromMinutes(5), args);

    public static Result Run(string? catalog, TimeSpan timeout, params string[] args) =>
        RunWith(Exe, null, catalog, timeout, args);

    /// <summary>Run a specific reelkeeper.exe (e.g. the crash-hook build) with extra environment variables.</summary>
    public static Result RunWith(string exe, IDictionary<string, string?>? extraEnv, string? catalog, TimeSpan timeout, params string[] args)
    {
        var all = catalog != null ? new[] { "--catalog", catalog }.Concat(args) : args;
        var env = Env(catalog);
        if (extraEnv != null) foreach (var (k, v) in extraEnv) env[k] = v;
        var r = TestEnv.Run(exe, all, workDir: TestEnv.RepoRoot, timeoutMs: (int)timeout.TotalMilliseconds, env: env);
        return new Result(r.ExitCode, r.Stdout, r.Stderr, r.TimedOut);
    }

    /// <summary>Start a CLI process and leave it running (crash, lock and
    /// network tests). The caller owns the process: kill it and dispose it.</summary>
    public static Process Start(string? catalog, params string[] args)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            WorkingDirectory = TestEnv.RepoRoot,
        };
        if (catalog != null) { psi.ArgumentList.Add("--catalog"); psi.ArgumentList.Add(catalog); }
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in Env(catalog)) { if (v == null) psi.Environment.Remove(k); else psi.Environment[k] = v; }
        var p = Process.Start(psi)!;
        p.StandardInput.Close();
        p.OutputDataReceived += (_, _) => { };      // drain so the child never blocks on a full pipe
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }
}
