// TripService tests on a real temp SQLite catalog (owner: Dale). SDD 4.5, 4.11, 4.13; TRIP-F-001..005.
using System.Text.Json;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.Testing;
using Reelkeeper.TestKit;

namespace Reelkeeper.Catalog.Tests;

public class TripTests(Xunit.Abstractions.ITestOutputHelper output) : CatalogTestBase
{
    TripService Trips => new(Store);
    int n;

    ClipId Clip(string folder, DateTime local, GeoPoint? gps = null, CaptureSource src = CaptureSource.QuickTimeCreationDate)
    {
        n++;
        var name = $"C{n:D4}.MOV";
        var captured = CaptureTime.FromLocal(local, null, src);
        return Store.AddClip(new NewClip
        {
            Location = new FileLocation("VOL-T", $@"{folder}\{name}".ToLowerInvariant(), $@"T:\{folder}\{name}"),
            Folder = $@"T:\{folder}", FileSize = 100 + n, FileModifiedUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Fingerprint = $"v1:{100 + n}:h{n}:3000", Captured = captured,
            Media = FakeMediaProbe.Video(TimeSpan.FromSeconds(3), captured, gps: gps), ImportedAtUtc = Clock.UtcNow,
        });
    }

    List<ClipId> Days(string folder, DateTime start, int count, double everyHours = 6, GeoPoint? gps = null) =>
        Enumerable.Range(0, count).Select(i => Clip(folder, start.AddHours(i * everyHours), gps)).ToList();

    static readonly DateTime T0 = new(2019, 3, 12, 9, 0, 0);

    [UnitFact("TRIP-F-001")]
    public void ProposesTripsFromGapsAndDistanceWithDefaultNames()
    {
        Days("Borrego", T0, 6, 8, new GeoPoint(33.25, -116.37));                    // 2019-03-12 09:00 .. 14 01:00
        Days("Seattle", T0.AddDays(10), 3, 1, new GeoPoint(47.60, -122.33));        // same day,
        Days("Portland", T0.AddDays(10).AddHours(4), 3, 1, new GeoPoint(45.51, -122.67));   // ~230 km on
        Clip("Loose", T0.AddDays(40)); Clip("Loose", T0.AddDays(41).AddHours(7));   // two clips: no trip
        var r = Trips.Propose();
        Assert.Equal(3, r.Proposed);
        var names = Trips.List(TripStatus.Proposed).Select(t => t.Name).Order().ToList();
        Assert.Equal(["Borrego 2019-03-12..14", "Portland 2019-03-22", "Seattle 2019-03-22"], names);
    }

    [UnitFact("TRIP-F-001")]
    public void ALongDailySeriesIsSplitAtItsLargestGapsIntoPartsOfAtMostFourteenDays()
    {
        // 60 daily clips; 29, 28.5, 28 and 27.5 h gaps after days 11, 23, 35, 47 (as the fixtures)
        var special = new Dictionary<int, TimeSpan> { [11] = TimeSpan.FromHours(6), [12] = TimeSpan.FromHours(11),
            [23] = TimeSpan.FromHours(6), [24] = TimeSpan.FromHours(10.5), [35] = TimeSpan.FromHours(6),
            [36] = TimeSpan.FromHours(10), [47] = TimeSpan.FromHours(6), [48] = TimeSpan.FromHours(9.5) };
        var start = new DateTime(2016, 3, 1);
        var ids = Enumerable.Range(0, 60).Select(d => Clip("Daily", start.AddDays(d) + special.GetValueOrDefault(d, TimeSpan.FromHours(9)))).ToList();
        Assert.Equal(5, Trips.Propose().Proposed);
        var parts = Trips.List(TripStatus.Proposed).OrderBy(t => t.StartLocal).Select(t => Trips.Get(t.Id)!.Clips.ToHashSet()).ToList();
        for (int p = 0; p < 5; p++) Assert.True(parts[p].SetEquals(ids.Skip(12 * p).Take(12)), $"part {p + 1}");
    }

