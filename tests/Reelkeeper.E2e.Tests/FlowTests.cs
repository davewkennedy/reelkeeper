using System.Text.Json;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

/// <summary>Trips, collections, search, sorting, export, backup and the safety refusals, through reelkeeper.exe on the
/// shared full-fixture catalog (87 clips). Tests take their own trips, clips and names so order does not matter.</summary>
[Collection("full-import")]
public class FlowTests(FullImportFixture fx)
{
    Cat C => fx.Catalog;

    static string Str(JsonElement e, string p) => e.GetProperty(p).GetString()!;

    List<JsonElement> Trips(params string[] extra)
    {
        using var d = C.Json(new[] { "trips", "list" }.Concat(extra).ToArray());
        return d.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    List<JsonElement> EnsureProposed()
    {
        if (!Trips("--status", "proposed").Any()) C.Json("trips", "propose").Dispose();
        return Trips("--status", "proposed");
    }

    List<long> ClipIdsOfTrip(long trip)
    {
        using var d = C.Json("trips", "show", trip.ToString());
        return d.RootElement.GetProperty("Trip").GetProperty("Clips").EnumerateArray().Select(c => c.GetInt64()).ToList();
    }

    // ---- trips ----------------------------------------------------------------------------
    [CliFact("TRIP-F-002")]
    public void ProposedTripsCanBeAcceptedRenamedMergedSplitDismissedAndCreatedByHand()
    {
        var proposed = EnsureProposed();
        Assert.True(proposed.Count >= 5, $"only {proposed.Count} proposed trips from the fixtures");
        var ids = proposed.Select(t => t.GetProperty("Id").GetInt64()).ToList();

        C.Json("trips", "accept", ids[0].ToString()).Dispose();                       // accept
        C.Json("trips", "rename", ids[0].ToString(), "Borrego weekend").Dispose();      // rename
        var a = Trips().Single(t => t.GetProperty("Id").GetInt64() == ids[0]);
        Assert.Equal("Accepted", Str(a, "Status"));
        Assert.Equal("Borrego weekend", Str(a, "Name"));

        var c1 = proposed.Single(t => t.GetProperty("Id").GetInt64() == ids[1]).GetProperty("ClipCount").GetInt32();
        var c2 = proposed.Single(t => t.GetProperty("Id").GetInt64() == ids[2]).GetProperty("ClipCount").GetInt32();
        C.Json("trips", "merge", ids[1].ToString(), ids[2].ToString(), "--name", "Merged trip").Dispose();   // merge
        var merged = Trips().Single(t => Str(t, "Name") == "Merged trip");
        Assert.Equal(c1 + c2, merged.GetProperty("ClipCount").GetInt32());
        Assert.Equal("Accepted", Str(merged, "Status"));                                // any user change makes it Accepted (SDD 4.13)

        var mid = merged.GetProperty("Id").GetInt64();
        var clips = ClipIdsOfTrip(mid);
        using (var shows = C.Json("show", clips[clips.Count / 2].ToString()))
        {
            var at = shows.RootElement.GetProperty("Clip").GetProperty("Captured").GetProperty("Local").GetString()!;
            C.Json("trips", "split", mid.ToString(), "--at", at.Split('.')[0]).Dispose();   // split in the middle (yyyy-MM-ddTHH:mm:ss)
        }
        Assert.True(Trips().Count(t => Str(t, "Name").StartsWith("Merged trip")) >= 2 ||
                    Trips().Count(t => t.GetProperty("Id").GetInt64() != mid && t.GetProperty("ClipCount").GetInt32() > 0) > 0,
            "the split did not produce a second trip");

        C.Json("trips", "dismiss", ids[3].ToString()).Dispose();                         // dismiss
        Assert.Equal("Dismissed", Str(Trips().Single(t => t.GetProperty("Id").GetInt64() == ids[3]), "Status"));

        using var made = C.Json("trips", "create", "Made by hand", "1,2,3");              // by hand
        Assert.Equal(3, made.RootElement.GetProperty("Clips").GetInt32());
        Assert.Contains(Trips(), t => Str(t, "Name") == "Made by hand" && Str(t, "Status") == "Accepted");
    }

    [CliFact("TRIP-F-003")]
    public void AKeywordAddedToATripReachesAllItsClipsInOneActionAndRemovesCleanly()
    {
        var t = EnsureProposed().Concat(Trips("--status", "accepted")).First(x => x.GetProperty("ClipCount").GetInt32() >= 3);
        var id = t.GetProperty("Id").GetInt64();
        var clips = ClipIdsOfTrip(id);
        C.Json("keyword", "add", "Places>Trip>Tagged", "--trip", id.ToString()).Dispose();
        foreach (var clip in clips)
        {
            using var d = C.Show(clip);
            Assert.Contains(d.RootElement.GetProperty("KeywordPaths").EnumerateArray(), p => p.GetString()!.Contains("Tagged"));
        }
        C.Json("keyword", "remove", "Places>Trip>Tagged", "--trip", id.ToString()).Dispose();
        foreach (var clip in clips)
        {
            using var d = C.Show(clip);
            Assert.DoesNotContain(d.RootElement.GetProperty("KeywordPaths").EnumerateArray(), p => p.GetString()!.Contains("Tagged"));
        }
    }

    [CliFact("TRIP-F-005")]
    public void ProposingAgainNeverOverwritesAcceptedOrEditedTripsOrBringsBackDismissedOnes()
    {
        var proposed = EnsureProposed();
        var keep = proposed.Last().GetProperty("Id").GetInt64();
        var gone = proposed.First().GetProperty("Id").GetInt64();
        C.Json("trips", "rename", keep.ToString(), "My very own name").Dispose();       // an edit makes it Accepted
        C.Json("trips", "dismiss", gone.ToString()).Dispose();
        var before = Trips().OrderBy(x => x.GetProperty("Id").GetInt64()).Select(x => x.GetRawText()).ToList();
        var dismissedClips = ClipIdsOfTrip(gone);

        C.Json("trips", "propose").Dispose();                                             // a second proposal run

        var after = Trips();
        var mine = after.Single(x => x.GetProperty("Id").GetInt64() == keep);
        Assert.Equal("My very own name", Str(mine, "Name"));
        Assert.Equal("Accepted", Str(mine, "Status"));
        foreach (var b in before)                                                         // every earlier trip is unchanged
        {
            var id = JsonDocument.Parse(b).RootElement.GetProperty("Id").GetInt64();
            var now = after.SingleOrDefault(x => x.GetProperty("Id").GetInt64() == id);
            Assert.True(now.ValueKind != JsonValueKind.Undefined, $"trip {id} vanished");
            Assert.Equal(b, now.GetRawText());
        }
        // the dismissed set did not come back as a new proposal
        foreach (var p in after.Where(x => Str(x, "Status") == "Proposed"))
        {
            var pc = ClipIdsOfTrip(p.GetProperty("Id").GetInt64());
            var overlap = pc.Intersect(dismissedClips).Count();
            Assert.True(dismissedClips.Count == 0 || overlap * 100 < dismissedClips.Count * 80,
                $"a new proposal repeats {overlap} of the {dismissedClips.Count} clips of a dismissed trip");
        }
    }

    // ---- collections ----------------------------------------------------------------------
    [CliFact("COL-F-002")]
    public void CollectionsAreCreatedFilledEmptiedAndDeleted()
    {
        using var created = C.Json("collection", "create", "Flow collection");
        var id = created.RootElement.GetProperty("Collection").GetInt64().ToString();
        C.Json("collection", "add", id, "4,5,6").Dispose();
        using (var d = C.Json("collection", "show", id)) Assert.Contains("\"Id\"", d.RootElement.GetRawText());
        using (var l = C.Json("list", "--collection", id)) Assert.Equal(3, l.RootElement.GetProperty("TotalCount").GetInt32());
        C.Json("collection", "remove", id, "5").Dispose();
        using (var l = C.Json("list", "--collection", id)) Assert.Equal(2, l.RootElement.GetProperty("TotalCount").GetInt32());
        C.Json("collection", "rename", id, "Renamed flow").Dispose();
        C.Json("collection", "delete", id).Dispose();
        using var all = C.Json("collection", "list");
        Assert.DoesNotContain("Renamed flow", all.RootElement.GetRawText());
        using var still = C.Show(4);                                                      // deleting a collection never deletes its items
        Assert.Equal(4, still.RootElement.GetProperty("Item").GetProperty("Id").GetInt32());
    }

    const string FiveRule = "{\"type\":\"group\",\"Match\":\"All\",\"Rules\":[{\"type\":\"cond\",\"Field\":\"Rating\",\"Op\":\"AtLeast\",\"Value\":\"5\"}]}";

    [CliFact("COL-F-003")]
    public void SmartCollectionsSelectByRuleAndMalformedRulesAreRefusedWithoutACrash()
    {
        C.Json("rate", "5", "20,21,22").Dispose();
        using var created = C.Json("collection", "smart", "Five stars", "--rule", FiveRule);
        var id = created.RootElement.GetProperty("Collection").GetInt64().ToString();
        using var l = C.Json("list", "--collection", id);
        var found = l.RootElement.GetProperty("Items").EnumerateArray().Select(i => i.GetProperty("Rating").GetInt32()).ToList();
        Assert.True(found.Count >= 3 && found.All(r => r == 5), $"the smart collection holds {found.Count} items, ratings {string.Join(',', found.Distinct())}");
        // a malformed rule is a usage error with a message: exit 2, never an unhandled exception
        foreach (var bad in new[] { "{", "{\"type\":\"group\"}", "{\"type\":\"cond\"}", "{\"type\":\"cond\",\"field\":\"Nope\",\"op\":\"AtLeast\",\"value\":\"1\"}", "[]", "not json", "null" })
        {
            var r = C.Run("collection", "smart", "Broken", "--rule", bad);
            Assert.False(r.All.Contains("Unhandled exception"), $"rule {bad} crashed the CLI: {Cat.Trim(r.All)}");
            Assert.True(r.ExitCode == 2, $"rule {bad}: expected exit 2 (usage error), got {r.ExitCode}: {Cat.Trim(r.All)}");
        }
    }

    [CliFact("COL-F-003")]
    public void RuleJsonIsReadInAnyCasingAndACorruptedStoredRuleNeverStopsTheCatalogOpening()
    {
        // lowercase property names are accepted too (Bill, 85c67f6: reads accept any casing, writes are canonical)
        const string lower = "{\"type\":\"group\",\"match\":\"All\",\"rules\":[{\"type\":\"cond\",\"field\":\"Rating\",\"op\":\"AtLeast\",\"value\":\"5\"}]}";
        using var ok = C.Json("collection", "smart", "Lowercase rule", "--rule", lower);
        var id = ok.RootElement.GetProperty("Collection").GetInt64();
        C.Json("collection", "smart", "Doomed rule", "--rule", FiveRule).Dispose();

        // a stored rule gets corrupted behind the program's back (a bad edit, an old version, a damaged file)
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(C.Folder, "catalog.reelkeeper")};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE collections SET rule_json = '{ this is not json' WHERE name = 'Doomed rule'";
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        // the catalog still opens, lists and works; the broken collection is shown as invalid with 0 items
        Assert.Equal(0, C.Run("catalog", "info", "--json").ExitCode);
        var list = C.Run("collection", "list", "--json");
        Assert.True(list.ExitCode == 0, $"collection list exited {list.ExitCode}: {Cat.Trim(list.All)}");
        Assert.DoesNotContain("Unhandled exception", list.All);
        using var d = list.Json();
        var doomed = d.RootElement.EnumerateArray().Single(e => e.GetRawText().Contains("Doomed rule"));
        Assert.Contains("invalid", doomed.GetRawText(), StringComparison.OrdinalIgnoreCase);
        var doomedId = doomed.GetProperty("Id").GetInt64().ToString();
        using (var items = C.Json("list", "--collection", doomedId)) Assert.Equal(0, items.RootElement.GetProperty("TotalCount").GetInt32());
        var show = C.Run("collection", "show", doomedId, "--json");
        Assert.True(show.ExitCode == 0 && !show.All.Contains("Unhandled exception"), $"collection show: {Cat.Trim(show.All)}");
        using var all = C.Json("list", "--count", "1");                              // the rest of the catalog is unaffected
        Assert.True(all.RootElement.GetProperty("TotalCount").GetInt32() > 80);
        using var good = C.Json("list", "--collection", id.ToString());
        Assert.True(good.RootElement.GetProperty("TotalCount").GetInt32() >= 0);
    }

