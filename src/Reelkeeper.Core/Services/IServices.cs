using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

// The business logic the App and the CLI call (SDD 2). Every CLI command in SDD 4.12/4.13
// maps to a method here. Owners: Bill unless noted (Trips and XMP: Dale).
// Writes raise ICatalogEvents.Changed after they commit. Writes on a read-only catalog
// throw CatalogReadOnlyException. Batch sizes over ConfirmThreshold should be confirmed by
// the caller first (SDD 4.13; Core doesn't prompt).

public static class Limits
{
    /// <summary>Batch operations on more items than this ask the user first (SDD 4.13).</summary>
    public const int ConfirmThreshold = 100;
}

/// <summary>Raised after every committed write, so views refresh (any thread; marshal to the UI).</summary>
public interface ICatalogEvents
{
    event Action<CatalogChange>? Changed;
    void Raise(CatalogChange change);
}

/// <summary>CAT-F-001: create, open, switch, back up. CLI: catalog create|info, backup.</summary>
public interface ICatalogService
{
    ICatalogStore? Current { get; }
    CatalogInfo? Info { get; }
    /// <summary>The open catalog's previews (thumbnails, skim strips) and their queue; null with none open.</summary>
    IPreviewStore? Previews { get; }
    IPreviewQueue? PreviewQueue { get; }
    /// <summary>Creates and opens a catalog. Returns a warning for synced folders, else null.</summary>
    string? Create(string folder);
    /// <summary>Opens (and switches to) a catalog; read-only if another process holds it and allowed.</summary>
    CatalogInfo Open(string folderOrFile, bool readOnlyIfLocked = true);
    void Close();
    IReadOnlyList<string> Recent { get; }
    /// <summary>Backs up to backups/&lt;timestamp&gt;.reelkeeper; returns the path.</summary>
    string Backup();
    event Action<CatalogInfo?>? CurrentChanged;
}

public sealed record ImportOptions
{
    public bool DryRun { get; init; }            // CLI import --dry-run: report only, write nothing
    /// <summary>A known fingerprint at a new path whose clip is MISSING (mounted volume, file gone): relink (default yes).</summary>
    public bool AcceptRelinks { get; init; } = true;
    /// <summary>... whose clip is OFFLINE (volume not mounted): only offered unless this is set (default no; SDD 4.13).</summary>
    public bool RelinkOffline { get; init; }
    public static readonly ImportOptions Default = new();
}

/// <summary>CAT-F-002..005, 007, 009, 010. CLI: import.</summary>
public interface IImportService
{
    /// <summary>Imports a folder and its subfolders. Never throws for a bad file (errors in the report);
    /// cancellation leaves the catalog consistent and returns a report with Cancelled.</summary>
    Task<ImportReport> ImportAsync(string folder, ImportOptions options, IProgress<ImportProgress>? progress,
                                   CancellationToken cancellationToken);
    /// <summary>Applies relink offers the user accepted (when AcceptRelinks was false).</summary>
    int ApplyRelinks(IReadOnlyCollection<RelinkOffer> offers);
}

public sealed record FileCheckReport(int Ok, int Missing, int Offline, int Changed);

/// <summary>CAT-F-006, CAT-F-008, META-F-003, META-F-005, BRW-F-005. CLI: missing check, locate, remove,
/// date fix, time shift, poster set.</summary>
public interface IClipService
{
    Task<FileCheckReport> CheckFilesAsync(CancellationToken cancellationToken);
    /// <summary>Points clips under a missing folder to its new location; returns how many were relinked.</summary>
    int LocateFolder(string oldFolder, string newFolder);
    /// <summary>Remove from catalog (never from disk), CAT-F-008.</summary>
    void Remove(IReadOnlyCollection<ClipId> clips);
    /// <summary>Sets a clip's capture time (local wall clock + optional offset); source = User.</summary>
    void SetCaptureTime(ClipId clip, DateTime local, int? offsetMinutes);
    /// <summary>Shifts the capture times of many clips by the same amount (META-F-005); source = User.</summary>
    void ShiftCaptureTime(IReadOnlyCollection<ClipId> clips, TimeSpan delta);
    /// <summary>Writes poster_ms and queues a thumbnail regeneration (SDD 4.12); null = back to the default.</summary>
    Task SetPosterAsync(ClipId clip, TimeSpan? at);
    Clip? Get(ClipId clip);
    Clip? ClipOfItem(ItemId item);
}

