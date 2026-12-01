using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.Core.Model;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>A one-line text prompt (rename a trip, name a new trip or collection).</summary>
public sealed partial class PromptViewModel : ObservableObject
{
    public PromptViewModel(string title, string label, string initial = "", string okText = "OK")
    { Title = title; Label = label; _text = initial; OkText = okText; }

    public string Title { get; }
    public string Label { get; }
    public string OkText { get; }
    public Action? Close { get; set; }
    /// <summary>Null when cancelled.</summary>
    public string? Result { get; private set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(OkCommand))] private string _text;

    private bool CanOk() => !string.IsNullOrWhiteSpace(Text);
    [RelayCommand(CanExecute = nameof(CanOk))] private void Ok() { Result = Text.Trim(); Close?.Invoke(); }
    [RelayCommand] private void Cancel() => Close?.Invoke();
}

public sealed partial class TripPick : ObservableObject
{
    public TripPick(TripSummary trip, bool isChecked) { Trip = trip; _isChecked = isChecked; }
    public TripSummary Trip { get; }
    public string Label => $"{Trip.Name}  ({Trip.StartLocal:MMM d} to {Trip.EndLocal:MMM d, yyyy}, {Trip.ClipCount:N0} clips)";
    [ObservableProperty] private bool _isChecked;
}

/// <summary>Merge trips (TRIP-F-004): tick two or more, optionally name the result.</summary>
public sealed partial class MergeTripsViewModel : ObservableObject
{
    public MergeTripsViewModel(IEnumerable<TripSummary> trips, TripId first)
    {
        foreach (var t in trips) { var p = new TripPick(t, t.Id == first); p.PropertyChanged += (_, _) => { OnPropertyChanged(nameof(CheckedCount)); MergeCommand.NotifyCanExecuteChanged(); }; Picks.Add(p); }
    }
    public ObservableCollection<TripPick> Picks { get; } = new();
    public Action? Close { get; set; }
    [ObservableProperty] private string _name = "";
    public int CheckedCount => Picks.Count(p => p.IsChecked);
    public IReadOnlyList<TripId>? Result { get; private set; }
    public string? ResultName => string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();

    private bool CanMerge() => CheckedCount >= 2;
    [RelayCommand(CanExecute = nameof(CanMerge))] private void Merge() { Result = Picks.Where(p => p.IsChecked).Select(p => p.Trip.Id).ToList(); Close?.Invoke(); }
    [RelayCommand] private void Cancel() => Close?.Invoke();
}

/// <summary>Split a trip (TRIP-F-004): clips captured at or after the chosen local time move to a new trip.</summary>
public sealed partial class SplitTripViewModel : ObservableObject
{
    public SplitTripViewModel(TripSummary trip)
    {
        Trip = trip;
        var mid = trip.StartLocal + (trip.EndLocal - trip.StartLocal) / 2;
        _date = new DateTimeOffset(mid.Date); _time = mid.TimeOfDay;
    }
    public TripSummary Trip { get; }
    public string Heading => $"Split \"{Trip.Name}\"";
    public string Range => $"{Trip.StartLocal:MMM d, yyyy h:mm tt} to {Trip.EndLocal:MMM d, yyyy h:mm tt}";
    public Action? Close { get; set; }
    [ObservableProperty] private DateTimeOffset? _date;
    [ObservableProperty] private TimeSpan? _time;
    public DateTime? Result { get; private set; }

    [RelayCommand] private void Split() { if (Date is { } d) Result = d.Date + (Time ?? TimeSpan.Zero); Close?.Invoke(); }
    [RelayCommand] private void Cancel() => Close?.Invoke();
}
