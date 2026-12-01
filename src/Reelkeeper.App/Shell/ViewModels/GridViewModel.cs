using Avalonia.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

public sealed record SortChoice(SortField Field, string Name);

/// <summary>The grid (BRW-F-001, 002, 006, 007): the current view as virtualized tiles, selection, sorting, keyboard navigation.</summary>
public sealed partial class GridViewModel : ObservableObject
{
    private readonly BrowseState _state;
    private readonly BrowseContext _ctx;
    private readonly ISearchService _search;
    private readonly ICenterModeService _center;
    private readonly ICatalogEvents _events;
    private int _anchor = -1;
    private readonly HashSet<ItemId> _selected = new();

    public PagedItems Items { get; }
    public GridRows Rows { get; }
    public ThumbnailCache Thumbnails { get; }
    public IReadOnlyList<SortChoice> SortChoices { get; } = new SortChoice[]
    {
        new(SortField.CapturedAt, "Capture date"), new(SortField.ImportedAt, "Import date"), new(SortField.Name, "Name"),
        new(SortField.Duration, "Duration"), new(SortField.Rating, "Rating"),
    };

    [ObservableProperty] private SortChoice _sortChoice;
    [ObservableProperty] private bool _sortDescending;
    [ObservableProperty] private double _tileSize = 220;
    [ObservableProperty] private int _columns = 4;
    [ObservableProperty] private int _total;
    [ObservableProperty] private bool _loading;
    public int SelectedCount => _selected.Count;

    /// <summary>Asks the view to scroll an index into view (set by GridView).</summary>
    public Action<int>? ScrollToIndex { get; set; }

    public GridViewModel(BrowseState state, BrowseContext ctx, ISearchService search, ICenterModeService center, ICatalogEvents events, ThumbnailCache thumbs)
    {
        _state = state; _ctx = ctx; _search = search; _center = center; _events = events; Thumbnails = thumbs;
        _sortChoice = SortChoices[0];
        Items = new PagedItems(async (offset, count, ct) =>
        {
            var q = _state.CreateQuery(offset, count);
            try { return await Task.Run(() => _search.Query(q), ct).ConfigureAwait(false); }
            catch (InvalidOperationException) { return new QueryPage(Array.Empty<ItemSummary>(), 0); }   // no catalog open
        }, a => Dispatcher.UIThread.Post(a)) { IsSelectedCheck = id => _selected.Contains(id), IsActiveCheck = id => _ctx.Active == id };
        Rows = new GridRows(Items, this);
        Items.Reset += (_, _) => Rows.ResetRows();
        _ctx.SetItems(Items);
        thumbs.PreviewReady += (_, clip) => Dispatcher.UIThread.Post(() => { foreach (var t in Items.LoadedTiles().Where(t => t.Summary!.ClipId == clip)) { t.Thumbnail = null; _ = EnsureThumbnailAsync(t); } });
        _state.Changed += (_, _) => { _selected.Clear(); _anchor = -1; _ = ReloadAsync(); SyncContext(); };
        _events.Changed += c => Dispatcher.UIThread.Post(() => { if (c.What.HasFlag(ChangeKind.Items) || c.What.HasFlag(ChangeKind.Clips) || c.What.HasFlag(ChangeKind.Moments)) _ = ReloadAsync(); });
        WeakReferenceMessenger.Default.Register<ItemsChanged>(this, (_, _) => Dispatcher.UIThread.Post(() => _ = ReloadAsync()));
        WeakReferenceMessenger.Default.Register<ActiveItemChanged>(this, (_, m) => Dispatcher.UIThread.Post(() => RefreshTileStates(m.Active)));
    }

    partial void OnColumnsChanged(int value) => Rows.Columns = value;
    partial void OnSortChoiceChanged(SortChoice value) => _state.SetSort(value.Field, SortDescending);
    partial void OnSortDescendingChanged(bool value) => _state.SetSort(SortChoice.Field, value);

    public async Task ReloadAsync()
    {
        Loading = true;
        await Items.ReloadAsync();
        Total = Items.Count;
        Loading = false;
        OnPropertyChanged(nameof(SelectedCount));
    }

