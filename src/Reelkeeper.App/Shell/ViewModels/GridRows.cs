using System.Collections;
using System.Collections.Specialized;

namespace Reelkeeper.App.Shell.ViewModels;

/// <summary>One row of tiles (the grid scrolls by rows, so the built-in VirtualizingStackPanel can virtualize it).</summary>
public sealed record GridRow(int Row, int First, int Count, GridViewModel Grid);

/// <summary>The grid's rows: ceil(items / columns) of them. Read only; raises Reset when the item count or the column count changes.</summary>
public sealed class GridRows : IList, INotifyCollectionChanged
{
    private readonly PagedItems _items;
    private readonly GridViewModel _grid;
    private readonly Dictionary<int, GridRow> _cache = new();
    private int _columns = 4;

    public GridRows(PagedItems items, GridViewModel grid) { _items = items; _grid = grid; }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public int Columns
    {
        get => _columns;
        set { value = Math.Max(1, value); if (value == _columns) return; _columns = value; ResetRows(); }
    }

    public void ResetRows() { _cache.Clear(); CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset)); }

    public int Count => (_items.Count + _columns - 1) / _columns;
    public bool IsReadOnly => true;
    public bool IsFixedSize => false;
    public bool IsSynchronized => false;
    public object SyncRoot => this;

    public object? this[int index]
    {
        get
        {
            if (!_cache.TryGetValue(index, out var r))
                _cache[index] = r = new GridRow(index, index * _columns, Math.Min(_columns, _items.Count - index * _columns), _grid);
            return r;
        }
        set => throw new NotSupportedException();
    }

    public IEnumerator GetEnumerator() { for (var i = 0; i < Count; i++) yield return this[i]!; }
    public void CopyTo(Array array, int index) { for (var i = 0; i < Count; i++) array.SetValue(this[i], index + i); }
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(object? value) => value is GridRow r && r.Row < Count;
    public int IndexOf(object? value) => value is GridRow r ? r.Row : -1;
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
