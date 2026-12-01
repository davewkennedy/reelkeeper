using System.Text.Json;
using Reelkeeper.Catalog;
using Reelkeeper.Core.Model;
using Reelkeeper.Testing;
using Reelkeeper.TestKit;
using Reelkeeper.TestKit.Core;

namespace Reelkeeper.E2e.Tests;

/// <summary>NF-N-002, deterministic: a reelkeeper.exe built with the crash hooks dies (FailFast: no cleanup, no
/// rollback) right after the n-th SQL write statement inside a transaction or a migration. After every crash the
/// catalog must pass integrity_check and foreign_key_check and the operation must be all or nothing.</summary>
public class HookedCrashTests(HookedBuild hooked) : IClassFixture<HookedBuild>
{
    const int FailFastExit = -2146232797;      // what Environment.FailFast leaves behind (Bill)

    static void AssertCrashed(Cli.Result r, string what) =>
        Assert.True(r.ExitCode == FailFastExit, $"{what}: expected the crash hook to kill the process (exit {FailFastExit}), got {r.ExitCode}: {Cat.Trim(r.All)}");

    [IntegFact("NF-N-002")]
    public void AnImportKilledInsideATransactionLeavesACompleteSubsetAndTheRerunFinishes()
    {
        using var videos = new TestEnv.TempDir("dr-hk-videos");
        var clips = Directory.GetFiles(TestEnv.FixturesDir, "DAY_*.MOV", SearchOption.AllDirectories).OrderBy(p => p).ToList();
        Assert.True(clips.Count >= 40, $"need the daily fixtures (found {clips.Count})");
        foreach (var f in clips) TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        using var cat = new Cat();
        cat.Create();
        foreach (var n in new[] { 3, 12, 40 })
        {
            var r = hooked.Run(n, cat.Folder, "import", videos.Path, "--quiet", "--no-wait");
            AssertCrashed(r, $"import with a crash after statement {n}");
            CrashTests.AssertHealthy(cat.Folder, $"after the crash at statement {n}");
            using var d = cat.Json("list", "--count", "5000");
            var items = d.RootElement.GetProperty("Items").EnumerateArray().ToList();
            Assert.All(items, i => Assert.True(i.GetProperty("Duration").GetInt64() > 0, "a half-written clip"));
            Assert.Equal(items.Count, items.Select(i => i.GetProperty("Path").GetString()!.ToLowerInvariant()).Distinct().Count());
        }
        var fin = cat.Run(TimeSpan.FromMinutes(3), "import", videos.Path, "--json", "--quiet", "--no-wait");
        Assert.True(fin.ExitCode == 0, $"the finishing import exited {fin.ExitCode}: {Cat.Trim(fin.All)}");
        Assert.Equal(clips.Count, cat.Total());
        CrashTests.AssertHealthy(cat.Folder, "after the finishing import");
    }

    [IntegFact("NF-N-002")]
    public void ABatchTagOf20000ItemsKilledInsideItsTransactionLeavesNoneTagged()
    {
        const int N = 20_000;
        using var tmp = new TestEnv.TempDir("dr-hk-batch");
        var master = tmp.Combine("master");
        SyntheticCatalog.Build(master, N);
        string[] tag = { "keyword", "add", "Crash>Batch", "--folder", @"E:\Videos", "--yes" };
        foreach (var n in new[] { 2, 10, 40 })       // each 500-id chunk is about 3 statements: these land deep inside
        {
            var dir = tmp.Combine($"k{n}");
            CopyDir(master, dir);
            AssertCrashed(hooked.Run(n, dir, tag), $"batch tag with a crash after statement {n}");
            CrashTests.AssertHealthy(dir, $"after the crash at statement {n}");
            // killed inside the transaction: ALL rolled back, none tagged (never a partial batch)
            Assert.Equal(0, Scalar(dir, "SELECT COUNT(*) FROM item_keywords"));
            // the same command, uninterrupted, then tags every item
            var again = Cli.Run(dir, TimeSpan.FromMinutes(3), tag);
            Assert.True(again.ExitCode == 0, $"re-running the batch exited {again.ExitCode}: {Cat.Trim(again.All)}");
            Assert.Equal(N, Scalar(dir, "SELECT COUNT(*) FROM item_keywords"));
        }
    }

    sealed record TripInfo(string Name, int Count);

    static List<TripInfo> TripsOf(string catalog)
    {
        var r = Cli.Run(catalog, "trips", "list", "--json");
        Assert.True(r.ExitCode == 0, $"trips list exited {r.ExitCode}: {Cat.Trim(r.All)}");
        using var d = r.Json();
        return d.RootElement.EnumerateArray().Select(t => new TripInfo(t.GetProperty("Name").GetString()!, t.GetProperty("ClipCount").GetInt32()))
            .OrderBy(t => t.Name).ToList();
    }

