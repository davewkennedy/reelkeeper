using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.TestKit;
using Reelkeeper.Testing;

namespace Reelkeeper.Core.Tests;

public sealed class ImportServiceTests : ServiceTestBase
{
    private static readonly DateTime Mar12 = new(2019, 3, 12, 10, 0, 0);

    [UnitFact("CAT-F-004,CAT-F-003")]
    public async Task ReimportAddsOnlyNewFilesAndWritesNothing()
    {
        Video(@"E:\Trips\a.mp4", 10, Mar12);
        Video(@"E:\Trips\Day2\b.mov", 20, Mar12.AddDays(1));
        Fs.AddFile(@"E:\Trips\notes.txt", 10);
        var first = await ImportAsync(@"E:\Trips");
        Assert.Equal((2, 1, 0), (first.Added, first.NotVideo, first.Errors.Count));
        Video(@"E:\Trips\Day2\c.mp4", 5, Mar12.AddDays(1).AddHours(2));
        var second = await ImportAsync(@"E:\Trips");
        Assert.Equal((1, 2), (second.Added, second.Unchanged));
        Assert.Equal(3, Store.ClipCount());
        Assert.Empty(Fs.Writes);                                   // nothing written into user folders
        Assert.Equal(3, Previews.Requests.Count);                  // one preview per new clip
    }

    [UnitFact("META-F-001,META-F-002")]
    public async Task RecordsInfoAndFallsBackToTheFileTime()
    {
        Video(@"E:\V\dated.mp4", 12.5, Mar12);
        Video(@"E:\V\undated.mp4", 3, null, mtimeUtc: new DateTime(2021, 7, 4, 20, 0, 0, DateTimeKind.Utc));
        await ImportAsync(@"E:\V");
        var dated = Store.AllClips().Single(c => c.FileName == "dated.mp4");
        Assert.Equal((TimeSpan.FromSeconds(12.5), 1920, 1080, 30.0, "h264"), (dated.Duration, dated.Width, dated.Height, dated.Fps, dated.Codec));
        Assert.Equal((Mar12, CaptureSource.QuickTimeCreationDate), (dated.Captured.Local, dated.Captured.Source));
        var undated = Store.AllClips().Single(c => c.FileName == "undated.mp4");
        Assert.Equal(CaptureSource.FileMtime, undated.Captured.Source);
        Assert.Equal(new DateTime(2021, 7, 4, 12, 0, 0), undated.Captured.Local);   // UTC 20:00 at the PC's -8 h
        Assert.True(undated.Captured.Assumed);
    }

    [UnitFact("CAT-F-005")]
    public async Task ContinuesPastBrokenFilesAndReportsThem()
    {
        Video(@"E:\V\good.mp4", 5, Mar12);
        Fs.AddFile(@"E:\V\broken.mp4", 100);
        Probe.AddBroken(@"E:\V\broken.mp4");
        Video(@"E:\V\z-good.mp4", 5, Mar12);
        var r = await ImportAsync(@"E:\V");
        Assert.Equal(2, r.Added);
        var e = Assert.Single(r.Errors);
        Assert.EndsWith("broken.mp4", e.Path);
        Assert.Contains("Invalid data", e.Reason);
        var missing = await ImportAsync(@"E:\Nope");
        Assert.Equal("folder not found", Assert.Single(missing.Errors).Reason);
    }