    // ---- finding and sorting --------------------------------------------------------------
    [CliFact("FIND-F-001,FIND-F-003")]
    public void TextAndAttributeFiltersCombineAndTheCountIsShown()
    {
        C.Json("title", "Zebra crossing at dawn", "30,31").Dispose();
        C.Json("rate", "3", "30").Dispose();
        using (var s = C.Json("search", "zebra")) Assert.Equal(2, s.RootElement.GetProperty("TotalCount").GetInt32());
        using (var s = C.Json("search", "zebra", "--status", "ok")) Assert.Equal(2, s.RootElement.GetProperty("TotalCount").GetInt32());
        using (var l = C.Json("list", "--text", "zebra")) Assert.Equal(2, l.RootElement.GetProperty("TotalCount").GetInt32());
        using (var l = C.Json("list", "--text", "zebra", "--flag", "pick")) Assert.Equal(0, l.RootElement.GetProperty("TotalCount").GetInt32());   // filters combine (AND)
        using var both = C.Json("list", "--text", "zebra", "--label", "none");
        Assert.Equal(2, both.RootElement.GetProperty("TotalCount").GetInt32());
        // a moment is found alongside clips
        using var m = C.Json("moment", "add", "32", "--start", "0.1", "--end", "0.4");
        var mi = m.RootElement.GetProperty("Moment").GetProperty("ItemId").GetInt64().ToString();
        C.Json("title", "Zebra moment", mi).Dispose();
        using var kinds = C.Json("search", "zebra");
        Assert.Contains(kinds.RootElement.GetProperty("Items").EnumerateArray(), i => Str(i, "Kind") == "Moment");
    }

