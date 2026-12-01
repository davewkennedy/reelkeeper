// The filmstrip (BRW-F-004, SDD 4.12): the grid's current view (scope +
// filters + sort, moments included) along the bottom in Viewer mode. It
// shows a window of the view around the active item (the view may hold
// 20,000 items), loads thumbnails lazily from the shell's cache, and opens
// the clicked item in the viewer. Owner: John Redcorn.
using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Model;

namespace Reelkeeper.App.Viewer.ViewModels;

public sealed partial class FilmstripItem : ObservableObject
{
    public FilmstripItem(int index, ItemSummary s) { Index = index; Summary = s; }
    public int Index { get; }
    public ItemSummary Summary { get; }
    public string Caption => Summary.Title ?? Summary.FileName;
    public string DurationText => TimeFormat.Short(Summary.Duration);
    public bool IsMoment => Summary.Kind == ItemKind.Moment;
    public string AccessibleName => $"{(IsMoment ? "Moment" : "Clip")} {Caption}, {DurationText}";
    [ObservableProperty] Bitmap? _thumbnail;
    [ObservableProperty] bool _isActive;
}

public sealed partial class FilmstripViewModel : ObservableObject
{
    /// <summary>Items each side of the active one that are shown.</summary>
    public const int HalfWindow = 30;

    readonly IBrowseContext _browse;
    readonly ICenterModeService? _center;
    readonly Func<ClipId, Task<Bitmap?>>? _thumbnail;
    IItemView? _view;
    int _centerIndex = -1;
    int _rebuilds;

    public FilmstripViewModel(IBrowseContext browse, ICenterModeService? center = null, ThumbnailCache? thumbnails = null)
        : this(browse, center, thumbnails is null ? null : id => thumbnails.GetThumbnailAsync(id)) { }

    public FilmstripViewModel(IBrowseContext browse, ICenterModeService? center, Func<ClipId, Task<Bitmap?>>? thumbnail)
    {
        _browse = browse;
        _center = center;
        _thumbnail = thumbnail;
        _browse.Changed += (_, _) => Post(() => _ = Rebuild());
        Attach();
        _ = Rebuild();
    }

    public Action<Action> Post { get; set; } = a => a();
    public ObservableCollection<FilmstripItem> Items { get; } = [];
    [ObservableProperty] string _positionText = "";
    [ObservableProperty] FilmstripItem? _active;

    void Attach()
    {
        if (ReferenceEquals(_view, _browse.Items)) return;
        if (_view is not null) { _view.Reset -= OnViewReset; _view.Loaded -= OnViewLoaded; }
        _view = _browse.Items;
        _view.Reset += OnViewReset;
        _view.Loaded += OnViewLoaded;
    }

    void OnViewReset(object? s, EventArgs e) => Post(() => { _centerIndex = -1; _ = Rebuild(); });
    void OnViewLoaded(object? s, EventArgs e) => Post(() => { if (Items.Count == 0 || _centerIndex < 0) _ = Rebuild(); });

    /// <summary>Re-centres the window on the active item and reloads what's visible.</summary>
    public async Task Rebuild()
    {
        Attach();
        var view = _view!;
        int stamp = ++_rebuilds;
        int count = view.Count;
        var active = _browse.Active;
        int idx = active is { } a ? view.IndexOf(a) : -1;
        if (idx >= 0) _centerIndex = idx;
        else if (_centerIndex >= count) _centerIndex = -1;
        int c = Math.Max(0, _centerIndex);

        // Keep the window when the active item is still well inside it (no jumping while stepping).
        bool inside = Items.Count > 0 && idx >= 0 && idx >= Items[0].Index + 5 && idx <= Items[^1].Index - 5 && count > 0;
        if (!inside)
        {
            int from = Math.Max(0, c - HalfWindow), to = Math.Min(count - 1, c + HalfWindow);
            var list = new List<FilmstripItem>();
            for (int i = from; i <= to; i++)
            {
                var s = view.TryGet(i) ?? await view.GetAsync(i);
                if (stamp != _rebuilds) return;          // a newer rebuild started
                if (s is not null) list.Add(new FilmstripItem(i, s));
            }
            Items.Clear();
            foreach (var it in list) Items.Add(it);
            _ = LoadThumbnails(stamp);
        }
        Active = null;
        foreach (var it in Items)
        {
            it.IsActive = active is { } act && it.Summary.Id == act;
            if (it.IsActive) Active = it;
        }
        PositionText = count == 0 ? "" : idx >= 0 ? $"{idx + 1} of {count}" : $"{count} items";
    }

    async Task LoadThumbnails(int stamp)
    {
        if (_thumbnail is null) return;
        foreach (var it in Items.ToList())
        {
            if (stamp != _rebuilds) return;
            try { it.Thumbnail = await _thumbnail(it.Summary.ClipId); }
            catch (Exception) { /* previews are disposable; a missing one shows the placeholder */ }
        }
    }

    /// <summary>Opens the item in the viewer (a moment from its start).</summary>
    [RelayCommand]
    public void Open(FilmstripItem? item)
    {
        if (item is null) return;
        var s = item.Summary;
        if (_center is not null) _center.OpenViewer(s.Id, s.Kind == ItemKind.Moment ? s.Start : null);
        else _browse.SetActive(s.Id);
    }

    /// <summary>Left/Right while the filmstrip has focus (SDD 4.12): the previous/next item of the view.</summary>
    public async Task Move(int delta)
    {
        if (_view is null || _view.Count == 0) return;
        int idx = (Active?.Index ?? _centerIndex) + delta;
        if (idx < 0 || idx >= _view.Count) return;
        var s = _view.TryGet(idx) ?? await _view.GetAsync(idx);
        if (s is not null) Open(new FilmstripItem(idx, s));
    }
}
