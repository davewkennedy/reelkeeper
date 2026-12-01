using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Abstractions;

/// <summary>
/// One open catalog's storage (SDD 4.1, 5). Implemented by Reelkeeper.Catalog over SQLite;
/// a future server host implements it over its own database (ARCH-N-002).
///
/// Transactions: every method is atomic on its own. For a multi-step change, open
/// <see cref="Begin"/> and every call on this store joins it until Commit (or rollback on
/// Dispose without Commit) — NF-N-002. Not thread-safe: one writer; services serialize.
/// Methods taking several items apply to all of them in one statement or transaction.
/// </summary>
public interface ICatalogStore : IDisposable
{
    CatalogInfo Info { get; }

    /// <summary>Starts a transaction that every call joins until Commit; nested calls join the outer one.</summary>
    IStoreTransaction Begin();

    /// <summary>Copies the database with SQLite's online backup API to <paramref name="destinationPath"/> (SDD 4.13).</summary>
    void Backup(string destinationPath);

    // ---- clips (CAT, META) ----
    ClipId AddClip(NewClip clip);                                  // also creates its item row
    Clip? GetClip(ClipId id);
    Clip? FindClip(string volumeId, string relativePath);          // identity (CAT-F-004)
    IReadOnlyList<Clip> FindClipsByFingerprint(string fingerprint); // relink candidates (CAT-F-010)
    IReadOnlyList<Clip> GetClips(IReadOnlyCollection<ClipId> ids);
    IEnumerable<Clip> AllClips();
    int ClipCount();
    /// <summary>A changed file at the same location (CAT-F-009): new size/mtime/fingerprint and media; every user
    /// record is kept, a User capture time survives, moments beyond the new duration are flagged OutOfRange.</summary>
    void UpdateClipFile(ClipId id, long fileSize, DateTime fileModifiedUtc, string fingerprint, MediaInfo media);
    /// <summary>Moves a clip to a new location (relink / locate folder), records kept.</summary>
    void Relink(ClipId id, FileLocation location, string folder);
    void SetCaptureTime(IReadOnlyCollection<ClipId> ids, Func<Clip, CaptureTime> captured);   // fix or shift (META-F-003/005)
    void SetPosterTime(ClipId id, TimeSpan? poster);
    void SetStatus(IReadOnlyCollection<ClipId> ids, ClipStatus status);
    /// <summary>Remove from catalog (CAT-F-008): the clips, their moments, item rows, keywords, trip memberships
    /// and collection entries, in one transaction. Files on disk are never touched.</summary>
    void RemoveClips(IReadOnlyCollection<ClipId> ids);

    // ---- moments (MOM) ----
    MomentId AddMoment(ClipId clip, TimeSpan start, TimeSpan end);  // also creates its item row
    Moment? GetMoment(MomentId id);
    IReadOnlyList<Moment> MomentsOf(ClipId clip);
    void UpdateMoment(MomentId id, TimeSpan start, TimeSpan end);
    /// <summary>Removes the moment, its item row, keywords and collection memberships (SDD 4.12).</summary>
    void DeleteMoment(MomentId id);