/// <summary>A keyword tree node with use counts (keyword panel, CLI keyword list).</summary>
public sealed record KeywordNode(KeywordId Id, string Name, string FullPath, int Count, IReadOnlyList<KeywordNode> Children);

/// <summary>ORG-F-001..005. CLI: rate, flag, label, title, caption, keyword add|remove|list|rename, suggest.</summary>
public interface IOrganizeService
{
    void SetRating(IReadOnlyCollection<ItemId> items, int rating);         // 0-5
    void SetFlag(IReadOnlyCollection<ItemId> items, Flag flag);
    void SetLabel(IReadOnlyCollection<ItemId> items, ColorLabel label);
    void SetTitle(IReadOnlyCollection<ItemId> items, string? title);
    void SetCaption(IReadOnlyCollection<ItemId> items, string? caption);
    /// <summary>Adds a keyword by path ("Places > California > Borrego"), creating missing levels; returns the leaf.</summary>
    KeywordId AddKeyword(IReadOnlyCollection<ItemId> items, string keywordPath);
    void AddKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword);
    /// <summary>Removes the user's assignment (trip-sourced copies are removed through the trip).</summary>
    void RemoveKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword);
    /// <summary>The records of these items (metadata and keyword panels).</summary>
    IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> items);
    /// <summary>The union of the items' keywords (de-duplicated over sources); ItemCount = how many of THESE items have it.</summary>
    IReadOnlyList<KeywordInfo> KeywordsOf(IReadOnlyCollection<ItemId> items);
    IReadOnlyList<KeywordNode> KeywordTree();
    KeywordId? FindKeyword(string keywordPath);
    void RenameKeyword(KeywordId keyword, string name);
    void DeleteKeyword(KeywordId keyword);
    /// <summary>Suggestions for the selection (ORG-F-005): keywords on items in the same trip and folder,
    /// by frequency, then the most recently used; excluding ones every selected item already has.</summary>
    IReadOnlyList<KeywordInfo> Suggest(IReadOnlyCollection<ItemId> items, int count = 10);
}

/// <summary>MOM-F-001..005. CLI: moment add|edit|delete.</summary>
public interface IMomentService
{
    /// <summary>Validates per SDD 4.12 (ArgumentException with the reason).</summary>
    MomentId Add(ClipId clip, TimeSpan start, TimeSpan end);
    void Edit(MomentId moment, TimeSpan start, TimeSpan end);
    void Delete(MomentId moment);
    IReadOnlyList<Moment> MomentsOf(ClipId clip);
    Moment? Get(MomentId moment);
}

public sealed record TripProposalReport(int Proposed, int ClipsConsidered, int ClipsSkippedMtimeOnly);

/// <summary>TRIP-F-001..005 (owner: Dale). Any user change makes a trip Accepted. CLI: trips propose|list|accept|
/// rename|merge|split|dismiss|create.</summary>
public interface ITripService
{
    TripProposalReport Propose();
    IReadOnlyList<TripSummary> List(TripStatus? status = null);
    Trip? Get(TripId trip);
    void Accept(TripId trip);
    void Rename(TripId trip, string name);
    TripId Merge(IReadOnlyCollection<TripId> trips, string? name = null);
    /// <summary>Splits at a local time: clips captured at or after it go to a new trip. Returns the new trip.</summary>
    TripId Split(TripId trip, DateTime atLocal);
    void Dismiss(TripId trip);
    TripId Create(string name, IReadOnlyCollection<ClipId> clips);
    void AddClips(TripId trip, IReadOnlyCollection<ClipId> clips);
    void RemoveClips(TripId trip, IReadOnlyCollection<ClipId> clips);
    /// <summary>New clips inside an accepted trip's dates that aren't in it ("N new clips may belong here").</summary>
    IReadOnlyList<ClipId> CandidatesFor(TripId trip);
    /// <summary>TRIP-F-003: copies the keyword to every clip of the trip (source trip:&lt;id&gt;).</summary>
    KeywordId AddKeyword(TripId trip, string keywordPath);
    /// <summary>Removes only the trip-sourced copies.</summary>
    void RemoveKeyword(TripId trip, KeywordId keyword);
}

