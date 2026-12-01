// The library timeline (DATE-F-002, SDD 4.12): per-day counts across the
// catalog, so clusters of activity (trips, holidays) stand out. Clicking a
// day (Shift+click for a range) filters the grid through the shell's
// BrowseState and returns to the grid. Owner: John Redcorn.
using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Viewer.ViewModels;

/// <summary>One bar: a day, a week or a month, depending on the zoom.</summary>
public sealed record TimelineBucket(DateOnly From, DateOnly To, int Count, string Label);

public enum TimelineZoom { Day, Week, Month }

public sealed partial class DateTimelineViewModel : ObservableObject
{
    readonly INavigationService _nav;
    readonly BrowseState? _state;
    readonly ICenterModeService? _center;
    IReadOnlyList<DayCount> _days = [];
    TimelineBucket? _anchor;

    public DateTimelineViewModel(INavigationService nav, BrowseState? state = null, ICenterModeService? center = null,
                                 ICatalogEvents? events = null)
    {
        _nav = nav;
        _state = state;
        _center = center;
        if (events is not null) events.Changed += _ => Post(Refresh);
        Refresh();
    }

    public Action<Action> Post { get; set; } = a => a();
    public ObservableCollection<TimelineBucket> Buckets { get; } = [];
    [ObservableProperty] TimelineZoom _zoom = TimelineZoom.Week;
    [ObservableProperty] int _maxCount;
    [ObservableProperty] int _total;
    [ObservableProperty] string _summary = "";
    [ObservableProperty] TimelineBucket? _hovered;
    [ObservableProperty] DateOnly? _selectedFrom;
    [ObservableProperty] DateOnly? _selectedTo;

    public string HoverText => Hovered is { } b ? $"{b.Label}: {b.Count} item{(b.Count == 1 ? "" : "s")}" : "Click a bar to show those days in the grid; Shift+click picks a range.";
    partial void OnHoveredChanged(TimelineBucket? value) => OnPropertyChanged(nameof(HoverText));
    partial void OnZoomChanged(TimelineZoom value) => Rebuild();

    [RelayCommand]
    public void Refresh()
    {
        try { _days = _nav.Timeline(); } catch (InvalidOperationException) { _days = []; }
        Rebuild();
    }

    [RelayCommand] public void ZoomDays() => Zoom = TimelineZoom.Day;
    [RelayCommand] public void ZoomWeeks() => Zoom = TimelineZoom.Week;
    [RelayCommand] public void ZoomMonths() => Zoom = TimelineZoom.Month;

    /// <summary>Groups the day counts into buckets with empty buckets filled in, so gaps show as gaps.</summary>
    public static IReadOnlyList<TimelineBucket> Group(IReadOnlyList<DayCount> days, TimelineZoom zoom)
    {
        var withItems = days.Where(d => d.Count > 0).OrderBy(d => d.Day).ToList();
        if (withItems.Count == 0) return [];
        DateOnly Start(DateOnly d) => zoom switch
        {
            TimelineZoom.Day => d,
            TimelineZoom.Week => d.AddDays(-(((int)d.DayOfWeek + 6) % 7)),   // Monday
            _ => new DateOnly(d.Year, d.Month, 1),
        };
        DateOnly Next(DateOnly s) => zoom switch { TimelineZoom.Day => s.AddDays(1), TimelineZoom.Week => s.AddDays(7), _ => s.AddMonths(1) };
        var counts = withItems.GroupBy(d => Start(d.Day)).ToDictionary(g => g.Key, g => g.Sum(d => d.Count));
        var result = new List<TimelineBucket>();
        var culture = CultureInfo.CurrentCulture;
        for (var s = Start(withItems[0].Day); s <= withItems[^1].Day; s = Next(s))
        {
            var to = Next(s).AddDays(-1);
            var label = zoom switch
            {
                TimelineZoom.Day => s.ToString("ddd d MMM yyyy", culture),
                TimelineZoom.Week => $"Week of {s.ToString("d MMM yyyy", culture)}",
                _ => s.ToString("MMMM yyyy", culture),
            };
            result.Add(new TimelineBucket(s, to, counts.GetValueOrDefault(s), label));
        }
        return result;
    }

    void Rebuild()
    {
        Buckets.Clear();
        var list = Group(_days, Zoom);
        for (int i = 0; i < list.Count; i++)
        {
            Buckets.Add(list[i]);
        }
        MaxCount = list.Count == 0 ? 0 : list.Max(b => b.Count);
        Total = _days.Sum(d => d.Count);
        Summary = list.Count == 0 ? "No dated clips yet." :
            $"{Total} items, {list[0].From.ToString("MMM yyyy", CultureInfo.CurrentCulture)} – {list[^1].To.ToString("MMM yyyy", CultureInfo.CurrentCulture)}";
    }

    /// <summary>A click on a bar: show those days in the grid (Shift: extend from the last click).</summary>
    public void Choose(TimelineBucket b, bool extend)
    {
        if (b.Count == 0 && !extend) return;
        DateOnly from = b.From, to = b.To;
        if (extend && _anchor is { } a)
        {
            from = a.From < b.From ? a.From : b.From;
            to = a.To > b.To ? a.To : b.To;
        }
        else _anchor = b;
        SelectedFrom = from;
        SelectedTo = to;
        _state?.SetDateRange(from, to);
        _center?.ShowGrid();
    }

    [RelayCommand]
    public void ClearDates()
    {
        SelectedFrom = SelectedTo = null;
        _anchor = null;
        _state?.SetDateRange(null, null);
    }
}
