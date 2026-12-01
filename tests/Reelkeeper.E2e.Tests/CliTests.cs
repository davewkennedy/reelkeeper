using System.Security.Cryptography;
using System.Text.Json;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

/// <summary>Black-box runs of reelkeeper.exe (exit codes per SDD 4.12/4.13: 0 ok, 2 usage/refused, 3 error,
/// 4 import had failed files, 5 catalog locked, 130 cancelled).</summary>
[Collection("full-import")]
public class ImportTests(FullImportFixture fx)
{
    static int Added(JsonDocument d) => d.RootElement.GetProperty("Report").GetProperty("Added").GetInt32();

    [CliFact("CAT-F-002,CAT-F-005")]
    public void ImportAddsEveryVideoAndReportsTheBrokenFilesAtTheEnd()
    {
        // 4 = the import finished but some files failed; it did not stop at the first bad file
        Assert.True(fx.Import.ExitCode == 4, $"import exit {fx.Import.ExitCode}: {Cat.Trim(fx.Import.All)}");
        var rep = fx.Report.RootElement.GetProperty("Report");
        Assert.True(rep.GetProperty("Added").GetInt32() >= 80, $"only {rep.GetProperty("Added").GetInt32()} clips added");
        var failed = rep.GetProperty("Errors").EnumerateArray().Select(e => Path.GetFileName(e.GetProperty("Path").GetString()!)).ToList();
        Assert.Contains("broken_truncated.mp4", failed);
        Assert.Contains("not_a_video.mp4", failed);
        Assert.Equal(fx.Catalog.Total(), rep.GetProperty("Added").GetInt32());     // every good file is in the catalog
    }

    [IntegFact("CAT-F-002")]
    public void ImportWalksSubfoldersAndRecordsWhatTheRealFfprobeReads()
    {
        var all = fx.Catalog.ItemIds();
        Assert.True(all.Count >= 80);
        using var d = fx.Catalog.Json("list", "--count", "5000");
        var items = d.RootElement.GetProperty("Items").EnumerateArray().ToList();
        Assert.Contains(items, i => i.GetProperty("Path").GetString()!.Contains("\\daily\\", StringComparison.OrdinalIgnoreCase));  // a subfolder
        Assert.All(items, i =>
        {
            Assert.True(i.GetProperty("Duration").GetInt64() > 0, "a clip without a duration");
            Assert.True(i.GetProperty("Width").GetInt32() > 0 && i.GetProperty("Height").GetInt32() > 0);
        });
    }

    [CliFact("CAT-F-004")]
    public void ImportingTheSameFolderAgainAddsNothingAndDuplicatesNothing()
    {
        var before = fx.Catalog.Total();
        var r = fx.Catalog.Run(TimeSpan.FromMinutes(10), "import", fx.Folder, "--json", "--quiet", "--no-wait");
        Assert.True(r.ExitCode == 4, $"re-import exit {r.ExitCode}: {Cat.Trim(r.All)}");      // the same two files still fail
        using var d = r.Json();
        var rep = d.RootElement.GetProperty("Report");
        Assert.Equal(0, rep.GetProperty("Added").GetInt32());
        Assert.Equal(before, rep.GetProperty("Unchanged").GetInt32());
        Assert.Equal(before, fx.Catalog.Total());
    }

    [CliFact("CAT-F-001")]
    public void CatalogsAreCreatedOpenedAndSwitchedByFolder()
    {
        using var a = new Cat("a");
        using var b = new Cat("b");
        a.Create(); b.Create();
        using var ia = a.Json("catalog", "info");
        using var ib = b.Json("catalog", "info");
        var fa = ia.RootElement.GetProperty("Info").GetProperty("Folder").GetString();
        var fb = ib.RootElement.GetProperty("Info").GetProperty("Folder").GetString();
        Assert.NotEqual(fa, fb);
        Assert.Equal(0, ia.RootElement.GetProperty("Clips").GetInt32());
        // no implicit default: without --catalog (and no REELKEEPER_CATALOG) the CLI refuses rather than guessing
        var none = Cli.Run(null, "catalog", "info");
        Assert.NotEqual(0, none.ExitCode);
        Assert.Contains("catalog", none.All, StringComparison.OrdinalIgnoreCase);
        // creating over an existing catalog is refused
        var again = Cli.Run(null, "catalog", "create", a.Folder);
        Assert.NotEqual(0, again.ExitCode);
    }
}

public class OrganizeAndDateTests(SmallCatalogFixture fx) : IClassFixture<SmallCatalogFixture>
{
    Cat C => fx.Catalog;

    JsonElement Item(JsonDocument d) => d.RootElement.GetProperty("Item");