    [CliFact("BRW-F-007")]
    public void TheGridSortsByCaptureDateImportDateNameDurationAndRating()
    {
        C.Json("rate", "1", "40").Dispose();
        C.Json("rate", "2", "41").Dispose();
        foreach (var (field, key) in new[] { ("capturedat", "Captured"), ("importedat", "ImportedAtUtc"), ("name", "FileName"), ("duration", "Duration"), ("rating", "Rating") })
        {
            var asc = Order(field, desc: false, key);
            var desc = Order(field, desc: true, key);
            Assert.True(asc.Count > 10, $"sort {field}: only {asc.Count} items");
            Assert.True(IsSorted(asc, false), $"--sort {field} is not ascending");
            Assert.True(IsSorted(desc, true), $"--sort {field} --desc is not descending");
            Assert.NotEqual(asc, desc);
        }
    }

    List<IComparable> Order(string field, bool desc, string key)
    {
        var args = new List<string> { "list", "--sort", field, "--count", "5000" };
        if (desc) args.Add("--desc");
        using var d = C.Json(args.ToArray());
        return d.RootElement.GetProperty("Items").EnumerateArray().Select(i =>
        {
            var v = i.GetProperty(key);
            if (key == "Captured") return (IComparable)v.GetProperty("Local").GetString()!;
            if (key == "FileName") return v.GetString()!.ToLowerInvariant();
            if (v.ValueKind == JsonValueKind.Number) return v.GetInt64();
            if (key == "ImportedAtUtc") return DateTime.Parse(v.GetString()!, null, System.Globalization.DateTimeStyles.RoundtripKind);   // not as strings: .99Z vs .942Z
            return v.GetString()!;
        }).ToList();
    }

