// Reads the records the panels show, through Core's IOrganizeService
// (GetItems, KeywordsOf). A seam so panel tests can feed records directly.
// Owner: John Redcorn.
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Viewer.ViewModels;

public interface IItemReader
{
    IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> items);
    /// <summary>The union of the items' keywords; ItemCount = how many of these items have each.</summary>
    IReadOnlyList<KeywordInfo> KeywordsOf(IReadOnlyCollection<ItemId> items);
}

public sealed class OrganizeItemReader(IOrganizeService organize) : IItemReader
{
    public IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> items)
    {
        if (items.Count == 0) return [];
        try { return organize.GetItems(items); }
        catch (InvalidOperationException) { return []; }      // no catalog open
    }

    public IReadOnlyList<KeywordInfo> KeywordsOf(IReadOnlyCollection<ItemId> items)
    {
        if (items.Count == 0) return [];
        try { return organize.KeywordsOf(items); }
        catch (InvalidOperationException) { return []; }
    }
}