    [UnitFact("TRIP-F-001")]
    public void ClipsDatedOnlyByTheirFileTimeAreLeftOut()
    {
        for (int i = 0; i < 4; i++) Clip("Copied", T0.AddHours(i), src: CaptureSource.FileMtime);
        var r = Trips.Propose();
        Assert.Equal((0, 0, 4), (r.Proposed, r.ClipsConsidered, r.ClipsSkippedMtimeOnly));
    }

    [UnitFact("TRIP-F-005")]
    public void ReproposingNeverTouchesAcceptedTripsNorAutoAddsNewClips()
    {
        var first = Days("Borrego", T0, 4);
        Trips.Propose();
        var t = Trips.List().Single();
        Trips.Rename(t.Id, "Desert");                       // a user change: Accepted
        var late = Clip("Borrego", T0.AddHours(2));         // a new clip inside its dates
        Trips.Propose();
        var after = Trips.Get(t.Id)!;
        Assert.Equal(("Desert", TripStatus.Accepted), (after.Name, after.Status));
        Assert.True(after.Clips.ToHashSet().SetEquals(first));
        Assert.Equal([late], Trips.CandidatesFor(t.Id));    // offered, not added
        Assert.Single(Trips.List());                        // nothing new proposed over it
    }

    [UnitFact("TRIP-F-002,TRIP-F-005")]
    public void ADismissedTripIsNotProposedAgainAndProposalsAreRecomputedNotDuplicated()
    {
        Days("A", T0, 4);
        Days("B", T0.AddDays(5), 4);
        Trips.Propose();
        Trips.Propose();
        Assert.Equal(2, Trips.List(TripStatus.Proposed).Count);
        var a = Trips.List().OrderBy(t => t.StartLocal).First();
        Trips.Dismiss(a.Id);
        Trips.Propose();
        Assert.Single(Trips.List(TripStatus.Proposed));
        Assert.Equal(TripStatus.Dismissed, Trips.Get(a.Id)!.Status);
        Assert.Equal(4, Trips.Get(a.Id)!.Clips.Count);       // it keeps its clip set
    }

    [UnitFact("TRIP-F-002")]
    public void MergeSplitCreateAndMembershipChangesMakeTripsAccepted()
    {
        Days("A", T0, 4);
        Days("B", T0.AddDays(5), 4);
        Trips.Propose();
        var ts = Trips.List().OrderBy(t => t.StartLocal).Select(t => t.Id).ToList();
        var merged = Trips.Merge(ts, "Spring");
        var m = Trips.Get(merged)!;
        Assert.Equal(("Spring", TripStatus.Accepted, 8), (m.Name, m.Status, m.Clips.Count));
        Assert.Single(Trips.List());
        var second = Trips.Split(merged, T0.AddDays(3));
        Assert.Equal(4, Trips.Get(merged)!.Clips.Count);
        Assert.Equal((TripStatus.Accepted, 4), (Trips.Get(second)!.Status, Trips.Get(second)!.Clips.Count));
        Assert.Throws<ArgumentException>(() => Trips.Split(second, T0.AddYears(5)));
        // manual create takes a clip out of its old trip: a clip is in at most one trip
        var moved = Trips.Get(second)!.Clips[0];
        var made = Trips.Create("Mine", [moved]);
        Assert.Equal(made, Store.TripOfClip(moved));
        Assert.Equal(3, Trips.Get(second)!.Clips.Count);
        Trips.RemoveClips(second, [Trips.Get(second)!.Clips[0]]);
        Assert.Equal(2, Trips.Get(second)!.Clips.Count);
    }

