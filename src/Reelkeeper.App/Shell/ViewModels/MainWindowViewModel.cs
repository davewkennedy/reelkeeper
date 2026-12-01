using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>The main window: layout state, the slots John fills, catalog switching, and the keyboard actions (ORG-F-006).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly ICatalogService _catalogs;
    private readonly ICenterModeService _center;
    private readonly BrowseContext _ctx;
    private readonly IOrganizeService _organize;
    private readonly IClipService _clips;
    private readonly ICollectionService _collections;
    private readonly Func<FilesCheckViewModel> _filesFactory;
    private readonly IImportService _import;
    private readonly IDialogService _dialogs;
    private readonly IEnumerable<IShellSlot> _slots;
    private readonly Func<ImportViewModel> _importFactory;
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(4) };

    public const int BatchConfirmThreshold = 100;   // SDD 4.13: a confirmation for batches over 100 items

    public MainWindowViewModel(
        ICatalogService catalogs, ICenterModeService center, BrowseContext ctx, BrowseState state, IOrganizeService organize, IClipService clips, ICollectionService collections, Func<FilesCheckViewModel> filesFactory,
        IImportService import, IDialogService dialogs, IEnumerable<IShellSlot> slots, Func<ImportViewModel> importFactory,
        LeftPanelViewModel left, GridViewModel grid, FilterBarViewModel filter, StartViewModel start)
    {
        _catalogs = catalogs; _center = center; _ctx = ctx; State = state; _organize = organize; _clips = clips; _collections = collections; _filesFactory = filesFactory; _import = import; _dialogs = dialogs;
        _slots = slots; _importFactory = importFactory;
        Left = left; Grid = grid; Filter = filter; Start = start;
        _center.ModeChanged += (_, _) => OnCenterChanged();
        _catalogs.CurrentChanged += _ => Dispatcher.UIThread.Post(OnCatalogChanged);
        _ctx.Changed += (_, _) => { OnPropertyChanged(nameof(SelectionText)); };
        grid.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(GridViewModel.Total) or nameof(GridViewModel.SelectedCount)) { OnPropertyChanged(nameof(SelectionText)); Filter.RefreshCount(); } };
        WeakReferenceMessenger.Default.Register<ShellNotice>(this, (_, m) => Dispatcher.UIThread.Post(() => Notify(m.Text, m.IsError)));
        _noticeTimer.Tick += (_, _) => { _noticeTimer.Stop(); Notice = ""; };
        OnCatalogChanged();
        _ = Grid.ReloadAsync();
    }

    public BrowseState State { get; }
    public LeftPanelViewModel Left { get; }
    public GridViewModel Grid { get; }
    public FilterBarViewModel Filter { get; }
    public StartViewModel Start { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowGridTools))] private bool _hasCatalog;
    [ObservableProperty] private string _catalogName = "";
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private bool _noticeIsError;
    [ObservableProperty] private object? _centerContent;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowGridTools))] private bool _isGridMode = true;
    [ObservableProperty] private bool _isViewerMode;
    [ObservableProperty] private bool _isTimelineMode;
    [ObservableProperty] private bool _leftPanelVisible = true;

    public object? RightPanel => _slots.FirstOrDefault(s => s.Slot == ShellSlot.RightPanel)?.ViewModel;
    public object? Filmstrip => _slots.FirstOrDefault(s => s.Slot == ShellSlot.Filmstrip)?.ViewModel;
    public bool ShowGridTools => HasCatalog && IsGridMode;
    public bool HasViewer => _center.CanOpenViewer;
    public bool HasTimeline => _slots.Any(s => s.Slot == ShellSlot.Timeline);

    public string WindowTitle => HasCatalog ? $"{CatalogName} - Reelkeeper" : "Reelkeeper";
    public string ScopeText => State.ScopeTitle;
    public string SelectionText => Grid.SelectedCount > 1 ? $"{Grid.SelectedCount:N0} selected of {Grid.Total:N0}" : $"{Grid.Total:N0} items";

    private void OnCatalogChanged()
    {
        var c = _catalogs.Info;
        HasCatalog = c != null; IsReadOnly = c?.ReadOnly == true; CatalogName = c is null ? "" : Path.GetFileName(c.Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        OnPropertyChanged(nameof(WindowTitle));
        Left.Refresh();
        State.SetScope(Scope.Everything, "All clips");
        OnCenterChanged();
    }

    private void OnCenterChanged()
    {
        IsGridMode = _center.Mode == CenterMode.Grid; IsViewerMode = _center.Mode == CenterMode.Viewer; IsTimelineMode = _center.Mode == CenterMode.Timeline;
        CenterContent = _center.Mode switch
        {
            CenterMode.Viewer => _slots.FirstOrDefault(s => s.Slot == ShellSlot.Viewer)?.ViewModel,
            CenterMode.Timeline => _slots.FirstOrDefault(s => s.Slot == ShellSlot.Timeline)?.ViewModel,
            _ => Grid,
        };
    }

    public void Notify(string text, bool error = false) { Notice = text; NoticeIsError = error; _noticeTimer.Stop(); _noticeTimer.Start(); }

    // ----- modes -----
    [RelayCommand] private void ShowGrid() => _center.ShowGrid();
    [RelayCommand] private void ShowViewer() { if (_ctx.Active != null) Grid.OpenActive(); else Notify("Select a clip first, then press E."); }
    [RelayCommand] private void ShowTimeline() => _center.ShowTimeline();
    [RelayCommand] private void ToggleLeftPanel() => LeftPanelVisible = !LeftPanelVisible;

    // ----- catalogs and import -----
    [RelayCommand] private void NewCatalog() { _ctx.SetSelection(Array.Empty<ItemId>(), null); ShowStart(); }
    private void ShowStart() { HasCatalog = false; }
    [RelayCommand] private async Task OpenCatalog()
    {
        var path = await _dialogs.PickCatalogFileAsync();
        if (path is null) return;
        try { _catalogs.Open(path); } catch (Exception ex) { Notify(ex.Message, true); }
    }

    [RelayCommand]
    private async Task Import()
    {
        if (!HasCatalog) { Notify("Create or open a catalog first."); return; }
        var vm = _importFactory();
        await _dialogs.ShowAsync(vm, "Import video");
        await Grid.ReloadAsync();
        Left.Refresh();
    }

    // ----- ratings, flags, labels (ORG-F-001, ORG-F-004, ORG-F-006) -----
    public Task SetRatingAsync(int stars) => ApplyAsync(ids => _organize.SetRating(ids, stars), stars == 0 ? "Rating cleared" : $"{stars} star{(stars == 1 ? "" : "s")}");
    public Task SetFlagAsync(Flag flag) => ApplyAsync(ids => _organize.SetFlag(ids, flag), flag switch { Flag.Pick => "Picked", Flag.Reject => "Rejected", _ => "Flag cleared" });
    public Task SetLabelAsync(ColorLabel label) => ApplyAsync(ids => _organize.SetLabel(ids, label), label == ColorLabel.None ? "Label cleared" : $"{label} label");

    private async Task ApplyAsync(Action<IReadOnlyCollection<ItemId>> apply, string what)
    {
        var ids = _ctx.Targets();
        if (ids.Count == 0) { Notify("Select something first."); return; }
        if (ids.Count > BatchConfirmThreshold &&
            !await _dialogs.ConfirmAsync("Change many items?", $"This changes {ids.Count:N0} items: {what.ToLowerInvariant()}. Continue?", "Change them"))
            return;
        try { await Task.Run(() => apply(ids)); Notify($"{what}: {ids.Count:N0} item{(ids.Count == 1 ? "" : "s")}"); }
        catch (Exception ex) { Notify(ex.Message, true); }
    }

    // ----- read-only catalog (SDD 4.13: single writer) -----
    [ObservableProperty] private bool _isReadOnly;
    public string ReadOnlyText => "This catalog is open read-only because another Reelkeeper has it open. You can browse and search; changes are switched off.";

    // ----- files, removal, time shift, about (CAT-F-008, META-F-005) -----
    private List<ClipId> TargetClips()
    {
        var list = new List<ClipId>();
        foreach (var id in _ctx.Targets())
        {
            var i = Grid.Items.IndexOf(id);
            if (i >= 0 && Grid.Items.TryGet(i) is { } s) list.Add(s.ClipId);
            else if (_clips.ClipOfItem(id) is { } c) list.Add(c.Id);
        }
        return list.Distinct().ToList();
    }

    [RelayCommand]
    private async Task RemoveSelected()
    {
        if (IsReadOnly) { Notify("The catalog is read-only.", true); return; }
        var clips = TargetClips();
        if (clips.Count == 0) { Notify("Select something first."); return; }
        var n = clips.Count;
        if (!await _dialogs.ConfirmAsync("Remove from catalog?",
                $"Remove {n:N0} clip{(n == 1 ? "" : "s")} from the catalog? Their ratings, moments, trips and collections go with them. " +
                "Your video files are not touched.", "Remove"))
            return;
        try { await Task.Run(() => _clips.Remove(clips)); _ctx.SetSelection(Array.Empty<ItemId>(), null); Notify($"Removed {n:N0} from the catalog"); }
        catch (Exception ex) { Notify(ex.Message, true); }
    }

    [RelayCommand]
    private async Task ShiftTime()
    {
        if (IsReadOnly) { Notify("The catalog is read-only.", true); return; }
        var clips = TargetClips();
        if (clips.Count == 0) { Notify("Select something first."); return; }
        var vm = new ShiftTimeViewModel(clips.Count);
        await _dialogs.ShowAsync(vm, "Shift capture time");
        if (vm.Result is not { } delta) return;
        if (clips.Count > BatchConfirmThreshold &&
            !await _dialogs.ConfirmAsync("Change many clips?", $"This moves the capture time of {clips.Count:N0} clips. Continue?", "Move them")) return;
        try { await Task.Run(() => _clips.ShiftCaptureTime(clips, delta)); Notify($"Shifted {clips.Count:N0} clip{(clips.Count == 1 ? "" : "s")}"); }
        catch (Exception ex) { Notify(ex.Message, true); }
    }

    [RelayCommand] private Task About() => _dialogs.ShowAsync(new AboutViewModel(), "About Reelkeeper");

    [RelayCommand]
    private async Task AddToCollection()
    {
        if (IsReadOnly) { Notify("The catalog is read-only.", true); return; }
        var ids = _ctx.Targets();
        if (ids.Count == 0) { Notify("Select something first."); return; }
        var vm = new ChooseCollectionViewModel(_collections.List(), ids.Count);
        await _dialogs.ShowAsync(vm, "Add to collection");
        try
        {
            if (vm.ResultId is { } id) { var list = ids.ToList(); await Task.Run(() => _collections.Add(id, list)); Notify($"Added {ids.Count:N0} to the collection"); }
            else if (vm.ResultNewName is { } name) { var list = ids.ToList(); await Task.Run(() => { var c = _collections.Create(name); _collections.Add(c, list); }); Notify($"Created {name} with {ids.Count:N0} item{(ids.Count == 1 ? "" : "s")}"); }
        }
        catch (Exception ex) { Notify(ex.Message, true); }
    }

    [RelayCommand]
    private async Task CheckFiles()
    {
        if (!HasCatalog) { Notify("Create or open a catalog first."); return; }
        var vm = _filesFactory();
        _ = vm.LoadAsync();
        await _dialogs.ShowAsync(vm, "Check files");
        await Grid.ReloadAsync();
        Left.Refresh();
    }
}
