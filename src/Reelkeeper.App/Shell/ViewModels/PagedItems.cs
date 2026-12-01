using System.Collections;
using System.Collections.Specialized;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>
/// The grid's data: Count items of which only the pages near the viewport are loaded (BRW-F-006: 20,000 clips stay
/// responsive). Serves the ItemsRepeater as an IList of tile view models and everyone else as an IItemView.
/// </summary>
public sealed class PagedItems : IList, INotifyCollectionChanged, IItemView
{
    public const int PageSize = 200;
    private readonly Func<int, int, CancellationToken, Task<QueryPage>> _query;
    private readonly Action<Action> _post;
    private ItemTileViewModel?[] _tiles = Array.Empty<ItemTileViewModel?>();
    private readonly HashSet<int> _requested = new();
    private readonly Dictionary<ItemId, int> _byId = new();
    private CancellationTokenSource _cts = new();
    private int _count;

    /// <param name="query">(offset, count, ct) -> a page of the current view.</param>
    /// <param name="post">Runs an action on the UI thread.</param>
    public PagedItems(Func<int, int, CancellationToken, Task<QueryPage>> query, Action<Action> post)
    {
        _query = query; _post = post;
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;
    public event EventHandler? Reset;
    public event EventHandler? Loaded;

    public int Count => _count;
    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public Func<ItemId, bool>? IsSelectedCheck { get; set; }
    public Func<ItemId, bool>? IsActiveCheck { get; set; }

    /// <summary>Throws the loaded pages away, asks for the total again and raises Reset.</summary>
    public async Task ReloadAsync()
    {
        _cts.Cancel(); _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        QueryPage first;
        try { first = await _query(0, PageSize, ct).ConfigureAwait(true); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested) return;
        _count = first.TotalCount;
        _tiles = new ItemTileViewModel?[_count];
        lock (_requested) _requested.Clear();
        _byId.Clear();
        Apply(0, first.Items);
        lock (_requested) _requested.Add(0);
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        Reset?.Invoke(this, EventArgs.Empty);
        Loaded?.Invoke(this, EventArgs.Empty);
    }

    private void Apply(int offset, IReadOnlyList<ItemSummary> items)
    {
        for (var i = 0; i < items.Count && offset + i < _tiles.Length; i++)
        {
            var tile = _tiles[offset + i] ??= new ItemTileViewModel(offset + i);
            tile.Summary = items[i];
            _byId[items[i].Id] = offset + i;
            tile.IsSelected = IsSelectedCheck?.Invoke(items[i].Id) ?? false;
            tile.IsActive = IsActiveCheck?.Invoke(items[i].Id) ?? false;
        }
    }

    private void RequestPage(int page)
    {
        lock (_requested) { if (!_requested.Add(page)) return; }
        var ct = _cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var res = await _query(page * PageSize, PageSize, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested) return;
                _post(() => { if (ct.IsCancellationRequested) return; Apply(page * PageSize, res.Items); Loaded?.Invoke(this, EventArgs.Empty); });
            }
            catch { lock (_requested) _requested.Remove(page); }
        }, CancellationToken.None);
    }

    public ItemTileViewModel? Tile(int index)
    {
        if (index < 0 || index >= _tiles.Length) return null;
        var t = _tiles[index] ??= new ItemTileViewModel(index);
        if (t.Summary is null) RequestPage(index / PageSize);
        return t;
    }

    /// <summary>All loaded tiles (to refresh their selection state).</summary>
    public IEnumerable<ItemTileViewModel> LoadedTiles() { foreach (var t in _tiles) if (t?.Summary != null) yield return t; }

    // ----- IItemView -----
    public ItemSummary? TryGet(int index) => index >= 0 && index < _tiles.Length ? Tile(index)?.Summary : null;
    public async Task<ItemSummary?> GetAsync(int index, CancellationToken ct = default)
    {
        var s = TryGet(index);
        if (s != null || index < 0 || index >= _count) return s;
        var page = index / PageSize;
        var res = await _query(page * PageSize, PageSize, ct).ConfigureAwait(true);
        Apply(page * PageSize, res.Items);
        return TryGet(index);
    }
    public int IndexOf(ItemId id) => _byId.TryGetValue(id, out var i) ? i : -1;

    // ----- IList (read only; the ItemsRepeater only reads) -----
    public object? this[int index] { get => Tile(index); set => throw new NotSupportedException(); }
    public IEnumerator GetEnumerator() { for (var i = 0; i < _count; i++) yield return Tile(i)!; }
    public void CopyTo(Array array, int index) { for (var i = 0; i < _count; i++) array.SetValue(Tile(i), index + i); }
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => value is ItemTileViewModel t && t.Index < _count && ReferenceEquals(_tiles[t.Index], t);
    public int IndexOf(object? value) => value is ItemTileViewModel t ? t.Index : -1;
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