    [UnitFact("CAT-F-009")]
    public async Task AChangedFileIsReprobedAndKeepsItsRecords()
    {
        Video(@"E:\V\a.mp4", 60, Mar12);
        await ImportAsync(@"E:\V");
        var item = All()[0].Id;
        Organize.SetRating([item], 5);
        Moments.Add(All()[0].ClipId, TimeSpan.FromSeconds(59.5), TimeSpan.FromSeconds(59.9));
        // The same recording re-saved (e.g. metadata rewritten): new bytes, same capture time, duration within 1 s
        // (Peggy, 05d48a2: a different duration or capture time would be a NEW clip, see the next test).
        Video(@"E:\V\a.mp4", 59.4, Mar12, size: 4000, mtimeUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), fingerprint: "v1:resaved");
        var r = await ImportAsync(@"E:\V");
        Assert.Equal((0, 1), (r.Added, r.Updated));
        var clip = Store.AllClips().Single();
        Assert.Equal((ClipStatus.Changed, TimeSpan.FromSeconds(59.4)), (clip.Status, clip.Duration));
        Assert.Equal(5, Store.GetItem(item)!.Rating);
        Assert.True(Store.MomentsOf(clip.Id).Single().OutOfRange);
    }

    /// <summary>A changed file at a known path with a chosen capture source (the probe's view of it).</summary>
    private void Recording(string path, double seconds, DateTime local, CaptureSource source, int size, DateTime mtimeUtc)
    {
        Fs.AddFile(path, size, mtimeUtc);
        var offset = source == CaptureSource.QuickTimeCreationDate ? -480 : (int?)null;
        Probe.Add(path, FakeMediaProbe.Video(TimeSpan.FromSeconds(seconds), CaptureTime.FromLocal(local, offset, source))
                        with { Fingerprint = $"v1:{size}:{Path.GetFileName(path)}:{seconds}" });
    }

    private static readonly DateTime Saved = new(2026, 11, 25, 9, 0, 0, DateTimeKind.Utc);

    [UnitTheory("CAT-F-009")]
    [InlineData(CaptureSource.QuickTimeCreationDate)]
    [InlineData(CaptureSource.CreationTime)]
    public async Task ATrimmedFileWithTheSameRecordedCaptureTimeKeepsEveryRecordAndFlagsMomentsPastTheNewEnd(CaptureSource source)
    {
        // David, 2026-11-25 (MORNING item 2, option A): the file's own recorded capture time decides. A trim in an
        // editor, saved in place, changes the length a lot; it is still the same recording.
        Recording(@"E:\V\trip.mp4", 60, Mar12, source, 6000, Saved.AddDays(-30));
        await ImportAsync(@"E:\V");
        var before = Store.AllClips().Single();
        Organize.SetRating([before.ItemId], 4);
        Organize.SetTitle([before.ItemId], "The good bit");
        var early = Moments.Add(before.Id, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(8));
        var late = Moments.Add(before.Id, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(45));
        var straddles = Moments.Add(before.Id, TimeSpan.FromSeconds(18), TimeSpan.FromSeconds(22));

        Recording(@"E:\V\trip.mp4", 20, Mar12.AddSeconds(0.5), source, 2000, Saved);   // trimmed to 20 s, re-saved
        var r = await ImportAsync(@"E:\V");

        Assert.Equal((0, 1, 0), (r.Added, r.Updated, r.Replaced));
        var clip = Store.AllClips().Single();
        Assert.Equal(before.Id, clip.Id);
        Assert.Equal((ClipStatus.Changed, TimeSpan.FromSeconds(20), 2000L), (clip.Status, clip.Duration, clip.FileSize));
        var item = Store.GetItem(before.ItemId)!;
        Assert.Equal((4, "The good bit"), (item.Rating, item.Title));
        var moments = Store.MomentsOf(clip.Id).ToDictionary(m => m.Id);
        Assert.Equal(3, moments.Count);                                         // flagged, never dropped
        Assert.False(moments[early].OutOfRange);
        Assert.True(moments[late].OutOfRange);
        Assert.True(moments[straddles].OutOfRange);                             // ends past the new end
        Assert.Equal(TimeSpan.FromSeconds(40), moments[late].Start);            // the marks themselves unchanged
    }

    [UnitFact("CAT-F-009")]
    public async Task ATrimmedFileKeepsItsRecordsAfterTheUserCorrectedItsDate()
    {
        // The comparison uses what the FILE said, so a date fix neither breaks the match nor is overwritten.
        Recording(@"E:\V\a.mov", 30, Mar12, CaptureSource.QuickTimeCreationDate, 6000, Saved.AddDays(-30));
        await ImportAsync(@"E:\V");
        var before = Store.AllClips().Single();
        Organize.SetRating([before.ItemId], 3);
        Clips.SetCaptureTime(before.Id, Mar12.AddHours(5), -420);
        Recording(@"E:\V\a.mov", 9, Mar12, CaptureSource.QuickTimeCreationDate, 2000, Saved);
        var r = await ImportAsync(@"E:\V");
        Assert.Equal((0, 1), (r.Added, r.Updated));
        var clip = Store.AllClips().Single();
        Assert.Equal((CaptureSource.User, Mar12.AddHours(5)), (clip.Captured.Source, clip.Captured.Local));
        Assert.Equal(3, Store.GetItem(clip.ItemId)!.Rating);
    }

    [UnitTheory("CAT-F-009,CAT-F-004")]
    [InlineData(1.5, 30)]      // same length, recorded 1.5 s apart
    [InlineData(3600, 12)]     // an hour apart and shorter (a camera reusing the name)
    public async Task ADifferentRecordedCaptureTimeIsANewClipWhateverTheLength(double secondsApart, double newLength)
    {
        Recording(@"E:\V\GX010001.MP4", 30, Mar12, CaptureSource.CreationTime, 6000, Saved.AddDays(-30));
        await ImportAsync(@"E:\V");
        var old = Store.AllClips().Single();
        Organize.SetRating([old.ItemId], 5);
        Recording(@"E:\V\GX010001.MP4", newLength, Mar12.AddSeconds(secondsApart), CaptureSource.CreationTime, 7000, Saved);
        var r = await ImportAsync(@"E:\V");
        Assert.Equal((1, 0, 1), (r.Added, r.Updated, r.Replaced));
        var kept = Store.GetClip(old.Id)!;
        Assert.Equal((ClipStatus.Missing, 5), (kept.Status, Store.GetItem(kept.ItemId)!.Rating));
    }

    [UnitTheory("CAT-F-009")]
    [InlineData(CaptureSource.FileName, 20, true)]     // no recorded time: a big length change = a new clip
    [InlineData(CaptureSource.FileName, 29.5, false)]  // ... within 1 s = the same recording
    [InlineData(CaptureSource.FileMtime, 30, true)]    // file time only: the re-save moved it, so a new clip
    public async Task WithNoRecordedCaptureTimeTheEarlierRuleStays(CaptureSource source, double newLength, bool newClip)
    {
        Recording(@"E:\V\20190312_100000.mp4", 30, Mar12, source, 6000, Saved.AddDays(-30));
        await ImportAsync(@"E:\V");
        var newLocal = source == CaptureSource.FileMtime ? Mar12.AddDays(30) : Mar12;   // the probe's file time moved
        Recording(@"E:\V\20190312_100000.mp4", newLength, newLocal, source, 2000, Saved);
        var r = await ImportAsync(@"E:\V");
        Assert.Equal(newClip ? (1, 0, 1) : (0, 1, 0), (r.Added, r.Updated, r.Replaced));
    }

    [UnitFact("CAT-F-009")]
    public async Task ARecordedTimeThatAppearsOrVanishesFallsBackToTheEarlierRule()
    {
        // Before: only a file name date; now the file carries a creation_time (or the other way round). One side
        // has no recorded time, so capture AND duration must match.
        Recording(@"E:\V\x.mp4", 30, Mar12, CaptureSource.FileName, 6000, Saved.AddDays(-30));
        Recording(@"E:\V\y.mp4", 30, Mar12, CaptureSource.CreationTime, 6000, Saved.AddDays(-30));
        await ImportAsync(@"E:\V");
        Recording(@"E:\V\x.mp4", 10, Mar12, CaptureSource.CreationTime, 2000, Saved);
        Recording(@"E:\V\y.mp4", 10, Mar12, CaptureSource.FileName, 2000, Saved);
        var r = await ImportAsync(@"E:\V");
        Assert.Equal((2, 0, 2), (r.Added, r.Updated, r.Replaced));
    }

    [UnitFact("CAT-F-004")]
    public async Task AReusedNameWithADifferentRecordingIsANewClip()
    {
        Video(@"E:\V\GX010001.MP4", 30, Mar12);
        await ImportAsync(@"E:\V");
        var old = Store.AllClips().Single();
        Organize.SetTitle([old.ItemId], "Old ride");
        Video(@"E:\V\GX010001.MP4", 90, Mar12.AddYears(1), size: 9000, mtimeUtc: DateTime.UtcNow, fingerprint: "v1:other");
        var r = await ImportAsync(@"E:\V");
        Assert.Equal((1, 1), (r.Added, r.Replaced));
        Assert.Equal(2, Store.ClipCount());
        var kept = Store.GetClip(old.Id)!;
        Assert.Equal(ClipStatus.Missing, kept.Status);                    // the old clip keeps its records
        Assert.Equal("Old ride", Store.GetItem(kept.ItemId)!.Title);
    }

    [UnitFact("CAT-F-010,CAT-F-006")]
    public async Task AMovedFileIsRelinkedAndASecondCopyIsSkipped()
    {
        Video(@"E:\V\a.mp4", 30, Mar12, fingerprint: "v1:same");
        await ImportAsync(@"E:\V");
        var clip = Store.AllClips().Single();
        // A second copy elsewhere while the original is present: not added.
        Video(@"F:\Backup\a.mp4", 30, Mar12, fingerprint: "v1:same");
        var copy = await ImportAsync(@"F:\Backup");
        Assert.Equal((0, 1), (copy.Added, copy.Duplicates.Count));
        // The original goes missing: the next import of the new place relinks it.
        Fs.RemoveFile(@"E:\V\a.mp4");
        var check = await Clips.CheckFilesAsync(default);
        Assert.Equal(1, check.Missing);
        var r = await ImportAsync(@"F:\Backup");
        Assert.Equal((0, 1), (r.Added, r.Relinked));
        var relinked = Store.GetClip(clip.Id)!;
        Assert.Equal((ClipStatus.Ok, @"f:\backup\a.mp4"), (relinked.Status, relinked.Path));
        Assert.Equal(1, Store.ClipCount());
    }

    [UnitFact("CAT-F-010")]
    public async Task AnUnmountedDriveMakesClipsOffline()
    {
        Fs.MountVolume("USB-1", @"g:\");
        Video(@"G:\Cam\a.mp4", 10, Mar12);
        await ImportAsync(@"G:\Cam");
        Fs.MountVolume("USB-1", null);
        Fs.RemoveFile(@"G:\Cam\a.mp4");
        var check = await Clips.CheckFilesAsync(default);
        Assert.Equal((1, 0), (check.Offline, check.Missing));
        Assert.Equal(ClipStatus.Offline, Store.AllClips().Single().Status);
    }

    [UnitFact("CAT-F-006")]
    public async Task LocateFolderPointsMissingClipsToTheirNewPlace()
    {
        Video(@"E:\Old\a.mp4", 10, Mar12);
        Video(@"E:\Old\Sub\b.mp4", 10, Mar12);
        await ImportAsync(@"E:\Old");
        foreach (var p in new[] { @"E:\Old\a.mp4", @"E:\Old\Sub\b.mp4" }) Fs.RemoveFile(p);
        Fs.AddFile(@"E:\New\a.mp4", 5000);
        Fs.AddFile(@"E:\New\Sub\b.mp4", 5000);
        await Clips.CheckFilesAsync(default);
        Assert.Equal(2, Clips.LocateFolder(@"e:\old", @"e:\new"));
        Assert.All(Store.AllClips(), c => Assert.Equal(ClipStatus.Ok, c.Status));
        Assert.All(Store.AllClips(), c => Assert.StartsWith(@"e:\new", c.Path));
    }

    [UnitFact("NF-N-002")]
    public async Task CancellingLeavesACompleteConsistentSubset()
    {
        for (var i = 0; i < 40; i++) Video($@"E:\Many\{i:D3}.mp4", 5, Mar12.AddMinutes(i));
        using var cts = new CancellationTokenSource();
        var progress = new Progress<ImportProgress>(p => { if (p.Added >= 5) cts.Cancel(); });
        var r = await Import.ImportAsync(@"E:\Many", ImportOptions.Default, progress, cts.Token);
        Assert.True(r.Cancelled || r.Added == 40);
        Assert.Equal(Store.ClipCount(), All().Count);                   // every added clip has its item row
        var again = await ImportAsync(@"E:\Many");                      // and a re-run finishes the rest
        Assert.Equal(40, Store.ClipCount());
        Assert.Equal(40, again.Added + again.Unchanged);
    }

    [UnitFact("CAT-F-004")]
    public async Task ADateFixDoesNotHideADifferentRecordingAtAReusedName()
    {
        // Peggy's review: GoPro chapters run the same length; a user date fix must not disable the check.
        Video(@"E:\GoPro\GX010042.MP4", 707, Mar12);
        await ImportAsync(@"E:\GoPro");
        var old = Store.AllClips().Single();
        Clips.SetCaptureTime(old.Id, new DateTime(2019, 3, 13, 8, 0, 0), null);
        Organize.AddKeyword([old.ItemId], "Ride 1");
        Video(@"E:\GoPro\GX010042.MP4", 707, Mar12.AddDays(200), size: 7777, mtimeUtc: DateTime.UtcNow, fingerprint: "v1:chapter-b");
        var r = await ImportAsync(@"E:\GoPro");
        Assert.Equal((1, 0), (r.Replaced, r.Updated));
        Assert.Equal(ClipStatus.Missing, Store.GetClip(old.Id)!.Status);            // records stay on the right video
        Assert.Equal(2, Store.ClipCount());
    }

    [UnitFact("CAT-F-004")]
    public async Task TwoCopiesInOneImportAreAddedOnce()
    {
        // Peggy's review: parallel workers must not both add the same video.
        for (var i = 0; i < 8; i++)
        {
            Video($@"E:\Card\DCIM\{i}.mp4", 10, Mar12.AddMinutes(i), fingerprint: $"v1:same-{i}");
            Video($@"E:\Card\backup\{i}.mp4", 10, Mar12.AddMinutes(i), fingerprint: $"v1:same-{i}");
        }
        var r = await ImportAsync(@"E:\Card");
        Assert.Equal((8, 8), (r.Added, r.Duplicates.Count));
        Assert.Equal(8, Store.ClipCount());
    }

    [UnitFact("CAT-F-010")]
    public async Task AnOfflineOriginalIsOnlyOfferedNotRelinked()
    {
        // Hank's ruling (SDD 4.13): Missing relinks by default; Offline is offered, default no.
        Fs.MountVolume("USB-ORIG", @"g:\");
        Video(@"G:\Cam\a.mp4", 10, Mar12, fingerprint: "v1:a");
        await ImportAsync(@"G:\Cam");
        var original = Store.AllClips().Single();
        Fs.MountVolume("USB-ORIG", null);
        Fs.RemoveFile(@"G:\Cam\a.mp4");
        await Clips.CheckFilesAsync(default);
        Video(@"H:\Backup\a.mp4", 10, Mar12, fingerprint: "v1:a");
        var r = await ImportAsync(@"H:\Backup");
        Assert.Equal((0, 0, 1), (r.Added, r.Relinked, r.Relinks.Count));
        Assert.Equal((ClipStatus.Offline, @"g:\cam\a.mp4"), (Store.GetClip(original.Id)!.Status, Store.GetClip(original.Id)!.Path));
        var yes = await ImportAsync(@"H:\Backup", new ImportOptions { RelinkOffline = true });
        Assert.Equal(1, yes.Relinked);
    }

    [UnitFact("TRIP-F-001")]
    public async Task EveryImportProposesTripsAndNeverFailsBecauseOfThem()
    {
        // Hank's rule: Core proposes trips after each import that changed the catalog (App and CLI alike).
        for (var i = 0; i < 4; i++) Video($@"E:\Borrego\{i}.mp4", 30, Mar12.AddHours(i));
        var withTrips = new ImportService(Catalog, Events, Fs, Probe, Clock, trips: () => new TripService(Store));
        var dry = await withTrips.ImportAsync(@"E:\Borrego", new ImportOptions { DryRun = true }, null, default);
        Assert.Null(dry.Trips);
        Changes.Clear();
        var r = await withTrips.ImportAsync(@"E:\Borrego", ImportOptions.Default, null, default);
        Assert.Equal(1, r.Trips!.Proposed);
        Assert.Equal(TripStatus.Proposed, Assert.Single(Store.Trips()).Status);
        Assert.Contains(Changes, c => c.What.HasFlag(ChangeKind.Trips));
        // A failing proposal is reported, and the import still succeeds.
        Video(@"E:\Borrego\4.mp4", 30, Mar12.AddHours(5));
        var broken = new ImportService(Catalog, Events, Fs, Probe, Clock, trips: () => throw new InvalidOperationException("boom"));
        var b = await broken.ImportAsync(@"E:\Borrego", ImportOptions.Default, null, default);
        Assert.Equal((1, "boom"), (b.Added, b.TripError));
        // Nothing new: no proposal run.
        Assert.Null((await withTrips.ImportAsync(@"E:\Borrego", ImportOptions.Default, null, default)).Trips);
    }

    [UnitFact("CAT-F-004,CAT-F-006")]
    public async Task RealFileTimesWithTickPrecisionCountAsUnchanged()
    {
        // Bobby's repro: NTFS mtimes have 100 ns ticks; the catalog stores milliseconds. Untouched files must be
        // Ok on a file check and Unchanged on re-import (not Changed, not re-probed).
        var mtime = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc).AddTicks(1234567);
        for (var i = 0; i < 5; i++) Video($@"E:\Daily\DAY_0{i}.MOV", 10, Mar12.AddDays(i), mtimeUtc: mtime);
        await ImportAsync(@"E:\Daily");
        Fs.RemoveFile(@"E:\Daily\DAY_00.MOV");
        Fs.RemoveFile(@"E:\Daily\DAY_01.MOV");
        var check = await Clips.CheckFilesAsync(default);
        Assert.Equal(new FileCheckReport(3, 2, 0, 0), check);
        Probe.Probed.Clear();
        var again = await ImportAsync(@"E:\Daily");
        Assert.Equal((0, 3, 0), (again.Added, again.Unchanged, again.Updated));
        Assert.Empty(Probe.Probed);                                     // nothing re-probed
    }

    [UnitFact("CAT-F-002")]
    public async Task DryRunReportsWithoutWriting()
    {
        Video(@"E:\V\a.mp4", 5, Mar12);
        Video(@"E:\V\b.mp4", 5, Mar12);
        var r = await ImportAsync(@"E:\V", new ImportOptions { DryRun = true });
        Assert.Equal(2, r.Added);
        Assert.Equal(0, Store.ClipCount());
    }
}
