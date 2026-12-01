// Right panel, timeline and filmstrip logic (META-F-002/003/004,
// ORG-F-002..005, DATE-F-002, BRW-F-004). Owner: John Redcorn.
using Reelkeeper.App.Services;
using Reelkeeper.App.Viewer.ViewModels;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.TestKit;

namespace Reelkeeper.App.Tests.Viewer;

/// <summary>Item records + organize operations in memory (IItemReader + IOrganizeService).</summary>
public sealed class FakeOrganize : IItemReader, IOrganizeService
{
    public Dictionary<ItemId, ItemRecord> Records { get; } = [];
    readonly Dictionary<KeywordId, (KeywordId? Parent, string Name)> _kw = [];
    public List<string> Calls { get; } = [];
    long _next = 1;

    public ItemRecord AddItem(ItemId id, ClipId clip, ItemKind kind = ItemKind.Clip, MomentId? moment = null)
        => Records[id] = new ItemRecord { Id = id, Kind = kind, ClipId = clip, MomentId = moment };

    void Each(IReadOnlyCollection<ItemId> items, Func<ItemRecord, ItemRecord> f) { foreach (var i in items) Records[i] = f(Records[i]); }

    public IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> items) => items.Where(Records.ContainsKey).Select(i => Records[i]).ToList();
    public IReadOnlyList<KeywordInfo> KeywordsOf(IReadOnlyCollection<ItemId> items)
        => GetItems(items).SelectMany(r => r.Keywords.Distinct()).GroupBy(k => k)
           .Select(g => new KeywordInfo(g.Key, _kw[g.Key].Name, PathOf(g.Key), g.Count())).OrderBy(k => k.FullPath).ToList();
    string PathOf(KeywordId id) => _kw[id].Parent is { } p ? PathOf(p) + " > " + _kw[id].Name : _kw[id].Name;

    public void SetRating(IReadOnlyCollection<ItemId> items, int rating) { Calls.Add($"rating {rating} x{items.Count}"); Each(items, r => r with { Rating = rating }); }
    public void SetFlag(IReadOnlyCollection<ItemId> items, Flag flag) { Calls.Add($"flag {flag}"); Each(items, r => r with { Flag = flag }); }
    public void SetLabel(IReadOnlyCollection<ItemId> items, ColorLabel label) { Calls.Add($"label {label}"); Each(items, r => r with { Label = label }); }
    public void SetTitle(IReadOnlyCollection<ItemId> items, string? title) { Calls.Add($"title {title} x{items.Count}"); Each(items, r => r with { Title = title }); }
    public void SetCaption(IReadOnlyCollection<ItemId> items, string? caption) { Calls.Add($"caption {caption}"); Each(items, r => r with { Caption = caption }); }
    public KeywordId AddKeyword(IReadOnlyCollection<ItemId> items, string keywordPath)
    {
        KeywordId? parent = null;
        foreach (var name in Keyword.ParsePath(keywordPath))
        {
            var found = _kw.FirstOrDefault(k => k.Value.Parent == parent && k.Value.Name == name).Key;
            if (found == default) { found = new KeywordId(_next++); _kw[found] = (parent, name); }
            parent = found;
        }
        AddKeyword(items, parent!.Value);
        return parent!.Value;
    }
    public void AddKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword)
        => Each(items, r => r.Keywords.Contains(keyword) ? r : r with { Keywords = [.. r.Keywords, keyword] });
    public void RemoveKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword)
        => Each(items, r => r with { Keywords = r.Keywords.Where(k => k != keyword).ToList() });
    public IReadOnlyList<KeywordNode> KeywordTree() => [];
    public KeywordId? FindKeyword(string keywordPath) => null;
    public void RenameKeyword(KeywordId keyword, string name) { }
    public void DeleteKeyword(KeywordId keyword) { }
    public List<KeywordInfo> SuggestResult { get; } = [];
    public IReadOnlyList<KeywordInfo> Suggest(IReadOnlyCollection<ItemId> items, int count = 10) => SuggestResult;
}

public sealed class FakeNavigation(IReadOnlyList<DayCount> days) : INavigationService
{
    public FolderNode FolderTree() => new("", "", 0, []);
    public IReadOnlyList<DateNode> DateTree() => [];
    public IReadOnlyList<DayCount> Timeline() => days;
}

public sealed class FakeItemView(IReadOnlyList<ItemSummary> items) : IItemView
{
    public int Count => items.Count;
    public ItemSummary? TryGet(int index) => index >= 0 && index < items.Count ? items[index] : null;
    public Task<ItemSummary?> GetAsync(int index, CancellationToken ct = default) => Task.FromResult(TryGet(index));
    public int IndexOf(ItemId id) { for (int i = 0; i < items.Count; i++) if (items[i].Id == id) return i; return -1; }
    public event EventHandler? Reset { add { } remove { } }
    public event EventHandler? Loaded { add { } remove { } }
}

