using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Abstractions;

/// <summary>Now. Inject it; never call DateTime.Now in Core (testable).</summary>
public interface IClock
{
    DateTime UtcNow { get; }
    /// <summary>The PC's UTC offset at a given UTC instant (to convert UTC-only creation_time, SDD 4.11).</summary>
    TimeSpan LocalOffsetAt(DateTime utc);
}

/// <summary>
/// The file system as Core sees it (testable). Video files are only ever read
/// (CAT-F-003): there is no write method that takes a video path; WriteSidecar
/// refuses anything but .xmp and .json.
/// </summary>
public interface IFileSystem
{
    /// <summary>Every file under <paramref name="root"/> (subfolders included), lazily; unreadable folders are reported, not thrown.</summary>
    IEnumerable<FileEntry> EnumerateFiles(string root, Action<string, string>? onError = null);
    FileEntry? GetFile(string path);
    bool FileExists(string path);
    bool DirectoryExists(string path);
    /// <summary>Opens read-only, sharing read/write/delete with others.</summary>
    Stream OpenRead(string path);
    string? ReadAllTextIfExists(string path);
    /// <summary>Writes a sidecar or export file atomically (temp + replace). Only .xmp and .json paths.</summary>
    void WriteSidecar(string path, string text);
    /// <summary>The normalized full path (SDD 4.13: case-folded, no \\?\, 8.3 expanded, links resolved).</summary>
    string Normalize(string path);
    /// <summary>The file's identity: volume id + path relative to the volume root (SDD 4.13).</summary>
    FileLocation Locate(string path);
    /// <summary>The current root of a volume ("F:\"), or null when it isn't mounted (clips Offline).</summary>
    string? VolumeRoot(string volumeId);
    /// <summary>UNC paths and mapped network drives (refused for catalogs).</summary>
    bool IsNetworkPath(string path);
}

/// <summary>Reads a file's media information (Reelkeeper.Media: ffprobe). Never throws for a bad file.</summary>
public interface IMediaProbe
{
    Task<ProbeResult> ProbeAsync(string path, CancellationToken cancellationToken);
}

/// <summary>A probe's outcome: Media, or Error for an unreadable/unsupported file (CAT-F-005).</summary>
public sealed record ProbeResult(MediaInfo? Media, string? Error)
{
    public bool Ok => Media is not null;
    public static ProbeResult Success(MediaInfo media) => new(media, null);
    public static ProbeResult Failure(string error) => new(null, error);
}

/// <summary>Makes preview images (Reelkeeper.Media: ffmpeg). 30 s timeout per process (SDD 4.11).</summary>
public interface IThumbnailer
{
    /// <summary>The poster thumbnail (320 px wide JPEG) at <paramref name="at"/>, or the first non-black frame from 10% when null.</summary>
    Task<TimeSpan> MakeThumbnailAsync(string videoPath, TimeSpan duration, TimeSpan? at, string outputPath, CancellationToken cancellationToken);
    /// <summary>A one-row skim strip of <paramref name="frames"/> frames, 160 px wide each (BRW-F-002).</summary>
    Task MakeSkimStripAsync(string videoPath, TimeSpan duration, int frames, string outputPath, CancellationToken cancellationToken);
}

/// <summary>A preview to make: a clip's thumbnail + strip, or a moment's thumbnail (frame at its start).</summary>
public sealed record PreviewRequest(ClipId Clip, string VideoPath, TimeSpan Duration, TimeSpan? Poster, MomentId? Moment = null, TimeSpan? MomentStart = null);

/// <summary>The bounded background preview queue (Reelkeeper.Media, Dale; SDD 4.3, 4.11).</summary>
public interface IPreviewQueue
{
    void Enqueue(PreviewRequest request);
    /// <summary>Moves these clips' pending work to the front (visible thumbnails first).</summary>
    void Prioritize(IEnumerable<ClipId> clips);
    int Pending { get; }
    /// <summary>Completes when the queue is empty (tests, CLI).</summary>
    Task WhenIdleAsync(CancellationToken cancellationToken = default);
}

/// <summary>Where previews are (previews/&lt;clipId&gt;.jpg, .strip.jpg; SDD 4.11).</summary>
public interface IPreviewStore
{
    /// <summary>The thumbnail file if it exists.</summary>
    string? ThumbnailPath(ClipId clip);
    /// <summary>The moment's thumbnail (frame at its start) if it exists.</summary>
    string? MomentThumbnailPath(MomentId moment);
    /// <summary>The skim strip and its frame count, if it exists.</summary>
    (string Path, int Frames)? SkimStrip(ClipId clip);
    /// <summary>Raised (on any thread) when a clip's previews are written.</summary>
    event Action<ClipId>? PreviewReady;
}
