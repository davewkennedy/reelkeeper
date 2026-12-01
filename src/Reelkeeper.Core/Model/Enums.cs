namespace Reelkeeper.Core.Model;

public enum ItemKind { Clip, Moment }

/// <summary>Pick / reject flag (ORG-F-001). Keys P, X, U.</summary>
public enum Flag { None = 0, Pick = 1, Reject = 2 }

/// <summary>Color label (ORG-F-001); names as Lightroom's (XMP xmp:Label). Keys 6-9 = Red..Blue.</summary>
public enum ColorLabel { None = 0, Red = 1, Yellow = 2, Green = 3, Blue = 4, Purple = 5 }

/// <summary>Where a clip's capture time came from (META-F-002, SDD 4.11), in fallback order.</summary>
public enum CaptureSource
{
    QuickTimeCreationDate,   // com.apple.quicktime.creationdate (local + offset)
    CreationTime,            // creation_time (UTC, converted; see CaptureTime.Assumed)
    FileName,                // VID_20190312_..., PXL_..., ...
    FileMtime,               // the file's modified time (last resort)
    User,                    // corrected by the user (META-F-003); survives re-import
}

/// <summary>A clip's file state (SDD 4.13). Offline = its volume isn't mounted; Missing = mounted, file gone;
/// Changed = same location, different size/mtime (re-probed, records kept). None of these removes records.</summary>
public enum ClipStatus { Ok, Missing, Offline, Changed }

/// <summary>Where a keyword assignment came from (SDD 4.13): the user, or a copy from a trip.</summary>
public readonly record struct KeywordSource(TripId? Trip)
{
    public static readonly KeywordSource User = new(null);
    public static KeywordSource FromTrip(TripId trip) => new(trip);
    public bool IsUser => Trip is null;
    /// <summary>The stored form: "user" or "trip:&lt;id&gt;".</summary>
    public override string ToString() => Trip is { } t ? $"trip:{t.Value}" : "user";
}

public enum TripStatus { Proposed, Accepted, Dismissed }

public enum CollectionKind { Manual, Smart }