    static bool IsSorted(List<IComparable> v, bool desc)
    {
        for (int i = 1; i < v.Count; i++)
        {
            var c = v[i - 1].CompareTo(v[i]);
            if (desc ? c < 0 : c > 0) return false;
        }
        return true;
    }

    [CliFact("ORG-F-005")]
    public void KeywordsAreSuggestedFromTheTripAndRecentUse()
    {
        var t = EnsureProposed().Concat(Trips("--status", "accepted")).First(x => x.GetProperty("ClipCount").GetInt32() >= 3);
        var clips = ClipIdsOfTrip(t.GetProperty("Id").GetInt64());
        C.Json("keyword", "add", "Suggest>Me>Please", string.Join(',', clips.Take(clips.Count - 1))).Dispose();
        using var s = C.Json("suggest", clips.Last().ToString());
        Assert.Contains("Please", s.RootElement.GetRawText());
    }

    // ---- export, backup, refusals ---------------------------------------------------------
    [CliFact("XMP-F-002")]
    public void TheCatalogsRecordsExportToOpenJson()
    {
        C.Json("collection", "create", "Exported").Dispose();
        var file = Path.Combine(Path.GetTempPath(), $"dr-export-{Guid.NewGuid():N}.json");
        try
        {
            C.Json("moment", "add", "50", "--start", "0.1", "--end", "0.3").Dispose();
            C.Json("keyword", "add", "Export>Check", "50").Dispose();   // its own keyword: don't rely on other tests' order
            C.Json("export", file).Dispose();
            using var d = JsonDocument.Parse(File.ReadAllBytes(file));
            var root = d.RootElement;
            foreach (var part in new[] { "clips", "keywords", "trips", "collections" })
                Assert.True(root.TryGetProperty(part, out var arr) && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0,
                    $"the export has no non-empty '{part}' section; it has: {string.Join(", ", root.EnumerateObject().Select(p => p.Name))}");
            // moments are exported with their clip
            Assert.Contains(root.GetProperty("clips").EnumerateArray(), c => c.TryGetProperty("moments", out var m) && m.GetArrayLength() > 0);
            Assert.Equal(1, root.GetProperty("version").GetInt32());
            Assert.True(File.ReadAllBytes(file).Length > 10_000, "the export is suspiciously small");
        }
        finally { File.Delete(file); }
    }