    [CliFact("ORG-F-001")]
    public void RatingFlagAndColorLabelAreSetAndKept()
    {
        var id = fx.Ids[0].ToString();
        C.Json("rate", "4", id).Dispose();
        C.Json("flag", "pick", id).Dispose();
        C.Json("label", "green", id).Dispose();
        using var d = C.Show(fx.Ids[0]);
        Assert.Equal(4, Item(d).GetProperty("Rating").GetInt32());
        Assert.Equal("Pick", Item(d).GetProperty("Flag").GetString());
        Assert.Equal("Green", Item(d).GetProperty("Label").GetString());
        var bad = C.Run("rate", "6", id);                  // out of range is refused, nothing changes
        Assert.NotEqual(0, bad.ExitCode);
        using var again = C.Show(fx.Ids[0]);
        Assert.Equal(4, Item(again).GetProperty("Rating").GetInt32());
    }

    [CliFact("ORG-F-002")]
    public void TitleAndCaptionAreSetAndCleared()
    {
        var id = fx.Ids[1].ToString();
        C.Json("title", "Sunset at the beach", id).Dispose();
        C.Json("caption", "Family on the pier", id).Dispose();
        using (var d = C.Show(fx.Ids[1]))
        {
            Assert.Equal("Sunset at the beach", Item(d).GetProperty("Title").GetString());
            Assert.Equal("Family on the pier", Item(d).GetProperty("Caption").GetString());
        }
        C.Json("title", "--clear", id).Dispose();
        using var d2 = C.Show(fx.Ids[1]);
        Assert.Equal(JsonValueKind.Null, Item(d2).GetProperty("Title").ValueKind);
    }

    [CliFact("ORG-F-003")]
    public void KeywordsAreHierarchicalAndCanBeRemoved()
    {
        var id = fx.Ids[2].ToString();
        C.Json("keyword", "add", "Places>California>Borrego", id).Dispose();
        using (var d = C.Show(fx.Ids[2]))
        {
            var paths = d.RootElement.GetProperty("KeywordPaths").EnumerateArray().Select(p => p.GetString()).ToList();
            Assert.Contains(paths, p => p!.Replace(" ", "").Contains("Places>California>Borrego"));
        }
        using (var tree = C.Json("keyword", "list"))
            Assert.Contains("Borrego", tree.RootElement.GetRawText());
        C.Json("keyword", "remove", "Places>California>Borrego", id).Dispose();
        using var d2 = C.Show(fx.Ids[2]);
        Assert.Empty(d2.RootElement.GetProperty("KeywordPaths").EnumerateArray());
    }

    [CliFact("ORG-F-004")]
    public void OneCommandChangesManyItemsAtOnce()
    {
        // Items 4 and 5 only: the tests share one catalog and run in an order set by their names, and
        // another test removes item 6 (Ids[5]); items 1-3 are checked for keywords elsewhere.
        var ids = fx.Ids.Skip(3).Take(2).ToList();
        using (var r = C.Json("rate", "2", string.Join(',', ids))) Assert.Equal(2, r.RootElement.GetProperty("Changed").GetInt32());
        C.Json("keyword", "add", "Trip>Batch", string.Join(',', ids)).Dispose();
        foreach (var id in ids)
        {
            using var d = C.Show(id);
            Assert.Equal(2, Item(d).GetProperty("Rating").GetInt32());
            Assert.NotEmpty(d.RootElement.GetProperty("KeywordPaths").EnumerateArray());
        }
        // a bad id in the list changes NOTHING (all or nothing)
        var r2 = C.Run("rate", "5", $"{ids[0]},999999");
        Assert.NotEqual(0, r2.ExitCode);
        using var after = C.Show(ids[0]);
        Assert.Equal(2, Item(after).GetProperty("Rating").GetInt32());
    }

    [CliFact("META-F-003")]
    public void CaptureDateCanBeCorrectedAndSurvivesAsUserSource()
    {
        var id = fx.Ids[4];
        C.Json("date", "fix", id.ToString(), "--to", "2020-01-02T03:04:05").Dispose();
        using var d = C.Show(id);
        var cap = d.RootElement.GetProperty("Clip").GetProperty("Captured");
        Assert.StartsWith("2020-01-02T03:04:05", cap.GetProperty("Local").GetString());
        Assert.Equal("User", cap.GetProperty("Source").GetString());
    }

    [CliFact("META-F-005")]
    public void ManyClipsCanBeShiftedByTheSameAmount()
    {
        var ids = fx.Ids.Skip(1).Take(2).ToList();
        string Local(long id) { using var d = C.Show(id); return d.RootElement.GetProperty("Clip").GetProperty("Captured").GetProperty("Local").GetString()!; }
        var before = ids.Select(Local).Select(DateTime.Parse).ToList();
        C.Json("date", "shift", string.Join(',', ids), "--by", "+1d2h30m").Dispose();
        var after = ids.Select(Local).Select(DateTime.Parse).ToList();
        for (int i = 0; i < ids.Count; i++)
            Assert.Equal(before[i] + new TimeSpan(1, 2, 30, 0), after[i]);
    }