public sealed class BrowseWithView(IItemView view) : IBrowseContext
{
    public IItemView Items => view;
    public ItemId? Active { get; private set; }
    public IReadOnlyList<ItemId> Selection { get; private set; } = [];
    public void SetActive(ItemId id) => SetSelection([id], id);
    public void SetSelection(IEnumerable<ItemId> ids, ItemId? active) { Selection = ids.ToList(); Active = active; Changed?.Invoke(this, EventArgs.Empty); }
    public event EventHandler? Changed;
}

public class PanelTests
{
    readonly FakeClipsAndMoments svc = new();
    readonly FakeOrganize org = new();
    readonly FakeBrowse browse = new();
    static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    MetadataPanelViewModel Meta() => new(new EditTargets(browse), org, org, svc, svc);
    KeywordPanelViewModel Kw() => new(new EditTargets(browse), org, org);

    (Clip clip, ItemRecord rec) ClipItem(string path = @"C:\v\a.mp4")
    {
        var c = svc.AddClip(path, S(10));
        return (c, org.AddItem(c.ItemId, c.Id));
    }

    [UnitFact("META-F-002")]
    public void Shows_clip_information_and_where_the_date_came_from()
    {
        var (c, _) = ClipItem();
        var vm = Meta();
        browse.SetActive(c.ItemId);
        Assert.Equal("Clip: a.mp4", vm.Heading);
        Assert.Contains(vm.Info, r => r.Label == "Date from" && r.Value.Contains("modified time"));
        Assert.Contains(vm.Info, r => r.Label == "Size" && r.Value.StartsWith("1920 × 1080"));
        Assert.True(vm.CanEditCaptureTime);
    }

    [UnitFact("ORG-F-002")]
    public async Task Moment_selected_edits_the_moment_and_says_so()
    {
        var (c, _) = ClipItem();
        var mid = svc.Add(c.Id, S(1), S(2.5));
        var m = svc.Get(mid)!;
        org.AddItem(m.ItemId, c.Id, ItemKind.Moment, mid);
        var vm = Meta();
        browse.SetActive(m.ItemId);
        Assert.StartsWith("Moment 0:01.0 – 0:02.5 of a.mp4", vm.Heading);
        Assert.False(vm.CanEditCaptureTime);
        vm.Title = "Jump";
        await vm.CommitTitle();
        Assert.Equal("Jump", org.Records[m.ItemId].Title);
        Assert.Null(org.Records[c.ItemId].Title);
    }

    [UnitFact("ORG-F-004")]
    public async Task Several_items_show_mixed_values_and_an_edit_applies_to_all()
    {
        var (a, _) = ClipItem(@"C:\v\a.mp4");
        var (b, _) = ClipItem(@"C:\v\b.mp4");
        org.Records[a.ItemId] = org.Records[a.ItemId] with { Rating = 2, Title = "x" };
        var vm = Meta();
        browse.SetSelection([a.ItemId, b.ItemId], a.ItemId);
        Assert.Equal("2 items: edits apply to all", vm.Heading);
        Assert.Null(vm.Rating);
        Assert.Equal("Mixed", vm.RatingText);
        Assert.Null(vm.Title);
        Assert.StartsWith("Mixed", vm.TitleHint);
        await vm.SetRating("4");
        Assert.Equal(4, org.Records[a.ItemId].Rating);
        Assert.Equal(4, org.Records[b.ItemId].Rating);
        Assert.Equal(4, vm.Rating);
    }

    [UnitFact("META-F-003")]
    public void Capture_time_correction_parses_local_time_and_offset()
    {
        var (c, _) = ClipItem();
        var vm = Meta();
        browse.SetActive(c.ItemId);
        vm.CaptureText = "2019-03-12 18:30";
        vm.OffsetText = "-07:00";
        vm.ApplyCaptureTime();
        var t = svc.Get(c.Id)!.Captured;
        Assert.Equal(new DateTime(2019, 3, 12, 18, 30, 0), t.Local);
        Assert.Equal(-420, t.OffsetMinutes);
        Assert.Equal(CaptureSource.User, t.Source);
        vm.CaptureText = "12/03/2019";
        vm.ApplyCaptureTime();
        Assert.StartsWith("Use the form", vm.Message);
    }

