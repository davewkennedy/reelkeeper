using System.Security.Cryptography;
using System.Text.Json;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

/// <summary>Changed files, moved folders, drive letters and sidecars on WRITABLE copies of the generated
/// fixtures (SDD 4.13), through the real reelkeeper.exe and the real FFmpeg.</summary>
public class RelinkTests
{
    static string Fixture(params string[] parts)
    {
        var p = Path.Combine(new[] { TestEnv.FixturesDir }.Concat(parts).ToArray());
        Assert.True(File.Exists(p), $"fixture missing: {p} (run tools\\fixtures\\make-fixtures.ps1)");
        return p;
    }

    /// <summary>Dale's relink set: a sibling folder named out-relink of the fixtures folder.</summary>
    static string Relink(params string[] parts)
    {
        var dir = Path.Combine(Path.GetDirectoryName(TestEnv.FixturesDir.TrimEnd('\\', '/'))!, "out-relink");
        var p = Path.Combine(new[] { dir }.Concat(parts).ToArray());
        Assert.True(File.Exists(p), $"relink fixture missing: {p}");
        return p;
    }

    static JsonElement ListItem(Cat c, long id)
    {
        using var d = c.Json("list", "--count", "5000");
        return d.RootElement.GetProperty("Items").EnumerateArray().Single(i => i.GetProperty("Id").GetInt64() == id).Clone();
    }

