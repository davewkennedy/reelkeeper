using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>One group of files with a problem: Offline per drive, Missing per folder, Changed together (SDD 4.13).</summary>
public sealed class FileGroup
{
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Sample { get; init; } = "";
    public int Count { get; init; }
    public string CountText => $"{Count:N0} file{(Count == 1 ? "" : "s")}";
    public ClipStatus Status { get; init; }
    /// <summary>Only Missing groups can be pointed at a new folder.</summary>
    public bool CanLocate => Status == ClipStatus.Missing && !string.IsNullOrEmpty(OldFolder);
    public string OldFolder { get; init; } = "";
}

/// <summary>"Check files": which clips can't be reached, grouped so the fix is one step (CAT-F-006, CAT-F-008).</summary>
public sealed partial class FilesCheckViewModel : ObservableObject
{
    private readonly IClipService _clips;
    private readonly ISearchService _search;
    private readonly IDialogService _dialogs;

    public FilesCheckViewModel(IClipService clips, ISearchService search, IDialogService dialogs)
    { _clips = clips; _search = search; _dialogs = dialogs; }

    public ObservableCollection<FileGroup> Groups { get; } = new();
    public Action? Close { get; set; }

    [ObservableProperty] private bool _working = true;
    [ObservableProperty] private string _summary = "Checking your files...";
    [ObservableProperty] private string _note = "";
    public bool HasGroups => Groups.Count > 0;

    /// <summary>Runs the check and builds the groups (background work; call from the UI thread).</summary>
    public async Task LoadAsync()
    {
        Working = true; Groups.Clear(); Note = "";
        try
        {
            var report = await _clips.CheckFilesAsync(CancellationToken.None);
            var groups = await Task.Run(BuildGroups);
            foreach (var g in groups) Groups.Add(g);
            Summary = report.Missing + report.Offline + report.Changed == 0
                ? $"All {report.Ok:N0} files are where Reelkeeper expects them."
                : $"{report.Ok:N0} fine, {report.Missing:N0} missing, {report.Offline:N0} on drives that aren't connected, {report.Changed:N0} changed.";
        }
        catch (Exception ex) { Summary = ex.Message; }
        Working = false;
        OnPropertyChanged(nameof(HasGroups));
    }

    private List<FileGroup> BuildGroups()
    {
        var filter = new ItemFilter
        {
            Statuses = new HashSet<ClipStatus> { ClipStatus.Missing, ClipStatus.Offline, ClipStatus.Changed },
            Kinds = new HashSet<ItemKind> { ItemKind.Clip },
        };
        var page = _search.Query(new ItemQuery { Filter = filter, Count = 20000 });
        var rows = new List<(ItemSummary Item, Clip? Clip)>();
        foreach (var s in page.Items) rows.Add((s, _clips.Get(s.ClipId)));

        var list = new List<FileGroup>();
        foreach (var g in rows.Where(r => r.Item.Status == ClipStatus.Offline).GroupBy(r => r.Clip?.Location.VolumeId ?? "unknown"))
            list.Add(new FileGroup
            {
                Status = ClipStatus.Offline, Count = g.Count(), Title = "Drive not connected",
                Detail = $"Volume {g.Key}. Plug the drive in or reconnect the share; nothing is lost.", Sample = Sample(g.Select(r => r.Item.FileName)),
            });
        foreach (var g in rows.Where(r => r.Item.Status == ClipStatus.Missing).GroupBy(r => r.Clip?.Folder ?? Path.GetDirectoryName(r.Item.Path) ?? ""))
            list.Add(new FileGroup
            {
                Status = ClipStatus.Missing, Count = g.Count(), Title = string.IsNullOrEmpty(g.Key) ? "Missing files" : g.Key, OldFolder = g.Key,
                Detail = "The drive is connected but these files are gone from this folder. If you moved the folder, point Reelkeeper at its new place.",
                Sample = Sample(g.Select(r => r.Item.FileName)),
            });
        var changed = rows.Where(r => r.Item.Status == ClipStatus.Changed).ToList();
        if (changed.Count > 0)
            list.Add(new FileGroup
            {
                Status = ClipStatus.Changed, Count = changed.Count, Title = "Changed since import",
                Detail = "Same place, different size or date. Your ratings and moments are kept; the clip is read again.", Sample = Sample(changed.Select(r => r.Item.FileName)),
            });
        return list;
    }

    private static string Sample(IEnumerable<string> names)
    {
        var all = names.ToList();
        return string.Join(", ", all.Take(4)) + (all.Count > 4 ? $", and {all.Count - 4:N0} more" : "");
    }

    [RelayCommand]
    private async Task Locate(FileGroup group)
    {
        var picked = await _dialogs.PickFolderAsync($"Where is \"{group.OldFolder}\" now?");
        if (picked is null) return;
        try
        {
            var n = await Task.Run(() => _clips.LocateFolder(group.OldFolder, picked));
            Note = n == 0 ? "No files were found there. Check the folder and try again." : $"Found {n:N0} file{(n == 1 ? "" : "s")} in the new place.";
            await LoadAsync();
        }
        catch (Exception ex) { Note = ex.Message; }
    }

    [RelayCommand] private Task Recheck() => LoadAsync();
    [RelayCommand] private void CloseDialog() => Close?.Invoke();
}
