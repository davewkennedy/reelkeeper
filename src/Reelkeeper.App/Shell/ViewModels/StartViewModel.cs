using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>Shown when no catalog is open (CAT-F-001): create one, open one, or pick a recent one.</summary>
public sealed partial class StartViewModel : ObservableObject
{
    private readonly ICatalogService _catalogs;
    private readonly IDialogService _dialogs;

    public StartViewModel(ICatalogService catalogs, IDialogService dialogs)
    {
        _catalogs = catalogs; _dialogs = dialogs;
        foreach (var c in catalogs.Recent) Recent.Add(c);
    }

    public ObservableCollection<string> Recent { get; } = new();
    [ObservableProperty] private string _newName = "My videos";
    [ObservableProperty] private string _newFolder = "";
    [ObservableProperty] private string _error = "";
    public bool HasRecent => Recent.Count > 0;

    [RelayCommand]
    private async Task BrowseFolder()
    {
        var f = await _dialogs.PickFolderAsync("Where should the catalog live?");
        if (f != null) NewFolder = f;
    }

    [RelayCommand]
    private async Task Create()
    {
        Error = "";
        if (string.IsNullOrWhiteSpace(NewName)) { Error = "Give the catalog a name."; return; }
        if (string.IsNullOrWhiteSpace(NewFolder)) { Error = "Choose a folder for the catalog."; return; }
        string? warning;
        try { warning = _catalogs.Create(Path.Combine(NewFolder, NewName.Trim())); }
        catch (Exception ex) { Error = ex.Message; return; }   // e.g. a network share is refused (NF-N-008)
        // A catalog in OneDrive, Dropbox, Google Drive or iCloud is allowed but risky: say so (SDD 4.13).
        if (warning != null) await _dialogs.ShowAsync(new WarningViewModel("This folder is synced", warning), "Heads up");
    }

    [RelayCommand]
    private async Task OpenFile()
    {
        Error = "";
        var path = await _dialogs.PickCatalogFileAsync();
        if (path is null) return;
        try { _catalogs.Open(path); } catch (Exception ex) { Error = ex.Message; }
    }

    [RelayCommand]
    private void OpenRecent(string path)
    {
        Error = "";
        try { _catalogs.Open(path); } catch (Exception ex) { Error = ex.Message; }
    }
}
