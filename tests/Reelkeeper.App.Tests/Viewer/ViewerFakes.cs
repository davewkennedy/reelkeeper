// Fakes for the viewer tests (SDD 4.12: FakePlayer for headless tests).
// Owner: John Redcorn.
using Reelkeeper.App.Services;
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Tests.Viewer;

/// <summary>An IPlayer with a PlayerClock on a manual time source; records what it was asked.</summary>
public sealed class FakePlayer : IPlayer
{
    long _now;
    PlayerClock _clock;
    public FakePlayer() => _clock = new PlayerClock(30, 0, () => _now);
    public List<string> Calls { get; } = [];
    public string? LoadedPath { get; private set; }

    /// <summary>Advances the fake wall clock (playback moves while playing).</summary>
    public void Advance(TimeSpan by) => _now += (long)by.TotalMilliseconds;
    public void RaiseEnd() { _clock.Pause(); _clock.Seek(long.MaxValue); EndReached?.Invoke(); }
    public void RaiseFailed(string why) => Failed?.Invoke(why);

    public void Load(string path, TimeSpan duration, double fps, TimeSpan start)
    {
        _clock = new PlayerClock(fps, (long)duration.TotalMilliseconds, () => _now);
        _clock.Seek((long)start.TotalMilliseconds);
        LoadedPath = path;
        Calls.Add($"load {start.TotalMilliseconds}");
    }
    public void Unload() { LoadedPath = null; Calls.Add("unload"); }
    public void Play() { _clock.Play(); Calls.Add("play"); }
    public void Pause() { _clock.Pause(); Calls.Add("pause"); }
    public void Seek(TimeSpan at) { _clock.Seek((long)at.TotalMilliseconds); Calls.Add($"seek {at.TotalMilliseconds}"); }
    public void StepFrame(int direction) { _clock.Step(direction); Calls.Add($"step {direction}"); }
    public int Volume { get; set; } = 80;
    public bool IsLoaded => LoadedPath is not null;
    public bool IsPlaying => _clock.IsPlaying;
    public TimeSpan Duration => TimeSpan.FromMilliseconds(_clock.DurationMs);
    public double Fps => _clock.Fps;
    public TimeSpan Position => TimeSpan.FromMilliseconds(_clock.Now);
    public event Action? EndReached;
    public event Action<string>? Failed;
    public void Dispose() { }
}

/// <summary>Clips and moments in memory (IClipService + IMomentService), with Moment.Validate.</summary>
public sealed class FakeClipsAndMoments : IClipService, IMomentService
{
    readonly Dictionary<ClipId, Clip> _clips = [];
    readonly Dictionary<MomentId, Moment> _moments = [];
    long _next = 1000;
    public List<(ClipId, TimeSpan?)> Posters { get; } = [];

    public Clip AddClip(string path, TimeSpan duration, double fps = 30, ClipStatus status = ClipStatus.Ok)
    {
        var id = new ClipId(++_next);
        var clip = new Clip
        {
            Id = id, ItemId = new ItemId(id.Value + 50000),
            Location = new FileLocation("vol", path, path), Folder = Path.GetDirectoryName(path) ?? "",
            FileSize = 1, FileModifiedUtc = DateTime.UtcNow, Fingerprint = "f", Status = status,
            Captured = CaptureTime.FromLocal(new DateTime(2024, 7, 4, 10, 0, 0), null, CaptureSource.FileMtime),
            Duration = duration, Width = 1920, Height = 1080, Fps = fps, Codec = "h264", ImportedAtUtc = DateTime.UtcNow,
        };
        _clips[id] = clip;
        return clip;
    }

    // IClipService
    public Task<FileCheckReport> CheckFilesAsync(CancellationToken ct) => Task.FromResult(new FileCheckReport(0, 0, 0, 0));
    public int LocateFolder(string oldFolder, string newFolder) => 0;
    public void Remove(IReadOnlyCollection<ClipId> clips) { }
    public void SetCaptureTime(ClipId clip, DateTime local, int? offsetMinutes)
        => _clips[clip] = _clips[clip] with { Captured = CaptureTime.FromLocal(local, offsetMinutes, CaptureSource.User) };
    public void ShiftCaptureTime(IReadOnlyCollection<ClipId> clips, TimeSpan delta) { }
    public Task SetPosterAsync(ClipId clip, TimeSpan? at) { Posters.Add((clip, at)); return Task.CompletedTask; }
    public Clip? Get(ClipId clip) => _clips.GetValueOrDefault(clip);
    public Clip? ClipOfItem(ItemId item)
        => _clips.Values.FirstOrDefault(c => c.ItemId == item)
           ?? _moments.Values.Where(m => m.ItemId == item).Select(m => _clips[m.ClipId]).FirstOrDefault();

    // IMomentService
    public MomentId Add(ClipId clip, TimeSpan start, TimeSpan end)
    {
        if (Moment.Validate(start, end, _clips[clip].Duration) is { } why) throw new ArgumentException(why);
        var id = new MomentId(++_next);
        _moments[id] = new Moment { Id = id, ItemId = new ItemId(id.Value + 90000), ClipId = clip, Start = start, End = end, CreatedAtUtc = DateTime.UtcNow };
        return id;
    }
    public void Edit(MomentId moment, TimeSpan start, TimeSpan end)
    {
        var m = _moments[moment];
        if (Moment.Validate(start, end, _clips[m.ClipId].Duration) is { } why) throw new ArgumentException(why);
        _moments[moment] = m with { Start = start, End = end };
    }
    public void Delete(MomentId moment) => _moments.Remove(moment);
    public IReadOnlyList<Moment> MomentsOf(ClipId clip) => _moments.Values.Where(m => m.ClipId == clip).ToList();
    public Moment? Get(MomentId moment) => _moments.GetValueOrDefault(moment);
}

public sealed class FakeBrowse : IBrowseContext
{
    public IItemView Items => throw new NotSupportedException();
    public ItemId? Active { get; private set; }
    public IReadOnlyList<ItemId> Selection { get; private set; } = [];
    public void SetActive(ItemId id) { Active = id; Selection = [id]; Changed?.Invoke(this, EventArgs.Empty); }
    public void SetSelection(IEnumerable<ItemId> ids, ItemId? active) { Selection = ids.ToList(); Active = active; Changed?.Invoke(this, EventArgs.Empty); }
    public event EventHandler? Changed;
}