    [UnitFact("TRIP-F-003")]
    public void TripKeywordsAreCopiedToItsClipsAndRemovedOnlyWhereTheTripPutThem()
    {
        var clips = Days("Borrego", T0, 3);
        Trips.Propose();
        var t = Trips.List().Single().Id;
        var user = Store.GetOrCreateKeyword(Store.GetOrCreateKeyword(null, "Places"), "Borrego");
        Store.AddKeyword([Item(clips[0])], user, KeywordSource.User);      // the user tagged one clip directly
        var kw = Trips.AddKeyword(t, "Places > Borrego");
        Assert.Equal(user, kw);
        Assert.Equal(TripStatus.Accepted, Trips.Get(t)!.Status);
        Assert.All(clips, c => Assert.Contains(kw, Store.GetItem(Item(c))!.Keywords));
        Trips.RemoveKeyword(t, kw);
        Assert.Contains(kw, Store.GetItem(Item(clips[0]))!.Keywords);       // the user's own stays
        Assert.DoesNotContain(kw, Store.GetItem(Item(clips[1]))!.Keywords);
        Assert.DoesNotContain(kw, Store.GetItem(Item(clips[2]))!.Keywords);
    }

    [UnitTheory("TRIP-F-001")]
    [InlineData("2019-03-12", "2019-03-15", "Borrego 2019-03-12..15")]
    [InlineData("2019-03-30", "2019-04-02", "Borrego 2019-03-30..04-02")]
    [InlineData("2019-12-30", "2020-01-02", "Borrego 2019-12-30..2020-01-02")]
    [InlineData("2019-03-12", "2019-03-12", "Borrego 2019-03-12")]
    public void DefaultNamesFor(string from, string to, string want) => DefaultNames(from, to, want);

    [UnitFact("TRIP-F-001,TRIP-F-005")]
    public void ProposingAfterEveryImportKeepsUnchangedProposalsAndTheirIds()
    {
        Days("A", T0, 4);
        Days("B", T0.AddDays(5), 4);
        Trips.Propose();
        var before = Trips.List(TripStatus.Proposed).Select(t => t.Id.Value).Order().ToList();
        Trips.Propose();
        Assert.Equal(before, Trips.List(TripStatus.Proposed).Select(t => t.Id.Value).Order().ToList());
        Days("C", T0.AddDays(10), 3);                       // an import adds a new outing
        Assert.Equal(3, Trips.Propose().Proposed);
        Assert.True(before.All(id => Trips.Get(new TripId(id)) != null), "existing proposals survive a later import");
    }

