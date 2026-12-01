using System.Collections.Concurrent;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Testing;

/// <summary>A settable clock (UTC) with a fixed local offset.</summary>
public sealed class FakeClock(DateTime utcNow, TimeSpan? localOffset = null) : IClock
{
    public DateTime UtcNow { get; set; } = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
    public TimeSpan Offset { get; set; } = localOffset ?? TimeSpan.Zero;
    public TimeSpan LocalOffsetAt(DateTime utc) => Offset;
    public void Advance(TimeSpan by) => UtcNow += by;
}

/// <summary>
/// An in-memory file system. Video "files" are byte arrays; WriteSidecar only accepts .xmp/.json, and the
/// fake records every write so tests can assert no video was ever written (CAT-F-003).
/// Volume ids: a path "X:\..." is on volume "VOL-X" unless remapped with MountVolume.
/// </summary>
public sealed class FakeFileSystem : IFileSystem
{
    private readonly ConcurrentDictionary<string, (byte[] Data, DateTime Mtime)> files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> volumeRoots = new(StringComparer.OrdinalIgnoreCase);   // id -> "X:\"
    public List<string> Writes { get; } = [];

    public void AddFile(string path, byte[] data, DateTime? mtimeUtc = null)
        => files[Normalize(path)] = (data, mtimeUtc ?? new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    public void AddFile(string path, int size, DateTime? mtimeUtc = null) => AddFile(path, new byte[size], mtimeUtc);
    public bool RemoveFile(string path) => files.TryRemove(Normalize(path), out _);
    public void MountVolume(string volumeId, string? root) { if (root is null) volumeRoots.Remove(volumeId); else volumeRoots[volumeId] = root; }

    public IEnumerable<FileEntry> EnumerateFiles(string root, Action<string, string>? onError = null)
    {
        var prefix = Normalize(root).TrimEnd('\\') + "\\";
        foreach (var (path, f) in files.ToArray())
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                yield return new FileEntry(path, f.Data.Length, f.Mtime);
    }

    public FileEntry? GetFile(string path)
        => files.TryGetValue(Normalize(path), out var f) ? new FileEntry(Normalize(path), f.Data.Length, f.Mtime) : null;
    public bool FileExists(string path) => files.ContainsKey(Normalize(path));
    public bool DirectoryExists(string path)
    {
        var prefix = Normalize(path).TrimEnd('\\') + "\\";
        return files.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }
    public Stream OpenRead(string path) => new MemoryStream(files[Normalize(path)].Data, writable: false);
    public string? ReadAllTextIfExists(string path)
        => files.TryGetValue(Normalize(path), out var f) ? System.Text.Encoding.UTF8.GetString(f.Data) : null;

    public void WriteSidecar(string path, string text)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".xmp" or ".json")) throw new InvalidOperationException($"refused write to {path}: only .xmp/.json");
        Writes.Add(Normalize(path));
        files[Normalize(path)] = (System.Text.Encoding.UTF8.GetBytes(text), DateTime.UtcNow);
    }

    public string Normalize(string path) => path.Replace('/', '\\').ToLowerInvariant();

    public FileLocation Locate(string path)
    {
        var p = Normalize(path);
        var letter = p.Length >= 2 && p[1] == ':' ? char.ToUpperInvariant(p[0]) : '?';
        var root = $"{char.ToLowerInvariant(letter)}:\\";
        var id = volumeRoots.FirstOrDefault(kv => string.Equals(kv.Value, root, StringComparison.OrdinalIgnoreCase)).Key
                 ?? $"VOL-{letter}";
        return new FileLocation(id, p.Length > 3 ? p[3..] : "", p);
    }

    public string? VolumeRoot(string volumeId)
        => volumeRoots.TryGetValue(volumeId, out var r) ? r
           : volumeId.StartsWith("VOL-", StringComparison.Ordinal) && volumeId.Length == 5 ? $"{char.ToLowerInvariant(volumeId[4])}:\\" : null;

    public bool IsNetworkPath(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);
}

/// <summary>A media probe answering from a table of paths; unknown paths fail like a broken file.</summary>
public sealed class FakeMediaProbe : IMediaProbe
{
    private readonly ConcurrentDictionary<string, ProbeResult> results = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentBag<string> Probed { get; } = [];

    public void Add(string path, MediaInfo media) => results[path.Replace('/', '\\').ToLowerInvariant()] = ProbeResult.Success(media);
    public void AddBroken(string path, string error = "Invalid data found when processing input")
        => results[path.Replace('/', '\\').ToLowerInvariant()] = ProbeResult.Failure(error);

    public Task<ProbeResult> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Probed.Add(path);
        return Task.FromResult(results.TryGetValue(path.Replace('/', '\\').ToLowerInvariant(), out var r)
            ? r : ProbeResult.Failure("not a video (fake probe: unknown path)"));
    }

    /// <summary>A typical clip: 1080p H.264, 30 fps, with an optional capture time.</summary>
    public static MediaInfo Video(TimeSpan duration, CaptureTime? captured = null, string? make = null, string? model = null,
                                  GeoPoint? gps = null)
        => new() { Duration = duration, Width = 1920, Height = 1080, Fps = 30, Codec = "h264", Captured = captured,
                   Fingerprint = $"v1:fake:{Guid.NewGuid():N}:{(long)duration.TotalMilliseconds}",
                   CameraMake = make, CameraModel = model, Location = gps };
}

/// <summary>A preview queue that records requests and does nothing (Core tests).</summary>
public sealed class FakePreviewQueue : IPreviewQueue
{
    public List<PreviewRequest> Requests { get; } = [];
    public List<ClipId> Prioritized { get; } = [];
    public void Enqueue(PreviewRequest request) => Requests.Add(request);
    public void Prioritize(IEnumerable<ClipId> clips) => Prioritized.AddRange(clips);
    public int Pending => 0;
    public Task WhenIdleAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}
