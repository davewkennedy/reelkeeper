using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Services;

/// <summary>The grid's current view: every item of the current scope + filters + sort (a window of it is loaded at a time).</summary>
public interface IItemView
{
    int Count { get; }
    /// <summary>The item at index, or null when that page isn't loaded yet (it is requested; Loaded fires).</summary>
    ItemSummary? TryGet(int index);
    Task<ItemSummary?> GetAsync(int index, CancellationToken ct = default);
    /// <summary>Index of an item among the LOADED ones, or -1.</summary>
    int IndexOf(ItemId id);
    /// <summary>The view was replaced (new scope/filter/sort or a re-query).</summary>
    event EventHandler? Reset;
    /// <summary>A page finished loading.</summary>
    event EventHandler? Loaded;
}

/// <summary>What is shown, selected and active. John's filmstrip, viewer and panels use this (owner: Bobby).</summary>
public interface IBrowseContext
{
    IItemView Items { get; }
    /// <summary>The item the panels edit and the rating/flag/label keys act on (may be a moment, may not be in Items).</summary>
    ItemId? Active { get; }
    IReadOnlyList<ItemId> Selection { get; }
    /// <summary>Makes any item active (in Items or not). Sets the selection to just that item.</summary>
    void SetActive(ItemId id);
    void SetSelection(IEnumerable<ItemId> ids, ItemId? active);
    event EventHandler? Changed;
}

public enum CenterMode { Grid, Viewer, Timeline }
public enum ShellSlot { Viewer, Filmstrip, RightPanel, Timeline }

/// <summary>John registers one of these per slot in DI (the View is found by the ViewLocator from the ViewModel's name).</summary>
public interface IShellSlot
{
    ShellSlot Slot { get; }
    object ViewModel { get; }
}

public interface ICenterModeService
{
    CenterMode Mode { get; }
    bool CanOpenViewer { get; }
    void OpenViewer(ItemId item, TimeSpan? startAt = null);
    void ShowGrid();
    void ShowTimeline();
    event EventHandler? ModeChanged;
}
