using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>A node of the folder or date tree (COL-F-001, DATE-F-001).</summary>
public sealed class NavNode
{
    public string Name { get; init; } = "";
    public int Count { get; init; }
    public string CountText => Count.ToString("N0");
    public Scope Scope { get; init; } = Core.Model.Scope.Everything;
    public string Title { get; init; } = "";
    public string Tip { get; init; } = "";
    public ObservableCollection<NavNode> Children { get; } = new();
}

/// <summary>A trip, a collection or a catalog shortcut in the left panel.</summary>
public sealed class NavItem
{
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public int Count { get; init; }
    public string CountText => Count.ToString("N0");
    public Scope Scope { get; init; } = Core.Model.Scope.Everything;
    public string Glyph { get; init; } = "";
    public bool IsProposed { get; init; }
    public TripSummary? Trip { get; init; }
    public CollectionSummary? Collection { get; init; }
    public bool IsCollection => Collection != null;
    public bool IsSmart => Collection?.Kind == CollectionKind.Smart;
    /// <summary>Why a smart collection's saved rule can't be used (shown as a tooltip), or empty.</summary>
    public string Warning => Collection?.Error ?? "";
    public bool IsTrip => Trip != null;
    public int NewClips { get; init; }
    public bool HasNewClips => NewClips > 0;
    public string NewClipsText => $"{NewClips:N0} new clip{(NewClips == 1 ? "" : "s")} may belong here";
}

/// <summary>The left panel: catalog, folders, trips, dates, collections. Picking one changes the BrowseState scope.</summary>
public sealed partial class LeftPanelViewModel : ObservableObject
{
    private readonly BrowseState _state;
    private readonly INavigationService _nav;
    private readonly Func<ITripService> _tripFactory;
    private ITripService _trips => _tripFactory();
    private readonly ICollectionService _collections;
    private readonly ICatalogEvents _events;
    private bool _refreshing;
    private readonly ICatalogService _catalogs;
    private readonly IOrganizeService _organize;
    private readonly ISearchService _search;
    private readonly IDialogService _dialogs;
    private readonly BrowseContext _ctx;

    public LeftPanelViewModel(BrowseState state, INavigationService nav, Func<ITripService> trips, ICollectionService collections, ICatalogEvents events, IDialogService dialogs, BrowseContext ctx, ICatalogService catalogs, IOrganizeService organize, ISearchService search)
    {
        _state = state; _nav = nav; _tripFactory = trips; _collections = collections; _events = events; _dialogs = dialogs; _ctx = ctx; _catalogs = catalogs; _organize = organize; _search = search;
        _events.Changed += c =>
        {
            if ((c.What & (ChangeKind.Trips | ChangeKind.Collections | ChangeKind.Clips | ChangeKind.Moments | ChangeKind.Catalog)) != 0)
                Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        };
    }

    public ObservableCollection<NavNode> Folders { get; } = new();
    public ObservableCollection<NavNode> Dates { get; } = new();
    public ObservableCollection<NavItem> Trips { get; } = new();
    public ObservableCollection<NavItem> Collections { get; } = new();
    public ObservableCollection<NavItem> CatalogItems { get; } = new();

    public bool HasProposed => Trips.Any(t => t.IsProposed);
    [ObservableProperty] private NavNode? _selectedFolder;
    [ObservableProperty] private NavNode? _selectedDate;

    private int _refreshRun;
    private sealed record Snapshot(List<NavItem> Catalog, List<NavNode> Folders, List<NavNode> Dates, List<NavItem> Trips, List<NavItem> Collections);

    /// <summary>Reloads every list from Core on a background thread, then shows it (needs an open catalog).</summary>
    public void Refresh() => _ = RefreshAsync();

    public async Task RefreshAsync()
    {
        var run = ++_refreshRun;
        Snapshot? snap = null;
        if (_catalogs.Info is not null)
        {
            try { snap = await Task.Run(Gather); }
            catch (Exception) { snap = null; }   // the catalog closed under us: show nothing
        }
        if (run != _refreshRun) return;           // a newer refresh is on its way
        _refreshing = true;
        try
        {
            CatalogItems.Clear(); Folders.Clear(); Dates.Clear(); Trips.Clear(); Collections.Clear();
            SelectedFolder = null; SelectedDate = null;
            if (snap is null) return;
            foreach (var i in snap.Catalog) CatalogItems.Add(i);
            foreach (var n in snap.Folders) Folders.Add(n);
            foreach (var n in snap.Dates) Dates.Add(n);
            foreach (var i in snap.Trips) Trips.Add(i);
            foreach (var i in snap.Collections) Collections.Add(i);
        }
        finally { _refreshing = false; OnPropertyChanged(nameof(HasProposed)); }
    }