    static string Sha(string path) { using var s = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(s)); }

    static (long Id, string Status) Find(Cat c, string fileName)
    {
        using var d = c.Json("list", "--count", "5000");
        var i = d.RootElement.GetProperty("Items").EnumerateArray().Single(x => x.GetProperty("FileName").GetString() == fileName);
        return (i.GetProperty("Id").GetInt64(), i.GetProperty("Status").GetString()!);
    }

    [IntegFact("CAT-F-009")]
    public void AnEditedRecordingWithTheSameCaptureTimeAndDurationKeepsEveryUserRecord()
    {
        // SDD 4.13: same location, changed size/mtime, SAME capture time (and duration): status changed, re-probe,
        // keep every user record. (A different duration is a different recording: see the next test.)
        using var videos = new TestEnv.TempDir("dr-edit");
        var clip = videos.Combine("clip.mp4");
        TestEnv.CopyFile(Relink("changed", "v2", "clip.mp4"), clip);                    // 3 s
        using var cat = new Cat();
        cat.Create();
        Assert.Equal(0, cat.Run(TimeSpan.FromMinutes(1), "import", videos.Path, "--quiet", "--no-wait").ExitCode);
        var id = cat.ItemIds().Single();
        cat.Json("rate", "4", id.ToString()).Dispose();
        cat.Json("title", "Keep this title", id.ToString()).Dispose();
        cat.Json("keyword", "add", "Kept>Keyword", id.ToString()).Dispose();
        using var m = cat.Json("moment", "add", id.ToString(), "--start", "1.0", "--end", "1.5");
        var momentItem = m.RootElement.GetProperty("Moment").GetProperty("ItemId").GetInt64();

        // the file changes on disk (extra bytes at the end: size, mtime and fingerprint differ) but it is the same
        // recording: same creation_time, same duration
        using (var fs = new FileStream(clip, FileMode.Append, FileAccess.Write)) fs.Write(new byte[2048]);
        File.SetLastWriteTimeUtc(clip, DateTime.UtcNow.AddMinutes(5));

        var r = cat.Run(TimeSpan.FromMinutes(1), "import", videos.Path, "--json", "--quiet", "--no-wait");
        Assert.True(r.ExitCode == 0, $"re-import exit {r.ExitCode}: {Cat.Trim(r.All)}");
        using var rep = r.Json();
        var report = rep.RootElement.GetProperty("Report");
        Assert.True(report.GetProperty("Updated").GetInt32() == 1 && report.GetProperty("Added").GetInt32() == 0,
            $"expected the clip to be UPDATED in place, got Added={report.GetProperty("Added")} Updated={report.GetProperty("Updated")} Replaced={report.GetProperty("Replaced")}");
        Assert.Equal(new[] { id, momentItem }.Order(), cat.ItemIds().Order());     // the same clip and moment, no new rows
        var item = ListItem(cat, id);
        Assert.Equal(4, item.GetProperty("Rating").GetInt32());
        Assert.Equal("Keep this title", item.GetProperty("Title").GetString());
        using var shown = cat.Show(id);
        Assert.NotEmpty(shown.RootElement.GetProperty("KeywordPaths").EnumerateArray());
        Assert.Equal("Changed", item.GetProperty("Status").GetString());           // SDD 4.13: shown as changed (re-read, records kept)
        Assert.False(ListItem(cat, momentItem).GetProperty("OutOfRange").GetBoolean());
    }

    static string Ffmpeg()
    {
        var dir = Environment.GetEnvironmentVariable("REELKEEPER_FFMPEG_DIR");
        if (string.IsNullOrEmpty(dir) && Directory.Exists(@"C:\ProgramData\chocolatey\bin")) dir = @"C:\ProgramData\chocolatey\bin";
        return dir is null ? "ffmpeg" : Path.Combine(dir, "ffmpeg.exe");
    }

    /// <summary>What an editor's "trim and save" does: a NEW file with the first <paramref name="seconds"/> of
    /// <paramref name="source"/>, stream-copied, keeping (or dropping) its metadata. Written to a temp path, then
    /// moved over <paramref name="dest"/>; the fixture itself is only read.</summary>
    static void Trim(string source, string dest, double seconds, bool keepMetadata)
    {
        var tmp = dest + ".trim.mp4";
        var r = TestEnv.Run(Ffmpeg(), new[] { "-v", "error", "-y", "-i", source, "-t", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-c", "copy", "-map_metadata", keepMetadata ? "0" : "-1", tmp }, timeoutMs: 60_000);
        Assert.True(r.ExitCode == 0 && File.Exists(tmp), $"ffmpeg trim failed: {r.Stderr}");
        // Saving over the file can meet a short-lived lock (a scanner reading the new file) on a busy PC:
        // retry for up to 15 s, as an editor would, and say so if it never frees.
        for (var attempt = 0; ; attempt++)
        {
            try { File.Move(tmp, dest, overwrite: true); break; }
            catch (IOException) when (attempt < 60) { Thread.Sleep(250); }
            catch (UnauthorizedAccessException) when (attempt < 60) { Thread.Sleep(250); }
        }
        File.SetLastWriteTimeUtc(dest, DateTime.UtcNow.AddMinutes(5));
    }

    [IntegFact("CAT-F-009")]
    public void ATrimmedRecordingWithTheSameCreationTimeKeepsEveryRecordAndFlagsMomentsPastTheNewEnd()
    {
        // David, 2026-11-25 (option A): the file's own recorded capture time decides. A real trim (3 s -> 1 s, the
        // creation_time kept, as editors do) is the same recording: same clip, every record, late moments flagged.
        using var videos = new TestEnv.TempDir("dr-trim");
        var clip = videos.Combine("clip.mp4");
        var v2 = Relink("changed", "v2", "clip.mp4");                                     // 3 s, creation_time 2014-02-01
        TestEnv.CopyFile(v2, clip);
        using var cat = new Cat();
        cat.Create();
        Assert.Equal(0, cat.Run(TimeSpan.FromMinutes(1), "import", videos.Path, "--quiet", "--no-wait").ExitCode);
        var id = cat.ItemIds().Single();
        cat.Json("rate", "4", id.ToString()).Dispose();
        cat.Json("title", "Trim me", id.ToString()).Dispose();
        cat.Json("keyword", "add", "Kept>Keyword", id.ToString()).Dispose();
        long Moment(string start, string end)
        {
            using var m = cat.Json("moment", "add", id.ToString(), "--start", start, "--end", end);
            return m.RootElement.GetProperty("Moment").GetProperty("ItemId").GetInt64();
        }
        var inside = Moment("0.2", "0.6");
        var past = Moment("2.0", "2.5");

        Trim(v2, clip, 1.0, keepMetadata: true);
        var r = cat.Run(TimeSpan.FromMinutes(1), "import", videos.Path, "--json", "--quiet", "--no-wait");
        Assert.True(r.ExitCode == 0, $"re-import exit {r.ExitCode}: {Cat.Trim(r.All)}");
        using var rep = r.Json();
        var report = rep.RootElement.GetProperty("Report");
        Assert.True(report.GetProperty("Updated").GetInt32() == 1 && report.GetProperty("Added").GetInt32() == 0 &&
                    report.GetProperty("Replaced").GetInt32() == 0,
            $"expected the trimmed clip UPDATED in place, got Added={report.GetProperty("Added")} Updated={report.GetProperty("Updated")} Replaced={report.GetProperty("Replaced")}");
        Assert.Equal(new[] { id, inside, past }.Order(), cat.ItemIds().Order());          // no new rows, nothing dropped
        var item = ListItem(cat, id);
        Assert.Equal(("Changed", 4, "Trim me"),
            (item.GetProperty("Status").GetString(), item.GetProperty("Rating").GetInt32(), item.GetProperty("Title").GetString()));
        using (var shown = cat.Show(id))
        {
            Assert.NotEmpty(shown.RootElement.GetProperty("KeywordPaths").EnumerateArray());
        }
        Assert.True(item.GetProperty("Duration").GetInt64() < 1500, $"duration not re-read: {item.GetProperty("Duration")} ms");
        Assert.False(ListItem(cat, inside).GetProperty("OutOfRange").GetBoolean());
        Assert.True(ListItem(cat, past).GetProperty("OutOfRange").GetBoolean());          // flagged, never dropped
    }

    [IntegFact("CAT-F-009")]
    public void ATrimmedFileWithNoRecordedCaptureTimeFallsBackToTheEarlierRuleAndBecomesANewClip()
    {
        // No creation_time and no date in the name: only the file time, which the save moved. The earlier rule
        // (capture time AND duration) applies, so this is a new clip and the old one stays Missing with its records.
        using var videos = new TestEnv.TempDir("dr-trim0");
        var clip = videos.Combine("clip.mp4");
        Trim(Relink("changed", "v2", "clip.mp4"), clip, 3.0, keepMetadata: false);       // the whole 3 s, no metadata
        File.SetLastWriteTimeUtc(clip, new DateTime(2024, 1, 15, 20, 0, 0, DateTimeKind.Utc));
        using var cat = new Cat();
        cat.Create();
        Assert.Equal(0, cat.Run(TimeSpan.FromMinutes(1), "import", videos.Path, "--quiet", "--no-wait").ExitCode);
        var oldId = cat.ItemIds().Single();
        cat.Json("rate", "5", oldId.ToString()).Dispose();

        Trim(Relink("changed", "v2", "clip.mp4"), clip, 1.0, keepMetadata: false);
        using var rep = cat.Json("import", videos.Path, "--quiet", "--no-wait");
        var report = rep.RootElement.GetProperty("Report");
        Assert.True(report.GetProperty("Replaced").GetInt32() == 1, $"expected a new clip (Replaced=1); report: {Cat.Trim(report.GetRawText())}");
        var old = ListItem(cat, oldId);
        Assert.Equal(("Missing", 5), (old.GetProperty("Status").GetString(), old.GetProperty("Rating").GetInt32()));
        Assert.Equal(2, cat.ItemIds().Count);
    }

    [IntegFact("CAT-F-009")]
    public void AReusedFileNameBecomesANewClipAndTheOldOneStaysAsMissingWithAllItsRecords()
    {
        using var videos = new TestEnv.TempDir("dr-reuse");
        var clip = videos.Combine("clip.mp4");
        TestEnv.CopyFile(Relink("changed", "v1", "clip.mp4"), clip);                    // 2 s
        using var cat = new Cat();
        cat.Create();
        Assert.Equal(0, cat.Run(TimeSpan.FromMinutes(1), "import", videos.Path, "--quiet", "--no-wait").ExitCode);
        var oldId = cat.ItemIds().Single();
        cat.Json("rate", "5", oldId.ToString()).Dispose();
        cat.Json("keyword", "add", "Old>Recording", oldId.ToString()).Dispose();

        TestEnv.CopyFile(Relink("changed", "v2", "clip.mp4"), clip, overwrite: true);    // a different recording, same name (3 s)
        File.SetLastWriteTimeUtc(clip, DateTime.UtcNow.AddMinutes(5));
        using var rep = cat.Json("import", videos.Path, "--quiet", "--no-wait");
        Assert.Equal(1, rep.RootElement.GetProperty("Report").GetProperty("Replaced").GetInt32());

        var ids = cat.ItemIds();
        Assert.Equal(2, ids.Count);
        var old = ListItem(cat, oldId);
        Assert.Equal("Missing", old.GetProperty("Status").GetString());           // nothing was removed
        Assert.Equal(5, old.GetProperty("Rating").GetInt32());
        using var shown = cat.Show(oldId);
        Assert.NotEmpty(shown.RootElement.GetProperty("KeywordPaths").EnumerateArray());
        var fresh = ListItem(cat, ids.Single(i => i != oldId));
        Assert.Equal(0, fresh.GetProperty("Rating").GetInt32());                  // the new clip starts clean
    }

    [IntegFact("CAT-F-006,CAT-F-010")]
    public void AMovedFolderShowsAsMissingKeepsItsRecordsAndLocateBringsThemBack()
    {
        using var root = new TestEnv.TempDir("dr-moved");
        var before = Path.Combine(root.Path, "seattle");
        Directory.CreateDirectory(before);
        var names = new[] { "IMG_2001.MOV", "IMG_2002.MOV", "IMG_2003.MOV" };
        foreach (var n in names) TestEnv.CopyFile(Fixture(n), Path.Combine(before, n));
        using var cat = new Cat();
        cat.Create();
        Assert.Equal(0, cat.Run(TimeSpan.FromMinutes(2), "import", before, "--quiet", "--no-wait").ExitCode);
        var ids = cat.ItemIds();
        Assert.Equal(3, ids.Count);
        cat.Json("rate", "3", string.Join(',', ids)).Dispose();
        cat.Json("title", "Seattle morning", string.Join(',', ids)).Dispose();

        var after = Path.Combine(root.Path, "renamed-by-the-user");               // the user reorganizes the drive
        Directory.Move(before, after);
        cat.Json("missing", "check").Dispose();
        foreach (var n in names) Assert.Equal("Missing", Find(cat, n).Status);
        foreach (var id in ids)                                                    // missing clips keep ALL their records
        {
            var i = ListItem(cat, id);
            Assert.Equal(3, i.GetProperty("Rating").GetInt32());
            Assert.Equal("Seattle morning", i.GetProperty("Title").GetString());
        }

        using var loc = cat.Json("locate", before, after);                        // point the old folder at the new place
        foreach (var n in names) Assert.Equal("Ok", Find(cat, n).Status);
        Assert.Equal(ids.Order(), cat.ItemIds().Order());                          // the same clips, not new ones
        Assert.Equal(3, ListItem(cat, ids[0]).GetProperty("Rating").GetInt32());
    }

    [IntegFact("CAT-F-004")]
    public void TheSameFolderUnderADifferentDriveLetterAddsNothingNew()
    {
        using var root = new TestEnv.TempDir("dr-letters");
        var folder = Path.Combine(root.Path, "clips");
        Directory.CreateDirectory(folder);
        foreach (var n in new[] { "IMG_2001.MOV", "IMG_2002.MOV" }) TestEnv.CopyFile(Fixture(n), Path.Combine(folder, n));
        var free = "ZYXWVUTSRQ".Select(c => c).Where(c => !Directory.Exists($"{c}:\\")).Take(2).ToArray();
        Assert.True(free.Length == 2, "no two free drive letters for the subst test");
        void Subst(char letter, string target) =>
            Assert.Equal(0, TestEnv.Run("subst", new[] { $"{letter}:", target }).ExitCode);
        void Unsubst(char letter) => TestEnv.Run("subst", new[] { $"{letter}:", "/D" });
        using var cat = new Cat();
        cat.Create();
        Subst(free[0], folder);
        try
        {
            Assert.Equal(0, cat.Run(TimeSpan.FromMinutes(2), "import", $"{free[0]}:\\", "--quiet", "--no-wait").ExitCode);
        }
        finally { Unsubst(free[0]); }
        var ids = cat.ItemIds();
        Assert.Equal(2, ids.Count);
        Subst(free[1], folder);                                                    // the same files, another letter
        try
        {
            using var rep = cat.Json("import", $"{free[1]}:\\", "--quiet", "--no-wait");
            var r = rep.RootElement.GetProperty("Report");
            Assert.Equal(0, r.GetProperty("Added").GetInt32());
            Assert.Equal(2, r.GetProperty("Unchanged").GetInt32() + r.GetProperty("Relinked").GetInt32());
        }
        finally { Unsubst(free[1]); }
        Assert.Equal(ids.Order(), cat.ItemIds().Order());                          // no duplicates
    }

    [IntegFact("XMP-F-001")]
    public void MetadataRoundTripsThroughAnXmpSidecarAndTheVideoIsNeverTouched()
    {
        using var videos = new TestEnv.TempDir("dr-xmp");
        var names = new[] { "IMG_2001.MOV", "IMG_2002.MOV", "IMG_2003.MOV" };
        foreach (var n in names) TestEnv.CopyFile(Fixture(n), videos.Combine(n));
        string Receipt() => string.Join("|", names.Select(n =>
        {
            var fi = new FileInfo(videos.Combine(n));
            return $"{n}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}:{(int)fi.Attributes}:{Sha(fi.FullName)}";
        }));
        var videosBefore = Receipt();

        using var a = new Cat();
        a.Create();
        Assert.Equal(0, a.Run(TimeSpan.FromMinutes(2), "import", videos.Path, "--quiet", "--no-wait").ExitCode);
        var ids = a.ItemIds();
        a.Json("rate", "5", string.Join(',', ids)).Dispose();
        a.Json("title", "Sidecar title", string.Join(',', ids)).Dispose();
        a.Json("keyword", "add", "Xmp>Round>Trip", string.Join(',', ids)).Dispose();
        a.Json("xmp", "write", string.Join(',', ids), "--yes").Dispose();

        var sidecars = Directory.GetFiles(videos.Path, "*.xmp");
        Assert.Equal(3, sidecars.Length);                                          // the only new files in the user's folder
        Assert.Equal(videosBefore, Receipt());                                     // the video files are byte-identical
        var xml = File.ReadAllText(sidecars[0]);
        Assert.Contains("Sidecar title", xml);
        Assert.Contains("Trip", xml);

        // a brand-new catalog reads the records back from the sidecars on import
        using var b = new Cat();
        b.Create();
        Assert.Equal(0, b.Run(TimeSpan.FromMinutes(2), "import", videos.Path, "--quiet", "--no-wait").ExitCode);
        foreach (var id in b.ItemIds())
        {
            using var d = b.Show(id);
            Assert.Equal(5, d.RootElement.GetProperty("Item").GetProperty("Rating").GetInt32());
            Assert.Equal("Sidecar title", d.RootElement.GetProperty("Item").GetProperty("Title").GetString());
            Assert.Contains(d.RootElement.GetProperty("KeywordPaths").EnumerateArray(), p => p.GetString()!.Replace(" ", "").Contains("Xmp>Round>Trip"));
        }
        Assert.Equal(videosBefore, Receipt());                                     // still untouched after the read
    }
}

/// <summary>TRIP-F-001: trips proposed from the fixtures' timestamps and GPS match what the generator built.</summary>
[Collection("full-import")]
public class TripProposalTests(FullImportFixture fx)
{
    [IntegFact("TRIP-F-001")]
    public void TripsAreProposedFromCaptureTimeAndPlaceAsTheFixturesDefine()
    {
        var c = fx.Catalog;
        if (c.Run("trips", "list", "--status", "proposed", "--json").Stdout.Trim() is "" or "[]") c.Json("trips", "propose").Dispose();
        using var d = c.Json("trips", "list");
        var trips = d.RootElement.EnumerateArray().Select(t => (Start: t.GetProperty("StartLocal").GetString()!, Count: t.GetProperty("ClipCount").GetInt32())).ToList();
        Assert.All(trips, t => Assert.True(t.Count >= 3, $"a trip of {t.Count} clips was proposed (groups under 3 are not)"));
        Assert.Contains(trips, t => t.Start.StartsWith("2019-03-12") && t.Count == 5);     // Borrego: 5 iPhone clips over 3 days
        Assert.Contains(trips, t => t.Start.StartsWith("2021-07-04") && t.Count == 4);     // Paris: 4 Pixel clips
        Assert.Equal(1, trips.Count(t => t.Start.StartsWith("2022-05-01T08")));            // Seattle morning
        Assert.Equal(1, trips.Count(t => t.Start.StartsWith("2022-05-01T13")));            // Portland afternoon: 4 h later but 230 km away
    }
}