/// <summary>COL-F-002..004. CLI: collection create|add|remove|smart.</summary>
public interface ICollectionService
{
    CollectionId Create(string name);
    CollectionId CreateSmart(string name, SmartRule rule);
    void Rename(CollectionId collection, string name);
    void SetRule(CollectionId collection, SmartRule rule);
    void Delete(CollectionId collection);
    void Add(CollectionId collection, IReadOnlyCollection<ItemId> items);
    void Remove(CollectionId collection, IReadOnlyCollection<ItemId> items);
    IReadOnlyList<CollectionSummary> List();
    Collection? Get(CollectionId collection);
    /// <summary>Parses and validates a rule (CLI --rule file or inline JSON).</summary>
    SmartRule ParseRule(string json);
    string FormatRule(SmartRule rule);
}

/// <summary>BRW-F-007, FIND-F-001..003. CLI: list, search.</summary>
public interface ISearchService
{
    QueryPage Query(ItemQuery query);
    /// <summary>Every matching item id (batch actions, CLI selectors --trip/--folder/--collection/--search).</summary>
    IReadOnlyList<ItemId> Ids(Scope scope, ItemFilter filter);
    /// <summary>How many items a (not yet saved) smart rule matches: the smart-collection editor's live count.
    /// ArgumentException for an invalid rule.</summary>
    int CountMatches(SmartRule rule);
}

/// <summary>COL-F-001, DATE-F-001/002. CLI: dates, timeline.</summary>
public interface INavigationService
{
    FolderNode FolderTree();
    IReadOnlyList<DateNode> DateTree();
    IReadOnlyList<DayCount> Timeline();
}

/// <summary>XMP-F-002. CLI: export.</summary>
public interface IExportService
{
    /// <summary>One JSON document of the whole catalog's records (clips, moments, trips, keywords, collections).</summary>
    void ExportJson(Stream output);
    /// <summary>Writes the export to a .json path. Refuses an existing file unless <paramref name="overwrite"/>
    /// (the user confirmed; CLI --yes), and refuses any path in a folder holding catalogued clips.</summary>
    void ExportJson(string path, bool overwrite = false);
}

/// <summary>An XMP batch's outcome: how many sidecars were written/read, and every clip that failed with why
/// (a sidecar locked by another program, an existing sidecar that isn't valid XMP, ...). The CLI exits 4
/// (partial) when Errors is non-empty.</summary>
public sealed record XmpReport(int Done, IReadOnlyList<ImportError> Errors);

/// <summary>XMP-F-001 (owner: Dale). CLI: xmp write|read.</summary>
public interface IXmpService
{
    /// <summary>Writes (merges) each clip's sidecar. Failures are reported per clip, never thrown.</summary>
    Task<XmpReport> WriteAsync(IReadOnlyCollection<ClipId> clips, CancellationToken cancellationToken);
    /// <summary>Explicit "Read metadata from files" for known clips. A clip with no sidecar is neither done nor an error.</summary>
    Task<XmpReport> ReadAsync(IReadOnlyCollection<ClipId> clips, CancellationToken cancellationToken);
    /// <summary>Called by the importer for a NEW clip: applies its sidecar if present (SDD 4.11).</summary>
    void ApplyOnImport(ClipId clip);
}

/// <summary>The current selection (SDD 4.12): items, with one primary (a moment can be it). Panels show mixed
/// values for several items; edits apply to all.</summary>
public interface ISelectionService
{
    IReadOnlyList<ItemId> Items { get; }
    ItemId? Primary { get; }
    void Set(IReadOnlyList<ItemId> items, ItemId? primary = null);
    void Clear();
    event Action? Changed;
}
