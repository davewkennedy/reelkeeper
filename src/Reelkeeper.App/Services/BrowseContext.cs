using CommunityToolkit.Mvvm.Messaging;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Services;

/// <summary>
/// The one selection and active-item holder (owner: Bobby). Implements Core's ISelectionService (Primary == Active) and
/// adds the grid's current view. The grid sets the view; panels and the viewer read it.
/// </summary>
public sealed class BrowseContext : IBrowseContext, ISelectionService
{
    private IItemView _items = new EmptyView();
    private List<ItemId> _selection = new();
    private ItemId? _active;

    public IItemView Items => _items;
    public ItemId? Active => _active;
    public IReadOnlyList<ItemId> Selection => _selection;
    public event EventHandler? Changed;

    // ISelectionService
    IReadOnlyList<ItemId> ISelectionService.Items => _selection;
    ItemId? ISelectionService.Primary => _active;
    event Action? ISelectionService.Changed { add => _coreChanged += value; remove => _coreChanged -= value; }
    private event Action? _coreChanged;
    void ISelectionService.Set(IReadOnlyList<ItemId> items, ItemId? primary) => SetSelection(items, primary);
    void ISelectionService.Clear() => SetSelection(Array.Empty<ItemId>(), null);

    internal void SetItems(IItemView view) { _items = view; Changed?.Invoke(this, EventArgs.Empty); }

    public void SetActive(ItemId id) => SetSelection(new[] { id }, id);

    public void SetSelection(IEnumerable<ItemId> ids, ItemId? active)
    {
        var list = ids.Distinct().ToList();
        var newActive = active ?? (list.Count > 0 ? list[^1] : null);
        if (list.SequenceEqual(_selection) && newActive == _active) return;
        _selection = list;
        _active = newActive;
        Changed?.Invoke(this, EventArgs.Empty);
        _coreChanged?.Invoke();
        WeakReferenceMessenger.Default.Send(new SelectionChanged(_selection, _active));
        WeakReferenceMessenger.Default.Send(new ActiveItemChanged(_active));
    }

    /// <summary>The items the rating/flag/label keys act on: the selection, or the active item when nothing else is selected.</summary>
    public IReadOnlyCollection<ItemId> Targets() => _selection.Count > 0 ? _selection : _active is { } a ? new[] { a } : Array.Empty<ItemId>();

    private sealed class EmptyView : IItemView
    {
        public int Count => 0;
        public ItemSummary? TryGet(int index) => null;
        public Task<ItemSummary?> GetAsync(int index, CancellationToken ct = default) => Task.FromResult<ItemSummary?>(null);
        public int IndexOf(ItemId id) => -1;
        public event EventHandler? Reset { add { } remove { } }
        public event EventHandler? Loaded { add { } remove { } }
    }
}

public sealed class CenterModeService : ICenterModeService
{
    private readonly IEnumerable<IShellSlot> _slots;
    private readonly BrowseContext _ctx;
    public CenterModeService(IEnumerable<IShellSlot> slots, BrowseContext ctx) { _slots = slots; _ctx = ctx; }

    public CenterMode Mode { get; private set; } = CenterMode.Grid;
    public bool CanOpenViewer => _slots.Any(s => s.Slot == ShellSlot.Viewer);
    public event EventHandler? ModeChanged;

    public void OpenViewer(ItemId item, TimeSpan? startAt = null)
    {
        if (!CanOpenViewer) { WeakReferenceMessenger.Default.Send(new ShellNotice("The viewer is not available in this build.", true)); return; }
        _ctx.SetActive(item);
        Set(CenterMode.Viewer);
        WeakReferenceMessenger.Default.Send(new OpenViewerRequested(item, startAt));
    }

    public void ShowGrid() => Set(CenterMode.Grid);
    public void ShowTimeline() { if (_slots.Any(s => s.Slot == ShellSlot.Timeline)) Set(CenterMode.Timeline); }

    private void Set(CenterMode mode)
    {
        if (mode == Mode) return;
        Mode = mode;
        ModeChanged?.Invoke(this, EventArgs.Empty);
    }
}