    [CliFact("CAT-F-008")]
    public void RemovingAClipRemovesItFromTheCatalogButNeverFromDisk()
    {
        // a separate small catalog so the other tests' clips are untouched
        var id = fx.Ids[5];
        using var d = C.Show(id);
        var path = d.RootElement.GetProperty("Clip").GetProperty("Path").GetString()!;
        var total = C.Total();
        C.Json("remove", id.ToString(), "--yes").Dispose();
        Assert.Equal(total - 1, C.Total());
        Assert.DoesNotContain(id, C.ItemIds());
        Assert.True(File.Exists(path), "the video file was deleted from disk");
    }
}

/// <summary>CAT-F-003 end to end: whatever the CLI does, the video files are byte-identical afterwards.</summary>
public class VideoSafetyTests
{
    static Dictionary<string, string> Receipt(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToDictionary(
            p => Path.GetRelativePath(dir, p),
            p =>
            {
                var fi = new FileInfo(p);
                using var s = File.OpenRead(p);
                return $"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{(int)fi.Attributes}|{Convert.ToHexString(SHA256.HashData(s))}";
            });

    [IntegFact("CAT-F-003")]
    public void ImportAndEveryChangingCommandLeaveTheVideoFilesByteIdentical()
    {
        using var videos = new TestEnv.TempDir("dr-e2e-safety");
        foreach (var f in Directory.GetFiles(TestEnv.FixturesDir, "DAY_0*.MOV", SearchOption.AllDirectories).Take(4))
            TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        var before = Receipt(videos.Path);
        Assert.Equal(4, before.Count);
        using var c = new Cat();
        c.Create();
        Assert.Equal(0, c.Run(TimeSpan.FromMinutes(3), "import", videos.Path, "--quiet", "--no-wait").ExitCode);
        var ids = c.ItemIds();
        string idList = string.Join(',', ids);
        foreach (var args in new[]
        {
            new[] { "rate", "5", idList }, new[] { "flag", "reject", idList }, new[] { "label", "red", idList },
            new[] { "title", "x", idList }, new[] { "keyword", "add", "A>B", idList },
            new[] { "date", "fix", ids[0].ToString(), "--to", "2019-05-05T05:05:05" },
            new[] { "date", "shift", idList, "--by", "+3h" },
            new[] { "moment", "add", ids[1].ToString(), "--start", "0.2", "--end", "0.6" },
            new[] { "poster", "set", ids[2].ToString(), "--at", "0.3" },
            new[] { "missing", "check" }, new[] { "backup" },
            new[] { "remove", ids[3].ToString(), "--yes" },
        })
        {
            var r = c.Run(TimeSpan.FromMinutes(2), args);
            Assert.True(r.ExitCode == 0, $"reelkeeper {string.Join(' ', args)} exited {r.ExitCode}: {Cat.Trim(r.All)}");
        }
        Assert.Equal(before, Receipt(videos.Path));       // the same files, sizes, mtimes, attributes and SHA-256; none added, none gone
    }
}

/// <summary>NF-N-006: one writer at a time. A second program that tries to change a locked catalog is refused.</summary>
public class LockTests : IClassFixture<SmallCatalogFixture>
{
    readonly SmallCatalogFixture _fx;
    public LockTests(SmallCatalogFixture fx) => _fx = fx;

    /// <summary>Start a long write (an import of the whole fixture folder) and wait until it holds the lock.</summary>
    System.Diagnostics.Process HoldTheLock(Cat c)
    {
        var p = Cli.Start(c.Folder, "import", TestEnv.FixturesDir, "--quiet", "--no-wait");
        var lockFile = Path.Combine(c.Folder, "catalog.lock");
        for (int i = 0; i < 200 && !p.HasExited; i++)
        {
            Thread.Sleep(50);
            if (!File.Exists(lockFile)) continue;
            try { using var f = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { return p; }          // someone holds it: that's the import
        }
        p.Kill(entireProcessTree: true);
        throw new Xunit.Sdk.XunitException("the import never took catalog.lock");
    }

    [CliFact("NF-N-006")]
    public void ASecondWriterIsRefusedWithExitCode5AndAMessage()
    {
        using var c = new Cat();
        c.Create();
        var p = HoldTheLock(c);
        try
        {
            var r = c.Run("rate", "3", "1");
            Assert.True(r.ExitCode == 5, $"expected exit 5 (catalog locked), got {r.ExitCode}: {Cat.Trim(r.All)}");
            Assert.Contains("lock", r.All, StringComparison.OrdinalIgnoreCase);
        }
        finally { try { p.Kill(entireProcessTree: true); } catch { } p.WaitForExit(); }
    }

    [IntegFact("NF-N-006")]
    public void WhileOneProgramWritesAnotherCanStillReadTheCatalog()
    {
        using var c = new Cat();
        c.Create();
        var p = HoldTheLock(c);
        try
        {
            var r = c.Run("catalog", "info", "--json");
            Assert.True(r.ExitCode == 0, $"a read while locked exited {r.ExitCode}: {Cat.Trim(r.All)}");
            using var d = r.Json();
            Assert.True(d.RootElement.GetProperty("Info").GetProperty("ReadOnly").GetBoolean(), "the second open was not read-only");
        }
        finally { try { p.Kill(entireProcessTree: true); } catch { } p.WaitForExit(); }
    }
}
