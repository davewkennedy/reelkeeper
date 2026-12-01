using CommunityToolkit.Mvvm.ComponentModel;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Services;

/// <summary>
/// THE shared "what the grid shows" object (owner: Bobby): scope (catalog, folder, trip, date, collection) + filters + sort.
/// The left panel, the filter bar and John's timeline all change it through these methods; the grid and the filmstrip
/// re-query when Changed fires. Use the methods, don't mutate the records.
/// </summary>
public sealed partial class BrowseState : ObservableObject
{
    [ObservableProperty] private Scope _scope = Scope.Everything;
    [ObservableProperty] private string _scopeTitle = "All clips";
    [ObservableProperty] private ItemFilter _filter = ItemFilter.None;
    [ObservableProperty] private SortOrder _sort = SortOrder.Default;

    /// <summary>Raised once after any change of scope, filter or sort.</summary>
    public event EventHandler? Changed;

    public bool HasFilters => Filter != ItemFilter.None;

    public ItemQuery CreateQuery(int offset, int count) => new ItemQuery { Scope = Scope, Filter = Filter, Sort = Sort, Offset = offset, Count = count };

    public void SetScope(Scope scope, string title)
    {
        Scope = scope; ScopeTitle = title;
        Raise();
    }

    public void UpdateFilter(Func<ItemFilter, ItemFilter> edit)
    {
        var next = edit(Filter);
        if (next == Filter) return;
        Filter = next;
        OnPropertyChanged(nameof(HasFilters));
        Raise();
    }

    /// <summary>For the timeline: show only items captured on local days from..to inclusive. Null clears that end.</summary>
    public void SetDateRange(DateOnly? from, DateOnly? to) => UpdateFilter(f => f with { From = from, To = to });

    public void SetSort(SortField field, bool descending)
    {
        if (Sort.Field == field && Sort.Descending == descending) return;
        Sort = new SortOrder(field, descending);
        Raise();
    }

    public void ClearFilters()
    {
        if (!HasFilters) return;
        Filter = ItemFilter.None;
        OnPropertyChanged(nameof(HasFilters));
        Raise();
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}