    // ---- items (ORG) ----
    ItemRecord? GetItem(ItemId id);
    IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> ids);
    ItemId ItemOfClip(ClipId clip);
    ItemId ItemOfMoment(MomentId moment);
    void SetRating(IReadOnlyCollection<ItemId> items, int rating);
    void SetFlag(IReadOnlyCollection<ItemId> items, Flag flag);
    void SetLabel(IReadOnlyCollection<ItemId> items, ColorLabel label);
    void SetTitle(IReadOnlyCollection<ItemId> items, string? title);
    void SetCaption(IReadOnlyCollection<ItemId> items, string? caption);

    // ---- keywords (ORG-F-003/005) ----
    KeywordId GetOrCreateKeyword(KeywordId? parent, string name);
    Keyword? GetKeyword(KeywordId id);
    IReadOnlyList<Keyword> AllKeywords();
    void RenameKeyword(KeywordId id, string name);
    /// <summary>Deletes the keyword, its descendants and their assignments.</summary>
    void DeleteKeyword(KeywordId id);
    /// <summary>Assigns with a source (SDD 4.13: 'user' or 'trip:&lt;id&gt;'); an existing assignment from another source stays.</summary>
    void AddKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword, KeywordSource source);
    /// <summary>Removes only the assignments from <paramref name="source"/> (null: every source).</summary>
    void RemoveKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword, KeywordSource? source);
    /// <summary>Keyword use counts over the given items (for suggestions).</summary>
    IReadOnlyDictionary<KeywordId, int> KeywordCounts(IReadOnlyCollection<ItemId> items);
    /// <summary>Most recently assigned keywords, newest first.</summary>
    IReadOnlyList<KeywordId> RecentKeywords(int count);

    // ---- trips (TRIP) ----
    TripId AddTrip(string name, TripStatus status, IReadOnlyCollection<ClipId> clips);
    Trip? GetTrip(TripId id);
    IReadOnlyList<TripSummary> Trips(TripStatus? status = null);
    void UpdateTrip(TripId id, string name, TripStatus status);
    void SetTripClips(TripId id, IReadOnlyCollection<ClipId> clips);   // start/end recomputed
    void DeleteTrip(TripId id);
    /// <summary>Re-sources trip keyword copies from one trip to another (trip merge): 'trip:from' becomes 'trip:to'.</summary>
    void RetagKeywordSource(TripId from, TripId to);
    /// <summary>The clip's non-dismissed trip, if any (at most one, SDD 4.11).</summary>
    TripId? TripOfClip(ClipId clip);

    // ---- collections (COL) ----
    CollectionId AddCollection(string name, CollectionKind kind, SmartRule? rule);
    Collection? GetCollection(CollectionId id);
    IReadOnlyList<CollectionSummary> Collections();
    void UpdateCollection(CollectionId id, string name, SmartRule? rule);
    void DeleteCollection(CollectionId id);
    void AddToCollection(CollectionId id, IReadOnlyCollection<ItemId> items);
    void RemoveFromCollection(CollectionId id, IReadOnlyCollection<ItemId> items);

    // ---- queries (BRW, FIND, COL, DATE) ----
    QueryPage Query(ItemQuery query);
    IReadOnlyList<ItemId> QueryIds(Scope scope, ItemFilter filter);    // every match, for batch actions
    /// <summary>How many items a smart rule matches now (the editor's live count). ArgumentException for an invalid rule.</summary>
    int CountRule(SmartRule rule);
    FolderNode FolderTree();
    IReadOnlyList<DateNode> DateTree();
    IReadOnlyList<DayCount> Timeline();
}

/// <summary>A store transaction: Commit, or Dispose to roll back.</summary>
public interface IStoreTransaction : IDisposable
{
    void Commit();
}

/// <summary>What the importer writes for a new clip.</summary>
public sealed record NewClip
{
    public required FileLocation Location { get; init; }
    public required string Folder { get; init; }
    public required long FileSize { get; init; }
    public required DateTime FileModifiedUtc { get; init; }
    public required string Fingerprint { get; init; }
    public required CaptureTime Captured { get; init; }
    public required MediaInfo Media { get; init; }
    public required DateTime ImportedAtUtc { get; init; }
}

/// <summary>Creates and opens catalogs (CAT-F-001, SDD 4.13).</summary>
public interface ICatalogFactory
{
    /// <summary>Creates a new catalog in <paramref name="folder"/> (catalog.reelkeeper + previews/). Fails if one
    /// exists; refuses network shares (<see cref="CatalogLocationException"/>).</summary>
    ICatalogStore Create(string folder);
    /// <summary>Opens the catalog in <paramref name="folderOrFile"/> (a folder or its catalog.reelkeeper). Takes catalog.lock;
    /// if another process holds it: read-only when <paramref name="readOnlyIfLocked"/>, else
    /// <see cref="CatalogLockedException"/>. Backs up before a schema migration; refuses a newer schema
    /// (<see cref="CatalogTooNewException"/>) and network shares.</summary>
    ICatalogStore Open(string folderOrFile, bool readOnlyIfLocked = true);
    bool Exists(string folderOrFile);
    /// <summary>A warning for synced folders (OneDrive, Dropbox, Google Drive, iCloud), else null.</summary>
    string? LocationWarning(string folder);
}
