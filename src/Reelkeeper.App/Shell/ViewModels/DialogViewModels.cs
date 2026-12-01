using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>Time shift (META-F-005): move the capture time of the selected clips by +/- days, hours, minutes, seconds.</summary>
public sealed partial class ShiftTimeViewModel : ObservableObject
{
    public ShiftTimeViewModel(int clipCount) { ClipCount = clipCount; }
    public int ClipCount { get; }
    public Action? Close { get; set; }
    /// <summary>Set when the user pressed Apply.</summary>
    public TimeSpan? Result { get; private set; }

    [ObservableProperty] private bool _later = true;
    [ObservableProperty] private decimal? _days = 0;
    [ObservableProperty] private decimal? _hours = 0;
    [ObservableProperty] private decimal? _minutes = 0;
    [ObservableProperty] private decimal? _seconds = 0;

    public TimeSpan Delta
    {
        get
        {
            var t = TimeSpan.FromDays((double)(Days ?? 0)) + TimeSpan.FromHours((double)(Hours ?? 0))
                  + TimeSpan.FromMinutes((double)(Minutes ?? 0)) + TimeSpan.FromSeconds((double)(Seconds ?? 0));
            return Later ? t : -t;
        }
    }

    public string Summary => Delta == TimeSpan.Zero ? "No change" :
        $"{ClipCount:N0} clip{(ClipCount == 1 ? "" : "s")} will be moved {(Later ? "later" : "earlier")} by {FormatSpan(Delta.Duration())}.";

    private static string FormatSpan(TimeSpan t)
    {
        var parts = new List<string>();
        if (t.Days > 0) parts.Add($"{t.Days} d");
        if (t.Hours > 0) parts.Add($"{t.Hours} h");
        if (t.Minutes > 0) parts.Add($"{t.Minutes} min");
        if (t.Seconds > 0) parts.Add($"{t.Seconds} s");
        return string.Join(" ", parts);
    }

    partial void OnLaterChanged(bool value) => OnPropertyChanged(nameof(Summary));
    partial void OnDaysChanged(decimal? value) => OnPropertyChanged(nameof(Summary));
    partial void OnHoursChanged(decimal? value) => OnPropertyChanged(nameof(Summary));
    partial void OnMinutesChanged(decimal? value) => OnPropertyChanged(nameof(Summary));
    partial void OnSecondsChanged(decimal? value) => OnPropertyChanged(nameof(Summary));

    [RelayCommand] private void Apply() { if (Delta != TimeSpan.Zero) Result = Delta; Close?.Invoke(); }
    [RelayCommand] private void Cancel() => Close?.Invoke();
}

/// <summary>The About box: the product line and the third-party notices file shipped next to the app.</summary>
public sealed class AboutViewModel : ObservableObject
{
    public AboutViewModel()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "NOTICES.txt");
        Notices = File.Exists(path) ? File.ReadAllText(path) : "NOTICES.txt was not found next to the application.";
        Version = typeof(AboutViewModel).Assembly.GetName().Version?.ToString(3) ?? "";
    }
    public string Version { get; }
    public string Notices { get; }
    public Action? Close { get; set; }
    public void CloseDialog() => Close?.Invoke();
}

/// <summary>A warning the user must read before going on (a synced catalog folder, SDD 4.13): a heading, the reason, one button.</summary>
public sealed class WarningViewModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public WarningViewModel(string heading, string message, string buttonText = "I understand") { Heading = heading; Message = message; ButtonText = buttonText; }
    public string Heading { get; }
    public string Message { get; }
    public string ButtonText { get; }
    public Action? Close { get; set; }
    public void Dismiss() => Close?.Invoke();
}