    [UnitFact("ORG-F-003,ORG-F-004")]
    public async Task Keywords_add_by_path_show_counts_and_remove()
    {
        var (a, _) = ClipItem(@"C:\v\a.mp4");
        var (b, _) = ClipItem(@"C:\v\b.mp4");
        var kw = Kw();
        browse.SetActive(a.ItemId);
        kw.NewKeyword = "Places > California > Borrego";
        await kw.Add();
        Assert.Equal("Places > California > Borrego", Assert.Single(kw.Keywords).FullPath);
        browse.SetSelection([a.ItemId, b.ItemId], a.ItemId);
        Assert.Equal("1 of 2", kw.Keywords[0].CountText);
        await kw.Remove(kw.Keywords[0]);
        Assert.Empty(kw.Keywords);
        Assert.Empty(org.Records[a.ItemId].Keywords);
    }

    [UnitFact("ORG-F-005")]
    public async Task Suggestions_are_shown_and_one_click_adds()
    {
        var (a, _) = ClipItem();
        var k = org.AddKeyword([a.ItemId], "Trips > Anza");
        org.RemoveKeyword([a.ItemId], k);
        org.SuggestResult.Add(new KeywordInfo(k, "Anza", "Trips > Anza", 3));
        var kw = Kw();
        browse.SetActive(a.ItemId);
        Assert.True(kw.HasSuggestions);
        await kw.AddSuggestion(kw.Suggestions[0]);
        Assert.Contains(k, org.Records[a.ItemId].Keywords);
    }

    [Fact]
    public void Timeline_groups_by_week_and_fills_gaps()
    {
        var days = new[] { new DayCount(new DateOnly(2024, 7, 1), 3), new DayCount(new DateOnly(2024, 7, 3), 2), new DayCount(new DateOnly(2024, 7, 22), 5) };
        var weeks = DateTimelineViewModel.Group(days, TimelineZoom.Week);
        Assert.Equal(4, weeks.Count);                      // 1, 8, 15, 22 July (Mondays)
        Assert.Equal([5, 0, 0, 5], weeks.Select(w => w.Count));
        Assert.Equal(new DateOnly(2024, 7, 1), weeks[0].From);
        Assert.Equal(new DateOnly(2024, 7, 7), weeks[0].To);
        Assert.Equal(22, DateTimelineViewModel.Group(days, TimelineZoom.Day).Count);
        Assert.Single(DateTimelineViewModel.Group(days, TimelineZoom.Month));
        Assert.Empty(DateTimelineViewModel.Group([], TimelineZoom.Week));
    }

    [Fact]
    public void Timeline_click_filters_the_grid_and_shift_click_extends()
    {
        var state = new BrowseState();
        var days = new[] { new DayCount(new DateOnly(2024, 7, 1), 3), new DayCount(new DateOnly(2024, 7, 22), 5) };
        var vm = new DateTimelineViewModel(new FakeNavigation(days), state) { Zoom = TimelineZoom.Day };
        Assert.Equal("8 items, Jul 2024 – Jul 2024", vm.Summary.Replace("Jul.", "Jul"));
        vm.Choose(vm.Buckets[21], extend: false);
        Assert.Equal(new DateOnly(2024, 7, 22), state.Filter.From);
        Assert.Equal(new DateOnly(2024, 7, 22), state.Filter.To);
        vm.Choose(vm.Buckets[0], extend: true);
        Assert.Equal(new DateOnly(2024, 7, 1), state.Filter.From);
        Assert.Equal(new DateOnly(2024, 7, 22), state.Filter.To);
        vm.ClearDates();
        Assert.Null(state.Filter.From);
    }

    static ItemSummary Summary(long id, ItemKind kind = ItemKind.Clip, double start = 0) => new()
    {
        Id = new ItemId(id), Kind = kind, ClipId = new ClipId(id), Path = $@"C:\v\{id}.mp4", FileName = $"{id}.mp4",
        Captured = CaptureTime.FromLocal(new DateTime(2024, 1, 1), null, CaptureSource.FileMtime),
        Duration = TimeSpan.FromSeconds(10), Start = TimeSpan.FromSeconds(start), Width = 1, Height = 1,
    };

    [UnitFact("BRW-F-004")]
    public async Task Filmstrip_shows_a_window_of_the_view_around_the_active_item()
    {
        var items = Enumerable.Range(1, 500).Select(i => Summary(i, i == 251 ? ItemKind.Moment : ItemKind.Clip, i == 251 ? 4 : 0)).ToList();
        var b = new BrowseWithView(new FakeItemView(items));
        var vm = new FilmstripViewModel(b, null, (ThumbnailCache?)null);
        b.SetActive(new ItemId(250));
        await vm.Rebuild();
        Assert.Equal(2 * FilmstripViewModel.HalfWindow + 1, vm.Items.Count);
        Assert.Equal(new ItemId(250), vm.Active!.Summary.Id);
        Assert.Equal("250 of 500", vm.PositionText);
        Assert.True(vm.Items.Single(i => i.Summary.Id == new ItemId(251)).IsMoment);
        await vm.Move(+1);
        Assert.Equal(new ItemId(251), b.Active);
    }
}