    // ----- selection -----
    public void Click(ItemTileViewModel tile, KeyModifiers mods)
    {
        if (tile.Summary is null) return;
        var id = tile.Summary.Id;
        if (mods.HasFlag(KeyModifiers.Shift) && _anchor >= 0) _ = SelectRangeAsync(_anchor, tile.Index);
        else if (mods.HasFlag(KeyModifiers.Control))
        {
            if (!_selected.Remove(id)) _selected.Add(id);
            _anchor = tile.Index; Commit(id);
        }
        else { _selected.Clear(); _selected.Add(id); _anchor = tile.Index; Commit(id); }
    }

    public async Task SelectRangeAsync(int from, int to)
    {
        var lo = Math.Min(from, to); var hi = Math.Max(from, to);
        _selected.Clear();
        for (var i = lo; i <= hi; i++) { var s = await Items.GetAsync(i); if (s != null) _selected.Add(s.Id); }
        Commit(Items.TryGet(to)?.Id);
    }

    public async Task SelectAllAsync()
    {
        _selected.Clear();
        for (var i = 0; i < Items.Count; i += PagedItems.PageSize)
        {
            var s = await Items.GetAsync(i);
            for (var j = i; j < Math.Min(Items.Count, i + PagedItems.PageSize); j++) if (Items.TryGet(j) is { } it) _selected.Add(it.Id);
        }
        Commit(_ctx.Active);
    }

    public void ClearSelection() { _selected.Clear(); _anchor = -1; Commit(null); }

    private void Commit(ItemId? active)
    {
        foreach (var t in Items.LoadedTiles()) { t.IsSelected = _selected.Contains(t.Summary!.Id); t.IsActive = active == t.Summary.Id; }
        _ctx.SetSelection(_selected.ToList(), active);
        OnPropertyChanged(nameof(SelectedCount));
    }

    private void RefreshTileStates(ItemId? active)
    {
        foreach (var t in Items.LoadedTiles()) t.IsActive = active == t.Summary!.Id;
        // The viewer may have made an item active that the grid doesn't have selected: reflect it.
        if (active is { } a && !_selected.Contains(a)) { _selected.Clear(); _selected.Add(a); foreach (var t in Items.LoadedTiles()) t.IsSelected = t.Summary!.Id == a; OnPropertyChanged(nameof(SelectedCount)); }
    }

    private void SyncContext() { OnPropertyChanged(nameof(SelectedCount)); _ctx.SetSelection(Array.Empty<ItemId>(), null); }

    // ----- keyboard navigation -----
    public void Move(int delta, bool extend)
    {
        if (Items.Count == 0) return;
        var cur = _ctx.Active is { } a ? Items.IndexOf(a) : -1;
        var next = Math.Clamp(cur < 0 ? 0 : cur + delta, 0, Items.Count - 1);
        if (extend && _anchor >= 0) _ = SelectRangeAsync(_anchor, next);
        else
        {
            var s = Items.TryGet(next);
            if (s is null) { _ = MoveWhenLoaded(next); return; }
            _selected.Clear(); _selected.Add(s.Id); _anchor = next; Commit(s.Id);
        }
        ScrollToIndex?.Invoke(next);
    }

    private async Task MoveWhenLoaded(int index)
    {
        var s = await Items.GetAsync(index);
        if (s is null) return;
        _selected.Clear(); _selected.Add(s.Id); _anchor = index; Commit(s.Id);
        ScrollToIndex?.Invoke(index);
    }

    public void OpenViewerOn(ItemTileViewModel tile)
    {
        if (tile.Summary is not { } s) return;
        _center.OpenViewer(s.Id, s.Kind == ItemKind.Moment ? s.Start : null);
    }

    public void OpenActive()
    {
        if (_ctx.Active is not { } a) return;
        var i = Items.IndexOf(a);
        if (i >= 0 && Items.TryGet(i) is { } s) _center.OpenViewer(s.Id, s.Kind == ItemKind.Moment ? s.Start : null);
        else _center.OpenViewer(a);
    }

    /// <summary>Preload thumbnails for a tile as it comes into view (called by the tile control).</summary>
    public async Task EnsureThumbnailAsync(ItemTileViewModel tile)
    {
        if (tile.Summary is not { } s || tile.Thumbnail != null) return;
        var cached = Thumbnails.TryGetThumbnail(s.ClipId);
        if (cached != null) { tile.Thumbnail = cached; return; }
        var bmp = await Thumbnails.GetThumbnailAsync(s.ClipId);
        if (bmp != null) Dispatcher.UIThread.Post(() => tile.Thumbnail = bmp);
    }
}