    private Snapshot Gather()
    {
        var root = _nav.FolderTree();
        var trips = _trips;
        return new Snapshot(
            new List<NavItem> { new() { Name = "All clips", Count = root.Count, Glyph = "▤", Scope = Scope.Everything } },
            root.Children.Select(MapFolder).ToList(),
            _nav.DateTree().Select(MapDate).ToList(),
            trips.List().Where(t => t.Status != TripStatus.Dismissed).OrderBy(t => t.Status).ThenBy(t => t.StartLocal)
                 .Select(t => new NavItem
                 {
                     Name = t.Name, Detail = $"{t.StartLocal:MMM d} to {t.EndLocal:MMM d, yyyy}" + (t.Status == TripStatus.Proposed ? "  (proposed)" : ""),
                     Count = t.ClipCount, Scope = new Scope.Trip(t.Id), IsProposed = t.Status == TripStatus.Proposed, Trip = t,
                     NewClips = t.Status == TripStatus.Accepted ? trips.CandidatesFor(t.Id).Count : 0,
                     Glyph = t.Status == TripStatus.Proposed ? "◌" : "◉",
                 }).ToList(),
            _collections.List().Select(c => new NavItem { Collection = c, Name = c.Name, Count = c.ItemCount, Scope = new Scope.Collection(c.Id), Glyph = c.Error != null ? "⚠" : c.Kind == CollectionKind.Smart ? "✦" : "▣" }).ToList());
    }

    private static NavNode MapFolder(FolderNode f)
    {
        // Collapse a chain of folders that hold no clips of their own and have one subfolder: "C:\ / Users / me / Videos".
        var name = f.Name;
        while (f.Children.Count == 1 && f.Children[0].Count == f.Count)
        {
            f = f.Children[0];
            name += " / " + f.Name;
        }
        var n = new NavNode { Name = f.Name, Tip = f.Path, Count = f.Count, Scope = new Scope.Folder(f.Path, true), Title = f.Name };
        foreach (var c in f.Children) n.Children.Add(MapFolder(c));
        return n;
    }

    private static NavNode MapDate(DateNode d)
    {
        var name = d.Day is { } day ? $"{day}" : d.Month is { } m ? System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.GetMonthName(m) : d.Year.ToString();
        var title = d.Day is { } dd ? new DateTime(d.Year, d.Month!.Value, dd).ToString("MMMM d, yyyy") : d.Month is { } mm ? new DateTime(d.Year, mm, 1).ToString("MMMM yyyy") : d.Year.ToString();
        var n = new NavNode { Name = name, Count = d.Count, Scope = new Scope.Date(d.Year, d.Month, d.Day), Title = title };
        foreach (var c in d.Children) n.Children.Add(MapDate(c));
        return n;
    }

    // ----- selection -> scope -----
    partial void OnSelectedFolderChanged(NavNode? value) { if (value != null && !_refreshing) { SelectedDate = null; _state.SetScope(value.Scope, value.Title); } }
    partial void OnSelectedDateChanged(NavNode? value) { if (value != null && !_refreshing) { SelectedFolder = null; _state.SetScope(value.Scope, value.Title); } }

    [RelayCommand]
    private void ChooseItem(NavItem item)
    {
        SelectedFolder = null; SelectedDate = null;
        _state.SetScope(item.Scope, item.Name);
    }

    // ----- trip actions (TRIP-F-002, 004, 005; SDD 4.13: any user change makes a trip Accepted) -----
    private static void Say(string text, bool error = false) =>
        WeakReferenceMessenger.Default.Send(new ShellNotice(text, error));

    // Core writes can touch thousands of rows (merge, split, accept all): never on the UI thread.
    private async void Try(Action action, string done)
    {
        try { await Task.Run(action); Say(done); await RefreshAsync(); }
        catch (CatalogReadOnlyException) { Say("The catalog is read-only.", true); }
        catch (Exception ex) { Say(ex.Message, true); }
    }

    [RelayCommand] private void AcceptTrip(NavItem item) { if (item.Trip is { } t) Try(() => _trips.Accept(t.Id), $"Accepted {t.Name}"); }
    [RelayCommand] private void DismissTrip(NavItem item) { if (item.Trip is { } t) Try(() => _trips.Dismiss(t.Id), $"Dismissed {t.Name}"); }
    [RelayCommand] private void AddNewClips(NavItem item)
    {
        if (item.Trip is not { } t) return;
        Try(() => _trips.AddClips(t.Id, _trips.CandidatesFor(t.Id)), $"Added {item.NewClips:N0} clip{(item.NewClips == 1 ? "" : "s")} to {t.Name}");
    }

    [RelayCommand]
    private async Task RenameTrip(NavItem item)
    {
        if (item.Trip is not { } t) return;
        var vm = new PromptViewModel("Rename trip", "A short name, like \"Borrego Springs\".", t.Name, "Rename");
        await _dialogs.ShowAsync(vm, "Rename trip");
        if (vm.Result is { } name && name != t.Name) Try(() => _trips.Rename(t.Id, name), $"Renamed to {name}");
    }

