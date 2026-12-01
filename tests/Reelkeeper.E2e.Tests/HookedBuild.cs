using System.Diagnostics;
using System.Reflection;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

/// <summary>A reelkeeper.exe built WITH the NF-N-002 crash hooks (-p:ReelkeeperTestHooks=true, Debug: the hooks
/// refuse to build in Release). Built once from a COPY of the sources in a temp folder, so the hook code never
/// lands in the shared tree's bin/obj. With REELKEEPER_TEST_HOOKS=1 and REELKEEPER_CRASH_AFTER=n the process dies
/// (Environment.FailFast: no cleanup, no rollback) right after the n-th SQL write statement inside a
/// transaction or a migration.</summary>
public sealed class HookedBuild : IDisposable
{
    readonly TestEnv.TempDir _tmp = new("dr-hooked");
    public string Exe { get; }
    public string CatalogDll { get; }

    public HookedBuild()
    {
        var root = TestEnv.RepoRoot;
        var work = _tmp.Combine("src-copy");
        foreach (var f in new[] { "Directory.Build.props", "Directory.Packages.props", "global.json" })
            if (File.Exists(Path.Combine(root, f))) { Directory.CreateDirectory(work); TestEnv.CopyFile(Path.Combine(root, f), Path.Combine(work, f)); }
        CopySources(Path.Combine(root, "src"), Path.Combine(work, "src"));
        var outDir = _tmp.Combine("hooked");
        var r = TestEnv.Run("dotnet", new[] { "build", Path.Combine(work, "src", "Reelkeeper.Cli", "Reelkeeper.Cli.csproj"),
            "-c", "Debug", "-p:ReelkeeperTestHooks=true", "-o", outDir, "--nologo", "-v", "q" }, work, timeoutMs: 600_000);
        Exe = Path.Combine(outDir, "reelkeeper.exe");
        CatalogDll = Path.Combine(outDir, "Reelkeeper.Catalog.dll");
        Assert.True(File.Exists(Exe) && r.ExitCode == 0, $"the hooked build failed (exit {r.ExitCode}): {Cat.Trim(r.All)}");
        // belt and braces: the hook symbol IS in this build (and the tests would be vacuous without it)
        Assert.Contains("REELKEEPER_CRASH_AFTER", System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(CatalogDll)));
    }

    static void CopySources(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from))
        {
            var name = Path.GetFileName(d);
            if (name is "bin" or "obj") continue;
            CopySources(d, Path.Combine(to, name));
        }
        foreach (var f in Directory.GetFiles(from)) TestEnv.CopyFile(f, Path.Combine(to, Path.GetFileName(f)), overwrite: true);
    }

    public Dictionary<string, string?> Crash(int after) => new() { ["REELKEEPER_TEST_HOOKS"] = "1", ["REELKEEPER_CRASH_AFTER"] = after.ToString() };

    public Cli.Result Run(int crashAfter, string catalog, params string[] args) =>
        Cli.RunWith(Exe, Crash(crashAfter), catalog, TimeSpan.FromMinutes(5), args);

    /// <summary>Schema-1 catalog via the hooked Reelkeeper.Catalog.dll (TestHooks.CreateV1Catalog).</summary>
    public void CreateV1Catalog(string folder)
    {
        // an isolated load context: the default one already holds the NON-hooked Reelkeeper.Catalog (same identity)
        var alc = new System.Runtime.Loader.AssemblyLoadContext("hooked-catalog", isCollectible: true);
        try
        {
            var asm = alc.LoadFromAssemblyPath(CatalogDll);
            var hooks = asm.GetType("Reelkeeper.Catalog.TestHooks") ?? throw new InvalidOperationException("TestHooks is not in the hooked Reelkeeper.Catalog.dll");
            hooks.GetMethod("CreateV1Catalog")!.Invoke(null, new object[] { folder });
        }
        finally { alc.Unload(); }
    }

    public void Dispose() => _tmp.Dispose();
}
