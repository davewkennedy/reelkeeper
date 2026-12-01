using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

public enum ImportPhase { Choose, Running, Done }

/// <summary>The import dialog (CAT-F-002, 005, 007): pick a folder, watch progress, cancel, read the report.</summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly IImportService _import;
    private readonly IDialogService _dialogs;
    private CancellationTokenSource? _cts;
    private readonly Func<ClipId, ClipStatus?>? _statusOf;
    private List<RelinkOffer> _pending = new();

    public ImportViewModel(IImportService import, IDialogService dialogs, string? startFolder = null, Func<ClipId, ClipStatus?>? statusOf = null)
    {
        _import = import; _dialogs = dialogs; _statusOf = statusOf; _folder = startFolder ?? "";
    }

    public ObservableCollection<string> Errors { get; } = new();
    /// <summary>Closes the dialog window (set by the host).</summary>
    public Action? Close { get; set; }

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand))] private string _folder;
    [ObservableProperty] private ImportPhase _phase = ImportPhase.Choose;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _indeterminate = true;
    [ObservableProperty] private string _currentFile = "";
    [ObservableProperty] private int _added;
    [ObservableProperty] private int _skipped;
    [ObservableProperty] private int _errorCount;
    [ObservableProperty] private string _summary = "";

    public bool IsChoose => Phase == ImportPhase.Choose;
    public bool IsRunning => Phase == ImportPhase.Running;
    public bool IsDone => Phase == ImportPhase.Done;
    public bool HasErrors => Errors.Count > 0;
    partial void OnPhaseChanged(ImportPhase value) { OnPropertyChanged(nameof(IsChoose)); OnPropertyChanged(nameof(IsRunning)); OnPropertyChanged(nameof(IsDone)); }

    [RelayCommand]
    private async Task Browse()
    {
        var f = await _dialogs.PickFolderAsync("Choose a folder of video to import");
        if (f != null) Folder = f;
    }

    private bool CanStart() => Phase == ImportPhase.Choose && !string.IsNullOrWhiteSpace(Folder) && Directory.Exists(Folder);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        _cts = new CancellationTokenSource();
        Phase = ImportPhase.Running; Indeterminate = true; Added = Skipped = ErrorCount = 0; Errors.Clear();
        var progress = new Progress<ImportProgress>(p =>
        {
            Added = p.Added; Skipped = p.Skipped; ErrorCount = p.Errors; CurrentFile = p.Current ?? "";
            if (p.FilesTotal is > 0 and var total) { Indeterminate = false; ProgressValue = 100.0 * p.FilesSeen / total; }
        });
        ImportReport report;
        try { report = await _import.ImportAsync(Folder, ImportOptions.Default, progress, _cts.Token); }
        catch (OperationCanceledException) { report = new ImportReport { Folder = Folder, Added = Added, Cancelled = true }; }
        catch (Exception ex) { report = new ImportReport { Folder = Folder, Added = Added, Errors = new[] { new ImportError(Folder, ex.Message) } }; }
        Added = report.Added; Skipped = report.Unchanged; ErrorCount = report.Errors.Count;
        foreach (var e in report.Errors) Errors.Add($"{Path.GetFileName(e.Path)}: {e.Reason}");
        OnPropertyChanged(nameof(HasErrors));
        Summary = report.Cancelled ? $"Cancelled. {report.Added:N0} added before you stopped; nothing was lost."
            : $"Done. {report.Added:N0} added, {(report.Updated > 0 ? $"{report.Updated:N0} updated, " : "")}{(report.Relinks.Count > 0 ? $"{report.Relinks.Count:N0} moved files relinked, " : "")}{report.Unchanged:N0} already in the catalog, {report.Errors.Count:N0} could not be read.";
        // Offers not applied (a clip on a drive that isn't connected is only offered; the default is no, SDD 4.13).
        _pending = report.Relinks.Where(o => _statusOf?.Invoke(o.Clip) is ClipStatus.Missing or ClipStatus.Offline).ToList();
        RelinkText = _pending.Count == 0 ? "" : $"{_pending.Count:N0} file{(_pending.Count == 1 ? "" : "s")} here look like clips whose drive or folder isn't available. Link them to these new copies?";
        OnPropertyChanged(nameof(HasPending));
        Phase = ImportPhase.Done;
    }

    [ObservableProperty] private string _relinkText = "";
    public bool HasPending => _pending.Count > 0;

    [RelayCommand]
    private async Task ApplyRelinks()
    {
        var offers = _pending.ToList();
        var n = await Task.Run(() => _import.ApplyRelinks(offers));
        _pending = new(); RelinkText = ""; OnPropertyChanged(nameof(HasPending));
        Summary += $" {n:N0} linked to the new copies.";
    }

    [RelayCommand]
    private void KeepSeparate() { _pending = new(); RelinkText = ""; OnPropertyChanged(nameof(HasPending)); }

    [RelayCommand]
    private void CancelRunning() { _cts?.Cancel(); }

    [RelayCommand]
    private void CloseDialog()
    {
        if (Phase == ImportPhase.Running) { _cts?.Cancel(); return; }
        Close?.Invoke();
    }
}