    [RelayCommand]
    private async Task MergeTrip(NavItem item)
    {
        if (item.Trip is not { } t) return;
        var vm = new MergeTripsViewModel(_trips.List().Where(x => x.Status != TripStatus.Dismissed), t.Id);
        await _dialogs.ShowAsync(vm, "Merge trips");
        if (vm.Result is { } ids) Try(() => _trips.Merge(ids, vm.ResultName), $"Merged {ids.Count} trips");
    }

    [RelayCommand]
    private async Task SplitTrip(NavItem item)
    {
        if (item.Trip is not { } t) return;
        var vm = new SplitTripViewModel(t);
        await _dialogs.ShowAsync(vm, "Split trip");
        if (vm.Result is { } at) Try(() => _trips.Split(t.Id, at), $"Split {t.Name} at {at:MMM d, h:mm tt}");
    }

    [RelayCommand]
    private async Task NewTripFromSelection()
    {
        var clips = new List<ClipId>();
        foreach (var id in _ctx.Targets())
        {
            var i = _ctx.Items.IndexOf(id);
            if (i >= 0 && _ctx.Items.TryGet(i) is { } s) clips.Add(s.ClipId);
        }
        clips = clips.Distinct().ToList();
        if (clips.Count == 0) { Say("Select some clips first."); return; }
        var vm = new PromptViewModel("New trip", $"Name a trip made of the {clips.Count:N0} selected clip{(clips.Count == 1 ? "" : "s")}.", "", "Create");
        await _dialogs.ShowAsync(vm, "New trip");
        if (vm.Result is { } name) Try(() => _trips.Create(name, clips), $"Created {name}");
    }

    // ----- collection actions (COL-F-002..004) -----
    private string? KeywordPath(long id)
    {
        string? Walk(IReadOnlyList<KeywordNode> nodes)
        {
            foreach (var n in nodes) { if (n.Id.Value == id) return n.FullPath; if (Walk(n.Children) is { } p) return p; }
            return null;
        }
        return Walk(_organize.KeywordTree());
    }

    private SmartRuleEditorViewModel NewEditor(string name = "", SmartRule? rule = null)
        => new(_trips.List(), p => _organize.FindKeyword(p), KeywordPath, r => _search.CountMatches(r), name, rule);

    [RelayCommand]
    private async Task NewCollection()
    {
        var vm = new PromptViewModel("New collection", "A hand-picked set of clips. Add clips to it from the grid.", "", "Create");
        await _dialogs.ShowAsync(vm, "New collection");
        if (vm.Result is { } name) Try(() => _collections.Create(name), $"Created {name}");
    }

    [RelayCommand]
    private async Task NewSmartCollection()
    {
        var vm = NewEditor();
        await _dialogs.ShowAsync(vm, "New smart collection");
        if (vm.ResultRule is { } rule && vm.ResultName is { } name) Try(() => _collections.CreateSmart(name, rule), $"Created {name}");
    }

    [RelayCommand]
    private async Task EditCollectionRule(NavItem item)
    {
        if (item.Collection is not { Kind: CollectionKind.Smart } c || _collections.Get(c.Id) is not { } full) return;
        var vm = new SmartRuleEditorViewModel(_trips.List(), p => _organize.FindKeyword(p), KeywordPath, r => _search.CountMatches(r),
                                              c.Name, full.Rule, full.Rule is null ? (full.RuleError ?? c.Error) : null);
        await _dialogs.ShowAsync(vm, "Edit smart collection");
        if (vm.ResultRule is not { } rule || vm.ResultName is not { } name) return;
        Try(() => { if (name != c.Name) _collections.Rename(c.Id, name); _collections.SetRule(c.Id, rule); }, $"Saved {name}");
    }

    [RelayCommand]
    private async Task RenameCollection(NavItem item)
    {
        if (item.Collection is not { } c) return;
        var vm = new PromptViewModel("Rename collection", "", c.Name, "Rename");
        await _dialogs.ShowAsync(vm, "Rename collection");
        if (vm.Result is { } name && name != c.Name) Try(() => _collections.Rename(c.Id, name), $"Renamed to {name}");
    }

    [RelayCommand]
    private async Task DeleteCollection(NavItem item)
    {
        if (item.Collection is not { } c) return;
        if (!await _dialogs.ConfirmAsync("Delete collection?", $"Delete the collection \"{c.Name}\"? The clips in it stay in the catalog.", "Delete")) return;
        Try(() => _collections.Delete(c.Id), $"Deleted {c.Name}");
    }

    [RelayCommand]
    private void AcceptAllProposed()
    {
        var proposed = Trips.Where(t => t.Trip is { Status: TripStatus.Proposed }).Select(t => t.Trip!).ToList();
        if (proposed.Count == 0) return;
        Try(() => { foreach (var t in proposed) _trips.Accept(t.Id); }, $"Accepted {proposed.Count} trip{(proposed.Count == 1 ? "" : "s")}");
    }
}
