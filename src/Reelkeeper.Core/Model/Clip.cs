namespace Reelkeeper.Core.Model;

/// <summary>
/// A capture time as the camera's LOCAL wall clock (SDD 4.11): <see cref="Local"/> has
/// <see cref="DateTimeKind.Unspecified"/>; <see cref="OffsetMinutes"/> is the UTC offset when
/// known. The date tree, timeline and trips group by the local day.
/// </summary>
public readonly record struct CaptureTime(DateTime Local, int? OffsetMinutes, CaptureSource Source, bool Assumed = false)
{
    /// <summary>The local calendar day (for the date tree and trips).</summary>
    public DateOnly Day => DateOnly.FromDateTime(Local);

    /// <summary>A capture time with its Kind forced to Unspecified (local wall clock).</summary>
    public static CaptureTime FromLocal(DateTime local, int? offsetMinutes, CaptureSource source, bool assumed = false)
        => new(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), offsetMinutes, source, assumed);
}

public readonly record struct GeoPoint(double Latitude, double Longitude);

/// <summary>What IMediaProbe reads from a file (META-F-001). Width/Height are DISPLAY dimensions after rotation.</summary>
public sealed record MediaInfo
{
    public required TimeSpan Duration { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required double Fps { get; init; }
    public required string Codec { get; init; }
    /// <summary>"v1:&lt;size&gt;:&lt;sha256 of first 4 MB || last 4 MB (whole file if &lt;= 8 MB)&gt;:&lt;duration ms&gt;" (SDD 4.13; Dale's probe).</summary>
    public required string Fingerprint { get; init; }
    /// <summary>The probe fills this from all four sources (QuickTime, creation_time, file name, file mtime);
    /// null only if the file couldn't be stat'ed.</summary>
    public CaptureTime? Captured { get; init; }
    public string? CameraMake { get; init; }
    public string? CameraModel { get; init; }
    public GeoPoint? Location { get; init; }
}

/// <summary>Where a file is (SDD 4.13): the volume id (GUID, or serial for removable drives) + the path
/// relative to the volume root, so E: coming back as F: still matches. Path is the current full path.</summary>
public sealed record FileLocation(string VolumeId, string RelativePath, string Path);

/// <summary>A clip: one video file in the catalog, referenced in place (CAT-F-003).</summary>
public sealed record Clip
{
    public required ClipId Id { get; init; }
    public required ItemId ItemId { get; init; }
    public required FileLocation Location { get; init; }   // identity: (VolumeId, RelativePath) UNIQUE
    public required string Folder { get; init; }     // its folder (COL-F-001)
    public required long FileSize { get; init; }
    public required DateTime FileModifiedUtc { get; init; }
    public required string Fingerprint { get; init; }      // size + SHA-256 of first/last 4 MB + duration (relink)
    public ClipStatus Status { get; init; }
    public required CaptureTime Captured { get; init; }
    /// <summary>The capture time the FILE says (probe or file time), never changed by a user correction: what a
    /// re-import compares to tell a different recording at a reused name (Peggy's review).</summary>
    /// Defaults to Captured.Local (right for any clip the user hasn't corrected).
    public DateTime FileCapturedLocal { get => fileCaptured ?? Captured.Local; init => fileCaptured = value; }
    private readonly DateTime? fileCaptured;
    public required TimeSpan Duration { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required double Fps { get; init; }
    public required string Codec { get; init; }
    public string? CameraMake { get; init; }
    public string? CameraModel { get; init; }
    public GeoPoint? Gps { get; init; }
    public TimeSpan? PosterTime { get; init; }       // null: the default (first non-black frame from 10%)
    public required DateTime ImportedAtUtc { get; init; }

    public string Path => Location.Path;
    public string FileName => System.IO.Path.GetFileName(Location.Path);
}

/// <summary>A moment: a span inside a clip with its own item records (MOM-F-001/002).</summary>
public sealed record Moment
{
    public required MomentId Id { get; init; }
    public required ItemId ItemId { get; init; }
    public required ClipId ClipId { get; init; }
    public required TimeSpan Start { get; init; }
    public required TimeSpan End { get; init; }
    public required DateTime CreatedAtUtc { get; init; }

    public TimeSpan Length => End - Start;
    /// <summary>True when the clip changed and this moment now falls outside it (CAT-F-009: flagged, never dropped).</summary>
    public bool OutOfRange { get; init; }

    /// <summary>Validation (SDD 4.12): 0 &lt;= start &lt; end &lt;= duration and at least 100 ms. Overlaps are allowed.</summary>
    public static string? Validate(TimeSpan start, TimeSpan end, TimeSpan clipDuration)
    {
        if (start < TimeSpan.Zero) return "start is before the clip begins";
        if (end > clipDuration) return "end is after the clip ends";
        if (end <= start) return "end must be after start";
        if (end - start < MinLength) return "a moment is at least 100 ms long";
        return null;
    }

    public static readonly TimeSpan MinLength = TimeSpan.FromMilliseconds(100);
}