    [PerfFact("TRIP-F-001")]
    public void ProposingOverTwentyThousandClipsIsFast()
    {
        using (var tx = Store.Begin())
        {
            var start = new DateTime(2010, 1, 1, 9, 0, 0);
            for (int i = 0; i < 20_000; i++)   // bursts of 10 clips, a new outing every 3 days
                Clip("Bulk", start.AddDays(i / 10 * 3).AddMinutes(i % 10 * 20));
            tx.Commit();
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(2000, Trips.Propose().Proposed);
        var first = sw.Elapsed;
        sw.Restart();
        Trips.Propose();                                     // the after-every-import case: nothing changed
        output.WriteLine($"propose over 20,000 clips: {first.TotalSeconds:0.00} s; rerun: {sw.Elapsed.TotalSeconds:0.00} s");
        Assert.True(first < TimeSpan.FromSeconds(10) && sw.Elapsed < TimeSpan.FromSeconds(5),
                    $"propose took {first.TotalSeconds:0.0} s, rerun {sw.Elapsed.TotalSeconds:0.0} s");
    }

    [UnitFact("TRIP-F-001,TRIP-F-004")]
    public void TwoTripsFromOneFolderOnOneDayGetDistinctNames()
    {
        Days("Phone", T0, 3, 0.5, new GeoPoint(47.60, -122.33));                // Seattle, morning
        Days("Phone", T0.AddHours(5), 3, 1, new GeoPoint(45.51, -122.67));      // Portland, afternoon
        Trips.Propose();
        var names = Trips.List(TripStatus.Proposed).OrderBy(t => t.StartLocal).Select(t => t.Name).ToList();
        Assert.Equal(2, names.Distinct().Count());
        Assert.Equal("Phone 2019-03-12", names[0]);
        Assert.Equal("Phone 2019-03-12 14:00-16:00", names[1]);
    }

    [UnitFact("TRIP-F-003")]
    public void AfterAMergeTheMergedTripCanRemoveKeywordsTheOldTripsAdded()
    {
        var a = Days("A", T0, 3);
        var b = Days("B", T0.AddDays(5), 3);
        Trips.Propose();
        var ts = Trips.List().OrderBy(t => t.StartLocal).Select(t => t.Id).ToList();
        var kw = Trips.AddKeyword(ts[1], "Places > Coast");          // added by the trip that gets merged away
        Trips.AddKeyword(ts[0], "Places > Coast");                     // and by the survivor (duplicate copies)
        var merged = Trips.Merge(ts);
        Trips.RemoveKeyword(merged, kw);
        Assert.All(a.Concat(b), c => Assert.DoesNotContain(kw, Store.GetItem(Item(c))!.Keywords));
    }

    void DefaultNames(string from, string to, string want)
    {
        var a = Store.GetClip(Clip("Trips\\Borrego", DateTime.Parse(from).AddHours(10)))!;
        var b = Store.GetClip(Clip("Other", DateTime.Parse(to).AddHours(12)))!;
        var c = Store.GetClip(Clip("Trips\\Borrego", DateTime.Parse(to).AddHours(11)))!;
        Assert.Equal(want, TripService.DefaultName([a, b, c]));
    }

    // The fixture manifest's expected trips (tools/fixtures) through the same grouping rule.
    [UnitFact("TRIP-F-001")]
    public void FixtureTimestampsGiveTheExpectedTrips()
    {
        var man = Path.Combine(TestEnv.FixturesDir, "manifest.json");
        Assert.True(File.Exists(man), $"fixtures missing ({man}): run tools\\fixtures\\make-fixtures.ps1");
        var want = new Dictionary<string, HashSet<ClipId>>();
        var none = new HashSet<ClipId>();
        foreach (var f in JsonDocument.Parse(File.ReadAllText(man)).RootElement.GetProperty("files").EnumerateArray())
        {
            if (f.GetProperty("broken").GetBoolean()) continue;
            var e = f.GetProperty("expect");
            string? S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var src = S("captured_src") switch
            {
                "quicktime_creationdate" => CaptureSource.QuickTimeCreationDate, "creation_time" => CaptureSource.CreationTime,
                "filename" => CaptureSource.FileName, _ => CaptureSource.FileMtime,
            };
            var local = DateTime.Parse(S("captured_local") ?? S("captured_utc")!.TrimEnd('Z'));   // one zone: shape kept
            GeoPoint? gps = e.TryGetProperty("lat", out var la) && la.ValueKind == JsonValueKind.Number
                ? new GeoPoint(la.GetDouble(), e.GetProperty("lon").GetDouble()) : null;
            var path = f.GetProperty("path").GetString()!;
            var id = Clip(Path.GetDirectoryName(path) is { Length: > 0 } d ? d : "out", local, gps, src);
            if (S("trip") is { } trip) (want.TryGetValue(trip, out var s) ? s : want[trip] = []).Add(id);
            else none.Add(id);
        }
        Trips.Propose();
        var got = Trips.List(TripStatus.Proposed).Select(t => Trips.Get(t.Id)!.Clips.ToHashSet()).ToList();
        Assert.Equal(want.Count, got.Count);
        foreach (var (label, set) in want) Assert.True(got.Any(g => g.SetEquals(set)), $"trip {label} not proposed as expected");
        Assert.DoesNotContain(got, g => g.Overlaps(none));
    }
}