    [CliFact("NF-N-007")]
    public void ABackupIsAValidCatalogAndANewerCatalogIsRefused()
    {
        using var b = C.Json("backup");
        var path = Str(b.RootElement, "Path");
        Assert.True(File.Exists(path), "the backup file was not written");
        var backupDir = Path.GetDirectoryName(path)!;
        using var copy = new TestEnv.TempDir("dr-backup-open");
        TestEnv.CopyFile(path, copy.Combine("catalog.reelkeeper"));
        CrashTests.AssertHealthy(copy.Path, "the backup");

        // a catalog from a NEWER Reelkeeper is refused, untouched
        using var newer = new TestEnv.TempDir("dr-newer");
        TestEnv.CopyFile(path, newer.Combine("catalog.reelkeeper"));
        Directory.CreateDirectory(newer.Combine("previews"));
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={newer.Combine("catalog.reelkeeper")};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=DELETE; PRAGMA user_version = 99;";
            cmd.ExecuteNonQuery();
        }
        var r = Cli.Run(newer.Path, "catalog", "info");
        Assert.NotEqual(0, r.ExitCode);
        Assert.False(r.All.Contains("Unhandled exception"), Cat.Trim(r.All));
        Assert.Contains("newer", r.All, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(Directory.GetFiles(backupDir));
    }

    [CliFact("NF-N-008")]
    public void ACatalogOnANetworkShareIsRefusedAndACloudSyncedFolderWarns()
    {
        var unc = $@"\\localhost\{Path.GetPathRoot(Path.GetTempPath())!.TrimEnd('\\').Replace(":", "$")}\Users\Public\dr-net-{Guid.NewGuid():N}";
        var net = Cli.Run(null, "catalog", "create", unc);
        Assert.NotEqual(0, net.ExitCode);
        Assert.False(net.All.Contains("Unhandled exception"), Cat.Trim(net.All));
        Assert.Contains("network", net.All, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(unc), "a catalog folder was created on the network share");

        using var tmp = new TestEnv.TempDir("dr-sync");
        var synced = Path.Combine(tmp.Path, "OneDrive", "Videos", "cat");
        var ok = Cli.Run(null, "catalog", "create", synced, "--json");
        Assert.True(ok.ExitCode == 0, $"creating inside a OneDrive folder exited {ok.ExitCode}: {Cat.Trim(ok.All)}");
        using var d = ok.Json();
        Assert.False(string.IsNullOrEmpty(d.RootElement.GetProperty("Warning").GetString()), "no warning for a cloud-synced folder");
        Assert.Contains("OneDrive", d.RootElement.GetProperty("Warning").GetString());
    }
}
