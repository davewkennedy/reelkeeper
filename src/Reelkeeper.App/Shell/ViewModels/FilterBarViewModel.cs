using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>The filter bar (FIND-F-001/002): text, rating, flags, labels, dates, camera, trip. Edits BrowseState; shows the count.</summary>
public sealed partial class FilterBarViewModel : ObservableObject
{
    private readonly BrowseState _state;
    private readonly Func<ITripService> _tripFactory;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _syncing;

    private readonly ICatalogEvents _events;

    public FilterBarViewModel(BrowseState state, Func<ITripService> trips, ICatalogEvents events, GridViewModel grid)
    {
        _state = state; _tripFactory = trips; _events = events; Grid = grid;
        _debounce.Tick += (_, _) => { _debounce.Stop(); Apply(); };
        _state.Changed += (_, _) => SyncFromState();
        Trips = BuildTrips();
        _selectedTrip = Trips[0];
        _events.Changed += c => { if (c.What.HasFlag(ChangeKind.Trips) || c.What.HasFlag(ChangeKind.Catalog)) Avalonia.Threading.Dispatcher.UIThread.Post(() => { Trips = BuildTrips(); OnPropertyChanged(nameof(Trips)); SyncFromState(); }); };
    }

    public GridViewModel Grid { get; }
    public IReadOnlyList<TripChoice> Trips { get; private set; }

    private List<TripChoice> BuildTrips()
    {
        try { return BuildTripsCore(); } catch (InvalidOperationException) { return new List<TripChoice> { TripChoice.Any }; }   // no catalog open
    }

    private List<TripChoice> BuildTripsCore() =>
        new List<TripChoice> { TripChoice.Any }.Concat(_tripFactory().List().Where(t => t.Status != TripStatus.Dismissed).Select(t => new TripChoice(t.Id, t.Name))).ToList();

    [ObservableProperty] private string _text = "";
    [ObservableProperty] private int _minRating;
    [ObservableProperty] private bool _pick;
    [ObservableProperty] private bool _reject;
    [ObservableProperty] private bool _unflagged;
    [ObservableProperty] private bool _red;
    [ObservableProperty] private bool _yellow;
    [ObservableProperty] private bool _green;
    [ObservableProperty] private bool _blue;
    [ObservableProperty] private bool _purple;
    [ObservableProperty] private string _camera = "";
    [ObservableProperty] private DateTimeOffset? _from;
    [ObservableProperty] private DateTimeOffset? _to;
    [ObservableProperty] private TripChoice _selectedTrip;
    [ObservableProperty] private bool _showMore;

    public bool HasFilters => _state.HasFilters;
    public string CountText => HasFilters ? $"{Grid.Total:N0} match" : $"{Grid.Total:N0} items";

    /// <summary>Focus the search box (Ctrl+F); set by the view.</summary>
    public Action? FocusSearch { get; set; }

    partial void OnTextChanged(string value) { if (!_syncing) { _debounce.Stop(); _debounce.Start(); } }
    partial void OnCameraChanged(string value) { if (!_syncing) { _debounce.Stop(); _debounce.Start(); } }
    partial void OnMinRatingChanged(int value) { if (!_syncing) Apply(); }
    partial void OnPickChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnRejectChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnUnflaggedChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnRedChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnYellowChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnGreenChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnBlueChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnPurpleChanged(bool value) { if (!_syncing) Apply(); }
    partial void OnFromChanged(DateTimeOffset? value) { if (!_syncing) Apply(); }
    partial void OnToChanged(DateTimeOffset? value) { if (!_syncing) Apply(); }
    partial void OnSelectedTripChanged(TripChoice value) { if (!_syncing) Apply(); }

    private void Apply()
    {
        var flags = new HashSet<Flag>();
        if (Pick) flags.Add(Flag.Pick);
        if (Reject) flags.Add(Flag.Reject);
        if (Unflagged) flags.Add(Flag.None);
        var labels = new HashSet<ColorLabel>();
        if (Red) labels.Add(ColorLabel.Red); if (Yellow) labels.Add(ColorLabel.Yellow); if (Green) labels.Add(ColorLabel.Green);
        if (Blue) labels.Add(ColorLabel.Blue); if (Purple) labels.Add(ColorLabel.Purple);
        _state.UpdateFilter(f => f with
        {
            Text = string.IsNullOrWhiteSpace(Text) ? null : Text.Trim(), MinRating = MinRating > 0 ? MinRating : null, Flags = flags.Count > 0 ? flags : null, Labels = labels.Count > 0 ? labels : null,
            Camera = string.IsNullOrWhiteSpace(Camera) ? null : Camera.Trim(),
            From = From is { } a ? DateOnly.FromDateTime(a.DateTime) : null, To = To is { } b ? DateOnly.FromDateTime(b.DateTime) : null,
            Trip = SelectedTrip.Id,
        });
        OnPropertyChanged(nameof(HasFilters));
    }

    /// <summary>The state changed from elsewhere (the left panel, the timeline): show it in the controls.</summary>
    private void SyncFromState()
    {
        _syncing = true;
        try
        {
            var f = _state.Filter;
            Text = f.Text ?? ""; MinRating = f.MinRating ?? 0; Camera = f.Camera ?? "";
            Pick = f.Flags?.Contains(Flag.Pick) == true; Reject = f.Flags?.Contains(Flag.Reject) == true; Unflagged = f.Flags?.Contains(Flag.None) == true;
            Red = f.Labels?.Contains(ColorLabel.Red) == true; Yellow = f.Labels?.Contains(ColorLabel.Yellow) == true; Green = f.Labels?.Contains(ColorLabel.Green) == true;
            Blue = f.Labels?.Contains(ColorLabel.Blue) == true; Purple = f.Labels?.Contains(ColorLabel.Purple) == true;
            From = f.From is { } a ? new DateTimeOffset(a.ToDateTime(TimeOnly.MinValue)) : null; To = f.To is { } b ? new DateTimeOffset(b.ToDateTime(TimeOnly.MinValue)) : null;
            SelectedTrip = Trips.FirstOrDefault(t => t.Id == f.Trip) ?? Trips[0];
        }
        finally { _syncing = false; }
        OnPropertyChanged(nameof(HasFilters));
        OnPropertyChanged(nameof(CountText));
    }

    public void RefreshCount() => OnPropertyChanged(nameof(CountText));

    [RelayCommand] private void Clear() => _state.ClearFilters();
    [RelayCommand] private void SetRating(string stars) { MinRating = MinRating == int.Parse(stars) ? 0 : int.Parse(stars); }
    [RelayCommand] private void ToggleMore() => ShowMore = !ShowMore;
}

public sealed record TripChoice(TripId? Id, string Name)
{
    public static TripChoice Any { get; } = new(null, "Any trip");
    public override string ToString() => Name;
}