    /// <summary>A 20,000-clip catalog with two accepted trips of 3,000 clips (A, B) and one of 6,000 (Big).</summary>
    static string BuildTripCatalog(TestEnv.TempDir tmp)
    {
        var master = tmp.Combine("master");
        var built = SyntheticCatalog.Build(master, 20_000);
        using var store = new SqliteCatalogFactory(new FakeClock(new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc))).Open(master, readOnlyIfLocked: false);
        var ids = built.Clips.ToList();
        store.AddTrip("Trip A", TripStatus.Accepted, ids.Take(3000).ToList());
        store.AddTrip("Trip B", TripStatus.Accepted, ids.Skip(3000).Take(3000).ToList());
        store.AddTrip("Trip Big", TripStatus.Accepted, ids.Skip(6000).Take(6000).ToList());
        return master;
    }

    [IntegFact("NF-N-002")]
    public void ATripMergeKilledInsideItsTransactionIsAllOrNothing()
    {
        using var tmp = new TestEnv.TempDir("dr-hk-merge");
        var master = BuildTripCatalog(tmp);
        foreach (var n in new[] { 1, 3, 8 })
        {
            var dir = tmp.Combine($"m{n}");
            CopyDir(master, dir);
            var before = TripsOf(dir);
            var a = TripId(dir, "Trip A"); var b = TripId(dir, "Trip B");
            AssertCrashed(hooked.Run(n, dir, "trips", "merge", a.ToString(), b.ToString(), "--name", "Merged"), $"merge with a crash after statement {n}");
            CrashTests.AssertHealthy(dir, $"after the merge crash at statement {n}");
            Assert.Equal(before, TripsOf(dir));                     // rolled back: both trips exactly as before
            var done = Cli.Run(dir, "trips", "merge", a.ToString(), b.ToString(), "--name", "Merged", "--json");
            Assert.True(done.ExitCode == 0, $"the uninterrupted merge exited {done.ExitCode}: {Cat.Trim(done.All)}");
            Assert.Contains(TripsOf(dir), t => t.Name == "Merged" && t.Count == 6000);
        }
    }

    [IntegFact("NF-N-002")]
    public void ATripSplitKilledInsideItsTransactionIsAllOrNothing()
    {
        using var tmp = new TestEnv.TempDir("dr-hk-split");
        var master = BuildTripCatalog(tmp);
        foreach (var n in new[] { 1, 3, 8 })
        {
            var dir = tmp.Combine($"s{n}");
            CopyDir(master, dir);
            var before = TripsOf(dir);
            var big = TripId(dir, "Trip Big");
            AssertCrashed(hooked.Run(n, dir, "trips", "split", big.ToString(), "--at", "2023-01-01T00:00:00"), $"split with a crash after statement {n}");
            CrashTests.AssertHealthy(dir, $"after the split crash at statement {n}");
            Assert.Equal(before, TripsOf(dir));                     // rolled back: one trip of 6,000, nothing half-split
            var done = Cli.Run(dir, "trips", "split", big.ToString(), "--at", "2023-01-01T00:00:00", "--json");
            Assert.True(done.ExitCode == 0, $"the uninterrupted split exited {done.ExitCode}: {Cat.Trim(done.All)}");
            var after = TripsOf(dir);
            Assert.Equal(before.Sum(t => t.Count), after.Sum(t => t.Count));      // no clip lost or duplicated across the two halves
            Assert.True(after.Count == before.Count + 1, $"expected one more trip after the split, had {before.Count} now {after.Count}");
        }
    }

    [IntegFact("NF-N-002")]
    public void AMigrationKilledMidwayLeavesAHealthyCatalogAndABackupAndTheNextOpenMigrates()
    {
        using var tmp = new TestEnv.TempDir("dr-hk-migrate");
        var folder2 = tmp.Combine("old2");
        hooked.CreateV1Catalog(folder2);
        AssertCrashed(hooked.Run(1, folder2, "catalog", "info", "--json"), "open of a schema-1 catalog with a crash after statement 1");
        CrashTests.AssertHealthy(folder2, "after the crash inside the migration");
        var backups = Directory.Exists(Path.Combine(folder2, "backups")) ? Directory.GetFiles(Path.Combine(folder2, "backups")) : Array.Empty<string>();
        Assert.True(backups.Length >= 1, "no backup was made before the migration (SDD 4.13)");
        var next = Cli.Run(folder2, "catalog", "info", "--json");
        Assert.True(next.ExitCode == 0, $"the next open exited {next.ExitCode}: {Cat.Trim(next.All)}");
        using var d = next.Json();
        Assert.Equal(2, d.RootElement.GetProperty("Info").GetProperty("SchemaVersion").GetInt32());     // it migrated to v2 after the crash
    }

    static long TripId(string catalog, string name)
    {
        using var d = Cli.Run(catalog, "trips", "list", "--json").Json();
        return d.RootElement.EnumerateArray().Single(t => t.GetProperty("Name").GetString() == name).GetProperty("Id").GetInt64();
    }

    static long Scalar(string folder, string sql)
    {
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(folder, "catalog.reelkeeper")};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    static void CopyDir(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
        foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            if (!f.EndsWith("catalog.lock", StringComparison.OrdinalIgnoreCase)) TestEnv.CopyFile(f, Path.Combine(to, Path.GetRelativePath(from, f)));
    }
}
