using System.Diagnostics;
using Reelkeeper.TestKit;
using Reelkeeper.TestKit.Core;
using Microsoft.Data.Sqlite;

namespace Reelkeeper.E2e.Tests;

/// <summary>NF-N-002: a crash during any operation never corrupts the catalog. The real reelkeeper.exe is
/// KILLED (TerminateProcess, no cleanup) at chosen points; the catalog is then opened and must pass
/// PRAGMA integrity_check and foreign_key_check, and the operation must be all or nothing.
/// (Real power loss is covered by SQLite's WAL + synchronous=FULL, SDD 4.13.)</summary>
public class CrashTests
{
    /// <summary>Open the catalog file like the product does (WAL recovery runs) and check it.</summary>
    internal static void AssertHealthy(string catalogFolder, string when)
    {
        var db = Path.Combine(catalogFolder, "catalog.reelkeeper");
        Assert.True(File.Exists(db), $"{when}: catalog.reelkeeper is gone");
        using var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        string One(string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; return Convert.ToString(cmd.ExecuteScalar()) ?? ""; }
        Assert.Equal("ok", One("PRAGMA integrity_check"));
        using var fk = c.CreateCommand();
        fk.CommandText = "PRAGMA foreign_key_check";
        using var r = fk.ExecuteReader();
        Assert.False(r.Read(), $"{when}: foreign_key_check reports a broken reference");
    }

    static long Scalar(string catalogFolder, string sql)
    {
        using var c = new SqliteConnection($"Data Source={Path.Combine(catalogFolder, "catalog.reelkeeper")};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    static void Kill(Process p)
    {
        try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        p.WaitForExit();
    }

    [IntegFact("NF-N-002")]
    public void KillingAnImportAtSeveralPointsLeavesACompleteSubsetAndARerunFinishesWithoutDuplicates()
    {
        using var videos = new TestEnv.TempDir("dr-crash-videos");
        var clips = Directory.GetFiles(TestEnv.FixturesDir, "DAY_*.MOV", SearchOption.AllDirectories).OrderBy(p => p).ToList();
        Assert.True(clips.Count >= 40, $"need the daily fixtures (found {clips.Count})");
        foreach (var f in clips) TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        using var cat = new Cat();
        cat.Create();

        var killed = 0;
        foreach (var delayMs in new[] { 2500, 6000, 11000 })
        {
            var p = Cli.Start(cat.Folder, "import", videos.Path, "--quiet", "--no-wait");
            Thread.Sleep(delayMs);
            if (!p.HasExited) { killed++; }
            Kill(p);
            AssertHealthy(cat.Folder, $"after a kill at {delayMs} ms");
            // every clip that IS there is complete (a kill never leaves a half-written clip), none is duplicated
            using var d = cat.Json("list", "--count", "5000");
            var items = d.RootElement.GetProperty("Items").EnumerateArray().ToList();
            Assert.All(items, i =>
            {
                Assert.False(string.IsNullOrEmpty(i.GetProperty("Path").GetString()));
                Assert.True(i.GetProperty("Duration").GetInt64() > 0, "a clip row without a duration");
            });
            Assert.Equal(items.Count, items.Select(i => i.GetProperty("Path").GetString()!.ToLowerInvariant()).Distinct().Count());
        }
        Assert.True(killed >= 1, "every import finished before the kill: the test never interrupted anything (raise the clip count)");

        // a re-run finishes the rest, with no duplicates
        var r = cat.Run(TimeSpan.FromMinutes(3), "import", videos.Path, "--json", "--quiet", "--no-wait");
        Assert.True(r.ExitCode == 0, $"the finishing import exited {r.ExitCode}: {Cat.Trim(r.All)}");
        Assert.Equal(clips.Count, cat.Total());
        AssertHealthy(cat.Folder, "after the finishing import");
    }

    [IntegFact("NF-N-002")]
    public void KillingA20kItemBatchTagIsAllOrNothing()
    {
        const int N = 20_000;
        using var tmp = new TestEnv.TempDir("dr-crash-batch");
        var master = tmp.Combine("master");
        var built = SyntheticCatalog.Build(master, N);
        Assert.Equal(N, built.Clips.Count);

        string[] Tag() => new[] { "keyword", "add", "Crash>Batch", "--folder", @"E:\Videos", "--yes" };

        // calibrate: how long does the whole batch take uninterrupted?
        var calib = tmp.Combine("calib");
        CopyDir(master, calib);
        var sw = Stopwatch.StartNew();
        var rc = Cli.Run(calib, TimeSpan.FromMinutes(3), Tag());
        var fullMs = sw.ElapsedMilliseconds;
        Assert.True(rc.ExitCode == 0, $"the uninterrupted batch tag exited {rc.ExitCode}: {Cat.Trim(rc.All)}");
        Assert.Equal(N, Scalar(calib, "SELECT COUNT(*) FROM item_keywords"));

        // kill at fractions of that time (the process start-up is part of it, so aim into the transaction)
        var outcomes = new List<long>();
        var interrupted = 0;
        foreach (var frac in new[] { 0.35, 0.55, 0.75, 0.9 })
        {
            var dir = tmp.Combine($"k{(int)(frac * 100)}");
            CopyDir(master, dir);
            var p = Cli.Start(dir, Tag());
            Thread.Sleep((int)(fullMs * frac));
            if (!p.HasExited) interrupted++;
            Kill(p);
            AssertHealthy(dir, $"after killing the batch tag at {frac:P0} of {fullMs} ms");
            var tagged = Scalar(dir, "SELECT COUNT(*) FROM item_keywords");
            outcomes.Add(tagged);
            Assert.True(tagged == 0 || tagged == N, $"a kill at {frac:P0} left {tagged} of {N} items tagged: a half-done batch");
        }
        Assert.True(interrupted >= 1, $"the batch finished before every kill (full run {fullMs} ms): nothing was interrupted");
        Assert.Contains(outcomes, o => o == 0 || o == N);
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            if (!f.EndsWith("catalog.lock", StringComparison.OrdinalIgnoreCase))
                TestEnv.CopyFile(f, Path.Combine(to, Path.GetRelativePath(from, f)));
    }
}
