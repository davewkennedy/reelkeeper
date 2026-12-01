namespace Reelkeeper.Core.Model;

/// <summary>Where the grid looks (the left panel's choice).</summary>
public abstract record Scope
{
    public sealed record All : Scope;
    public sealed record Folder(string Path, bool IncludeSubfolders = true) : Scope;
    public sealed record Trip(TripId Id) : Scope;
    /// <summary>A local year, month or day (DATE-F-001): Month/Day null for the wider spans.</summary>
    public sealed record Date(int Year, int? Month = null, int? Day = null) : Scope;
    /// <summary>A manual or smart collection (smart rules are evaluated inside the query).</summary>
    public sealed record Collection(CollectionId Id) : Scope;

    public static readonly Scope Everything = new All();
}

/// <summary>The filter bar (FIND-F-001/002). Every set field narrows the result (AND).</summary>
public sealed record ItemFilter
{
    public string? Text { get; init; }                         // titles, captions, keywords, file names (FTS5)
    public int? MinRating { get; init; }
    public IReadOnlySet<Flag>? Flags { get; init; }
    public IReadOnlySet<ColorLabel>? Labels { get; init; }
    public IReadOnlyList<KeywordId>? Keywords { get; init; }  // all of them (descendants count)
    public DateOnly? From { get; init; }                       // local days, inclusive
    public DateOnly? To { get; init; }
    public string? Camera { get; init; }
    public TripId? Trip { get; init; }
    public string? Folder { get; init; }                       // subfolders included
    public IReadOnlySet<ItemKind>? Kinds { get; init; }        // null: clips and moments
    public IReadOnlySet<ClipStatus>? Statuses { get; init; }
    // Moments match Trip/date/Folder/Camera through their clip; keywords/text only on their own (SDD 4.13).
    // A keyword matches its descendants.

    public static readonly ItemFilter None = new();
}

public enum SortField { CapturedAt, ImportedAt, Name, Duration, Rating }

/// <summary>BRW-F-007. Ties break by capture time, then id, so pages are stable.</summary>
public sealed record SortOrder(SortField Field = SortField.CapturedAt, bool Descending = false)
{
    public static readonly SortOrder Default = new();
}

/// <summary>A grid page request: scope + filter + sort + window (the grid pages lazily, BRW-F-006).</summary>
public sealed record ItemQuery
{
    public Scope Scope { get; init; } = Scope.Everything;
    public ItemFilter Filter { get; init; } = ItemFilter.None;
    public SortOrder Sort { get; init; } = SortOrder.Default;
    public int Offset { get; init; }
    public int Count { get; init; } = 200;
}

/// <summary>A page of results and the total count matching (FIND-F-002).</summary>
public sealed record QueryPage(IReadOnlyList<ItemSummary> Items, int TotalCount);

/// <summary>A folder in the left panel (COL-F-001): counts include subfolders.</summary>
public sealed record FolderNode(string Path, string Name, int Count, IReadOnlyList<FolderNode> Children);

/// <summary>A year / month / day in the date tree (DATE-F-001), local wall-clock.</summary>
public sealed record DateNode(int Year, int? Month, int? Day, int Count, IReadOnlyList<DateNode> Children);

/// <summary>One day on the timeline (DATE-F-002).</summary>
public readonly record struct DayCount(DateOnly Day, int Count);
