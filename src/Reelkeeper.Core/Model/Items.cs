namespace Reelkeeper.Core.Model;

/// <summary>The records any item (clip or moment) carries (ORG-F-001/002, MOM-F-002).</summary>
public sealed record ItemRecord
{
    public required ItemId Id { get; init; }
    public required ItemKind Kind { get; init; }
    public required ClipId ClipId { get; init; }      // the clip, or the moment's clip
    public MomentId? MomentId { get; init; }          // set for moments
    public int Rating { get; init; }                  // 0-5
    public Flag Flag { get; init; }
    public ColorLabel Label { get; init; }
    public string? Title { get; init; }
    public string? Caption { get; init; }
    public IReadOnlyList<KeywordId> Keywords { get; init; } = [];

    public const int MaxRating = 5;
}

/// <summary>One grid / filmstrip / search row (BRW-F-001, MOM-F-003). Previews are keyed by ClipId.</summary>
public sealed record ItemSummary
{
    public required ItemId Id { get; init; }
    public required ItemKind Kind { get; init; }
    public required ClipId ClipId { get; init; }
    public MomentId? MomentId { get; init; }
    public required string Path { get; init; }
    public required string FileName { get; init; }
    public string? Title { get; init; }
    public required CaptureTime Captured { get; init; }
    public required TimeSpan Duration { get; init; }  // clip duration, or the moment's length
    public TimeSpan Start { get; init; }              // moments: where it starts (0 for clips)
    public TimeSpan? End { get; init; }               // moments: where it ends
    public required int Width { get; init; }
    public required int Height { get; init; }
    public int Rating { get; init; }
    public Flag Flag { get; init; }
    public ColorLabel Label { get; init; }
    public ClipStatus Status { get; init; }
    public bool OutOfRange { get; init; }             // moments: beyond the changed clip's duration
    public DateTime ImportedAtUtc { get; init; }
}

/// <summary>A hierarchical keyword (ORG-F-003): Places &gt; California &gt; Borrego.</summary>
public sealed record Keyword(KeywordId Id, KeywordId? ParentId, string Name)
{
    /// <summary>The separator in typed keyword paths ("Places > California > Borrego").</summary>
    public const string PathSeparator = ">";

    /// <summary>Splits a typed path into trimmed, non-empty names.</summary>
    public static IReadOnlyList<string> ParsePath(string path)
        => path.Split(PathSeparator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}

/// <summary>A keyword with its full path, for panels and suggestions.</summary>
public sealed record KeywordInfo(KeywordId Id, string Name, string FullPath, int ItemCount);

/// <summary>A trip (TRIP-F-001..005). A clip is in at most one non-dismissed trip; moments follow their clip.</summary>
public sealed record Trip
{
    public required TripId Id { get; init; }
    public required string Name { get; init; }
    public required TripStatus Status { get; init; }
    public required DateTime StartLocal { get; init; }
    public required DateTime EndLocal { get; init; }
    public IReadOnlyList<ClipId> Clips { get; init; } = [];
}

/// <summary>A trip row for the left panel.</summary>
public sealed record TripSummary(TripId Id, string Name, TripStatus Status, DateTime StartLocal, DateTime EndLocal, int ClipCount);

/// <summary>A manual collection (an id list) or a smart one (a rule, evaluated on demand; COL-F-002..004).</summary>
public sealed record Collection
{
    public required CollectionId Id { get; init; }
    public required string Name { get; init; }
    public required CollectionKind Kind { get; init; }
    public SmartRule? Rule { get; init; }             // smart collections only
    /// <summary>Set when a stored rule can't be read or isn't valid (Rule is then null and it matches nothing).</summary>
    public string? RuleError { get; init; }
}

/// <summary>Error: an invalid stored smart rule (the collection shows 0 items and this message; never a crash).</summary>
public sealed record CollectionSummary(CollectionId Id, string Name, CollectionKind Kind, int ItemCount, string? Error = null);
