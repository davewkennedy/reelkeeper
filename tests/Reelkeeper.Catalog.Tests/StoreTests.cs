using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.TestKit;

namespace Reelkeeper.Catalog.Tests;

/// <summary>The store's records, queries, smart rules and trees.</summary>
public sealed class StoreTests : CatalogTestBase
{
    private static readonly DateTime Mar12 = new(2019, 3, 12, 10, 0, 0);

    [UnitFact("CAT-F-004")]
    public void IdentityIsVolumeAndRelativePath()
    {
        var c = AddClip("Trips", "a.mp4", Mar12);
        Assert.Equal(c, Store.FindClip("VOL-E", @"trips\a.mp4")!.Id);
        Assert.Null(Store.FindClip("VOL-F", @"trips\a.mp4"));
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => AddClip("Trips", "a.mp4", Mar12));   // UNIQUE
        Assert.Equal(1, Store.ClipCount());
    }

    [UnitFact("CAT-F-008")]
    public void RemoveFromCatalogTakesMomentsTripsAndCollectionEntries()
    {
        var a = AddClip("T", "a.mp4", Mar12, 60);
        var b = AddClip("T", "b.mp4", Mar12.AddHours(1));
        var m = Store.AddMoment(a, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(9));
        var col = Store.AddCollection("C", CollectionKind.Manual, null);
        Store.AddToCollection(col, [Item(a), Store.ItemOfMoment(m), Item(b)]);
        var kw = Store.GetOrCreateKeyword(null, "Beach");
        Store.AddKeyword([Item(a), Store.ItemOfMoment(m)], kw, KeywordSource.User);
        var trip = Store.AddTrip("Borrego", TripStatus.Accepted, [a]);

        Store.RemoveClips([a]);

        Assert.Null(Store.GetClip(a));
        Assert.Null(Store.GetMoment(m));
        Assert.Equal([Item(b)], Ids(new Scope.Collection(col)));
        Assert.Null(Store.GetTrip(trip));                       // its only clip went: the empty trip goes too
        Assert.Empty(Store.KeywordCounts(Ids(Scope.Everything)));
        Assert.NotNull(Store.GetKeyword(kw));                   // the keyword itself stays
        Assert.Equal(1, Store.ClipCount());
    }

    [UnitFact("ORG-F-001,ORG-F-002,ORG-F-004")]
    public void BatchRatingFlagLabelTitleCaption()
    {
        var items = Enumerable.Range(0, 5).Select(i => Item(AddClip("F", $"{i}.mp4", Mar12.AddMinutes(i)))).ToList();
        Store.SetRating(items, 4);
        Store.SetFlag(items[..2], Flag.Pick);
        Store.SetLabel(items[1..3], ColorLabel.Green);
        Store.SetTitle([items[0]], "  Sunset  ");
        Store.SetCaption([items[0]], "At the dunes");
        var recs = Store.GetItems(items);
        Assert.All(recs, r => Assert.Equal(4, r.Rating));
        Assert.Equal([Flag.Pick, Flag.Pick, Flag.None, Flag.None, Flag.None], recs.Select(r => r.Flag));
        Assert.Equal([ColorLabel.None, ColorLabel.Green, ColorLabel.Green, ColorLabel.None, ColorLabel.None], recs.Select(r => r.Label));
        Assert.Equal("Sunset", recs[0].Title);
        Assert.Equal("At the dunes", recs[0].Caption);
        Assert.Throws<ArgumentOutOfRangeException>(() => Store.SetRating(items, 6));
        Store.SetTitle([items[0]], " ");
        Assert.Null(Store.GetItem(items[0])!.Title);
    }

    [UnitFact("ORG-F-003")]
    public void HierarchicalKeywordsMatchDescendantsAndKeepSources()
    {
        var a = Item(AddClip("F", "a.mp4", Mar12));
        var b = Item(AddClip("F", "b.mp4", Mar12));
        var places = Store.GetOrCreateKeyword(null, "Places");
        var ca = Store.GetOrCreateKeyword(places, "California");
        var borrego = Store.GetOrCreateKeyword(ca, "Borrego");
        Assert.Equal(borrego, Store.GetOrCreateKeyword(ca, "borrego"));       // case-insensitive siblings
        Store.AddKeyword([a], borrego, KeywordSource.User);
        Store.AddKeyword([a, b], borrego, KeywordSource.FromTrip(new TripId(7)));
        Assert.Equal([a, b], Ids(Scope.Everything, new ItemFilter { Keywords = [places] }));   // descendants match
        Assert.Equal([borrego], Store.GetItem(a)!.Keywords);                   // de-duplicated over sources
        Store.RemoveKeyword([a, b], borrego, KeywordSource.FromTrip(new TripId(7)));
        Assert.Equal([a], Ids(Scope.Everything, new ItemFilter { Keywords = [borrego] }));   // the user's copy stays
        Assert.Throws<ArgumentException>(() => Store.GetOrCreateKeyword(null, "a > b"));
    }

    [UnitFact("MOM-F-002,MOM-F-005")]
    public void MomentsHaveTheirOwnRecordsAndDeleteCleanly()
    {
        var c = AddClip("F", "a.mp4", Mar12, 60);
        var m = Store.AddMoment(c, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20));
        var mi = Store.ItemOfMoment(m);
        Store.SetRating([mi], 5);
        Store.SetTitle([mi], "The jump");
        Assert.Equal(0, Store.GetItem(Item(c))!.Rating);
        Store.UpdateMoment(m, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(22));
        Assert.Equal(TimeSpan.FromSeconds(12), Store.GetMoment(m)!.Start);
        var col = Store.AddCollection("C", CollectionKind.Manual, null);
        Store.AddToCollection(col, [mi]);
        Store.DeleteMoment(m);
        Assert.Null(Store.GetMoment(m));
        Assert.Null(Store.GetItem(mi));
        Assert.Empty(Ids(new Scope.Collection(col)));
        Assert.Equal([Item(c)], Ids(Scope.Everything, new ItemFilter { Text = "a" }));
    }

    [UnitFact("FIND-F-001,FIND-F-002,FIND-F-003")]
    public void FiltersCombineAndSearchFindsClipsAndMoments()
    {
        var a = AddClip("Trips", "beach_day.mp4", Mar12, 30, "Apple", "iPhone 12");
        var b = AddClip("Trips", "hike.mp4", Mar12.AddDays(1), 30, "GoPro", "HERO9");
        var c = AddClip("Home", "birthday.mov", new DateTime(2020, 6, 1, 18, 0, 0));
        var m = Store.AddMoment(b, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5));
        Store.SetCaption([Store.ItemOfMoment(m)], "eagle over the beach");
        Store.SetRating([Item(a), Store.ItemOfMoment(m)], 4);

        // Text: file names (clips) and captions; the moment matches on its own text.
        Assert.Equal([Item(a), Store.ItemOfMoment(m)], Ids(Scope.Everything, new ItemFilter { Text = "beach" }));
        Assert.Equal([Item(a)], Ids(Scope.Everything, new ItemFilter { Text = "beach day" }));
        Assert.Empty(Ids(Scope.Everything, new ItemFilter { Text = "\"; DROP TABLE items; --" }));
        // Combined: rating + camera (the moment matches the camera through its clip).
        var page = Store.Query(new ItemQuery { Filter = new ItemFilter { MinRating = 3, Camera = "gopro" } });
        Assert.Equal(1, page.TotalCount);
        Assert.Equal(ItemKind.Moment, page.Items[0].Kind);
        Assert.Equal(Mar12.AddDays(1).AddSeconds(1), page.Items[0].Captured.Local);   // clip time + start
        // Dates (local days), folder, kinds.
        Assert.Equal([Item(c)], Ids(Scope.Everything, new ItemFilter { From = new DateOnly(2020, 1, 1) }));
        Assert.Equal(3, Ids(new Scope.Folder(@"E:\Trips")).Count);
        Assert.Equal(2, Ids(new Scope.Folder(@"e:\trips"), new ItemFilter { Kinds = new HashSet<ItemKind> { ItemKind.Clip } }).Count);
        Assert.Equal(4, Store.Query(new ItemQuery()).TotalCount);
    }

    [UnitFact("BRW-F-007")]
    public void SortsAndPagesAreStable()
    {
        var x = AddClip("F", "b.mp4", Mar12.AddHours(2), 5);
        var y = AddClip("F", "a.mp4", Mar12, 50);
        var z = AddClip("F", "c.mp4", Mar12.AddHours(1), 20);
        Store.SetRating([Item(z)], 5);
        List<ClipId> Order(SortField f, bool desc = false) =>
            [.. Store.Query(new ItemQuery { Sort = new SortOrder(f, desc) }).Items.Select(i => i.ClipId)];
        Assert.Equal([y, z, x], Order(SortField.CapturedAt));
        Assert.Equal([x, z, y], Order(SortField.CapturedAt, desc: true));
        Assert.Equal([y, x, z], Order(SortField.Name));
        Assert.Equal([x, z, y], Order(SortField.Duration));
        Assert.Equal([z, y, x], Order(SortField.Rating, desc: true));
        Assert.Equal([x, y, z], Order(SortField.ImportedAt));
        var page2 = Store.Query(new ItemQuery { Offset = 1, Count = 1 });
        Assert.Equal(3, page2.TotalCount);
        Assert.Equal(z, Assert.Single(page2.Items).ClipId);
    }

    [UnitFact("COL-F-002,COL-F-003,COL-F-004")]
    public void ManualAndSmartCollections()
    {
        var a = AddClip("F", "a.mp4", Mar12, 120, "GoPro", "HERO9");
        var b = AddClip("F", "b.mp4", Mar12, 5);
        var manual = Store.AddCollection("Best", CollectionKind.Manual, null);
        Store.AddToCollection(manual, [Item(b)]);
        Assert.Equal([Item(b)], Ids(new Scope.Collection(manual)));
        var rule = new RuleGroup(RuleMatch.All, [
            new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "3"),
            new RuleGroup(RuleMatch.Any, [
                new RuleCondition(RuleField.Duration, RuleOp.AtLeast, "60"),
                new RuleCondition(RuleField.Camera, RuleOp.Contains, "gopro")]),
        ]);
        var smart = Store.AddCollection("Good long", CollectionKind.Smart, rule);
        Assert.Empty(Ids(new Scope.Collection(smart)));
        Store.SetRating([Item(a), Item(b)], 4);                       // updates automatically (COL-F-004)
        Assert.Equal([Item(a)], Ids(new Scope.Collection(smart)));
        Assert.Equal(1, Store.Collections().Single(c => c.Id == smart).ItemCount);
        Assert.Throws<InvalidOperationException>(() => Store.AddToCollection(smart, [Item(b)]));
        // The rule round-trips through JSON.
        Assert.Equal(rule.Rules.Count, ((RuleGroup)Store.GetCollection(smart)!.Rule!).Rules.Count);
    }

    [UnitFact("COL-F-001,DATE-F-001")]
    public void FolderAndDateTreesWithCounts()
    {
        AddClip(@"Videos\2019", "a.mp4", Mar12);
        AddClip(@"Videos\2019", "b.mp4", Mar12.AddDays(20));
        AddClip(@"Videos\2020\June", "c.mp4", new DateTime(2020, 6, 1, 9, 0, 0));
        var root = Store.FolderTree();
        Assert.Equal(3, root.Count);
        var e = Assert.Single(root.Children);
        Assert.Equal(@"E:\", e.Path);
        var videos = Assert.Single(e.Children);
        Assert.Equal((@"E:\Videos", 3), (videos.Path, videos.Count));
        Assert.Equal([(@"E:\Videos\2019", 2), (@"E:\Videos\2020", 1)], videos.Children.Select(c => (c.Path, c.Count)));
        var years = Store.DateTree();
        Assert.Equal([(2019, 2), (2020, 1)], years.Select(y => (y.Year, y.Count)));
        Assert.Equal([(3, 1), (4, 1)], years[0].Children.Select(m => (m.Month!.Value, m.Count)));
        Assert.Equal(3, Store.Timeline().Sum(d => d.Count));
        Assert.Equal(2, Ids(new Scope.Date(2019)).Count);
        Assert.Single(Ids(new Scope.Date(2019, 3, 12)));
    }

    [UnitFact("CAT-F-009")]
    public void ChangedFileKeepsRecordsAndFlagsOutOfRangeMoments()
    {
        var c = AddClip("F", "a.mp4", Mar12, 60);
        Store.SetRating([Item(c)], 5);
        var m = Store.AddMoment(c, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(50));
        Store.UpdateClipFile(c, 999, DateTime.UtcNow, "v1:new", Reelkeeper.Testing.FakeMediaProbe.Video(TimeSpan.FromSeconds(30)));
        var clip = Store.GetClip(c)!;
        Assert.Equal(ClipStatus.Changed, clip.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), clip.Duration);
        Assert.Equal(5, Store.GetItem(Item(c))!.Rating);
        Assert.True(Store.GetMoment(m)!.OutOfRange);
    }

    [UnitFact("CAT-F-010")]
    public void OfflineAndMissingKeepRecords()
    {
        var c = AddClip("F", "a.mp4", Mar12);
        Store.SetTitle([Item(c)], "Keep me");
        Store.SetStatus([c], ClipStatus.Offline);
        Assert.Equal([Item(c)], Ids(Scope.Everything, new ItemFilter { Statuses = new HashSet<ClipStatus> { ClipStatus.Offline } }));
        Store.SetStatus([c], ClipStatus.Missing);
        Assert.Equal("Keep me", Store.GetItem(Item(c))!.Title);
        Store.Relink(c, new FileLocation("VOL-F", @"new\a.mp4", @"F:\New\a.mp4"), @"F:\New");
        Assert.Equal((ClipStatus.Ok, @"F:\New\a.mp4"), (Store.GetClip(c)!.Status, Store.GetClip(c)!.Path));
    }

    [UnitFact("TRIP-F-005")]
    public void AClipIsInAtMostOneLiveTrip()
    {
        var a = AddClip("F", "a.mp4", Mar12);
        var t1 = Store.AddTrip("One", TripStatus.Accepted, [a]);
        var t2 = Store.AddTrip("Two", TripStatus.Proposed, [a]);
        Assert.Equal(t2, Store.TripOfClip(a));
        Assert.Null(Store.GetTrip(t1));                     // emptied live trip removed
        var dismissed = Store.AddTrip("Gone", TripStatus.Dismissed, [a]);
        Assert.Equal(t2, Store.TripOfClip(a));               // dismissed trips keep their set without taking the clip
        Assert.Single(Store.GetTrip(dismissed)!.Clips);
    }
}
