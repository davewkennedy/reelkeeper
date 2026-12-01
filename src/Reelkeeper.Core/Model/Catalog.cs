namespace Reelkeeper.Core.Model;

/// <summary>An open catalog: a folder holding catalog.reelkeeper and previews/ (SDD 4.1).</summary>
public sealed record CatalogInfo(string Folder, string DatabasePath, string PreviewsFolder, int SchemaVersion, bool ReadOnly)
{
    public const string DatabaseFileName = "catalog.reelkeeper";
    /// <summary>The file name before the rename to Reelkeeper (2026-12-01). A folder that holds only this file
    /// still opens: the catalog is used where it is, never renamed.</summary>
    public const string LegacyDatabaseFileName = "catalog.darkroom";
    public const string LegacyExtension = ".darkroom";
    public const string PreviewsFolderName = "previews";
    public const string LockFileName = "catalog.lock";
    public const string BackupsFolderName = "backups";
}

/// <summary>The catalog is open for writing elsewhere (single writer, SDD 4.13). CLI exit 5.</summary>
public sealed class CatalogLockedException(string folder) : Exception($"The catalog is open elsewhere: {folder}");

/// <summary>The catalog was made by a newer Reelkeeper (user_version too high): refused.</summary>
public sealed class CatalogTooNewException(int version, int known)
    : Exception($"This catalog needs a newer Reelkeeper (schema {version}, this build knows {known}).");

/// <summary>Catalogs on network shares are refused (SDD 4.13).</summary>
public sealed class CatalogLocationException(string message) : Exception(message);

/// <summary>A write was attempted on a catalog opened read-only.</summary>
public sealed class CatalogReadOnlyException() : Exception("The catalog is open read-only.");

/// <summary>What changed in a committed write, so views can refresh (raised by ICatalogEvents).</summary>
[Flags]
public enum ChangeKind
{
    None = 0,
    Clips = 1,          // added, removed, missing state, capture time, poster
    Items = 2,          // rating, flag, label, title, caption
    Keywords = 4,       // keyword tree or assignments
    Moments = 8,
    Trips = 16,
    Collections = 32,
    Previews = 64,
    Catalog = 128,      // a different catalog is open
}

public sealed record CatalogChange(ChangeKind What, IReadOnlyCollection<ItemId> Items)
{
    public static CatalogChange Of(ChangeKind what, IReadOnlyCollection<ItemId>? items = null) => new(what, items ?? []);
}

/// <summary>Import progress (CAT-F-007). FilesTotal is null while the folder is still being scanned.</summary>
public sealed record ImportProgress(int FilesSeen, int? FilesTotal, string? Current, int Added, int Skipped, int Errors);

/// <summary>A file the import couldn't take (CAT-F-005): reported at the end, never thrown.</summary>
public sealed record ImportError(string Path, string Reason);

public sealed record ImportReport
{
    public required string Folder { get; init; }
    public int Added { get; init; }
    public int Updated { get; init; }      // known location whose size or mtime changed (CAT-F-009)
    public IReadOnlyList<RelinkOffer> Relinks { get; init; } = [];   // known fingerprint at a new path, old one Missing/Offline
    public int Relinked { get; init; }                                // relinks applied (AcceptRelinks)
    /// <summary>Second copies: a known fingerprint whose clip is still present (Peggy, 05d48a2): not added (default skip).</summary>
    public IReadOnlyList<RelinkOffer> Duplicates { get; init; } = [];
    /// <summary>Same location, a different recording (new fingerprint and capture time or duration): added as a NEW clip;
    /// the old clip became Missing with its records kept.</summary>
    public int Replaced { get; init; }
    public int Unchanged { get; init; }    // known path, same size and mtime (CAT-F-004)
    public int NotVideo { get; init; }     // skipped by extension
    public IReadOnlyList<ImportError> Errors { get; init; } = [];
    public IReadOnlyList<ClipId> AddedClips { get; init; } = [];
    public bool Cancelled { get; init; }
    /// <summary>The trip proposal run after the import (TRIP-F-001), or null if it didn't run.</summary>
    public Services.TripProposalReport? Trips { get; init; }
    /// <summary>Why the trip proposal failed, if it did (the import itself still succeeded).</summary>
    public string? TripError { get; init; }
}

/// <summary>A new file whose fingerprint matches a known clip (SDD 4.13): offered as a relink, default yes.</summary>
public sealed record RelinkOffer(ClipId Clip, string OldPath, string NewPath);

/// <summary>A file seen by IFileSystem.</summary>
public sealed record FileEntry(string Path, long Size, DateTime LastWriteUtc)
{
    /// <summary>Same size and modified time as recorded. The catalog keeps times to the millisecond while NTFS has
    /// 100 ns ticks, so times compare at millisecond precision (Bobby's repro: an exact == never matched).</summary>
    public bool Matches(long size, DateTime recordedUtc)
        => Size == size && Math.Abs((LastWriteUtc - recordedUtc).Ticks) < TimeSpan.TicksPerMillisecond;
}
