// IPlayer over LibVLCSharp (SDD 3, 4.12). The video surface is a native
// child window (LibVLCSharp.Avalonia VideoView bound to MediaPlayer), so
// nothing is drawn over it. No network: lua, metadata fetching, stats and
// service discovery are off (NF-N-001). Owner: John Redcorn.
using LibVLCSharp.Shared;

namespace Reelkeeper.App.Viewer.Player;

public sealed class LibVlcPlayer : IPlayer
{
    /// <summary>The LibVLC options (NF-N-001); the no-network test checks playback with these.</summary>
    public static readonly string[] Options =
    [
        "--no-lua",                         // no Lua scripts (they can fetch art, playlists)
        "--no-metadata-network-access",     // no art/metadata fetchers
        "--no-stats",
        "--no-video-title-show",            // no file name drawn over the video
        "--no-snapshot-preview",
        "--no-osd",
    ];

    /// <summary>Tests: the LibVLC folder to load instead of &lt;app&gt;\libvlc\win-x64 (e.g. the trimmed, shipped plugin set).
    /// Set before the first player: LibVLC initializes once per process.</summary>
    public static string? LibVlcDirectory { get; set; }

    /// <summary>LibVLC's decoder: "d3d11va" (hardware; Hank's decision 2026-11-25) or "none" (software).
    /// Measured (tools/viewer-cpucheck, i7-9700K): software takes 1-3.3 cores on 4K HEVC and drops below real
    /// time; d3d11va under 0.1. d3d11va crashed ~3 runs in 20 only with the dummy video output (the headless
    /// test), 0 with a real window. Not "dxva2": it can't attach to the Direct3D11 output and silently falls back
    /// to software. REELKEEPER_HWDEC overrides it (support: "none"). Set before Load.</summary>
    public static string HardwareDecoder { get; set; } =
        Environment.GetEnvironmentVariable("REELKEEPER_HWDEC") is { Length: > 0 } h ? h : "d3d11va";

    static readonly object InitLock = new();
    static bool _initialized;

    readonly LibVLC _vlc;
    LibVLCSharp.Shared.Media? _media;
    PlayerClock _clock = new(30, 0);
    bool _seekedSinceStep;
    bool _steppedSincePlay;
    int _volume = 80;

    public LibVlcPlayer() : this([]) { }

    /// <summary>Extra LibVLC options appended after <see cref="Options"/> (tests: "--vout=dummy", "--aout=dummy").</summary>
    public LibVlcPlayer(params string[] extraOptions)
    {
        lock (InitLock)
        {
            if (!_initialized) { LibVLCSharp.Shared.Core.Initialize(LibVlcDirectory ?? ReelkeeperLibVlcDirectory()); _initialized = true; }
        }
        _vlc = new LibVLC([.. Options, .. extraOptions]);
        // A dummy video output (headless tests) never gets a window, so it must not wait for one.
        _needsSurface = !extraOptions.Any(o => o.StartsWith("--vout=dummy", StringComparison.Ordinal));
        // EnableHardwareDecoding is left alone: LibVLCSharp turns it into a per-media ":avcodec-hw=d3d11va" or,
        // when set false, ":avcodec-hw=none", which overrides any global option. Load sets the option itself.
        MediaPlayer = new MediaPlayer(_vlc);
        MediaPlayer.TimeChanged += (_, e) => _clock.OnPlayerTime(e.Time);
        MediaPlayer.EndReached += (_, _) => { _clock.Pause(); _clock.Seek(long.MaxValue); EndReached?.Invoke(); };
        MediaPlayer.EncounteredError += (_, _) => Failed?.Invoke("The file could not be played.");
        // LibVLC must not be called from its own event threads: hop to the thread pool.
        MediaPlayer.Playing += (_, _) =>
        {
            if (_seekWhenPlaying >= 0)   // a seek made while waiting for the surface
            {
                var at = _seekWhenPlaying;
                _seekWhenPlaying = -1;
                ThreadPool.QueueUserWorkItem(_ => MediaPlayer.Time = at);
            }
            if (!_pauseWhenPlaying) return;
            _pauseWhenPlaying = false;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                if (!_clock.IsPlaying) MediaPlayer.SetPause(true);
                MediaPlayer.Volume = _volume;
            });
        };
    }

    volatile bool _pauseWhenPlaying;

    // The video surface (DAVID 2026-12-01: clips opened in a separate "VLC (Direct3D11 output)" window
    // that would not close). LibVLC opens its OWN window when Play is called before the VideoView has
    // given MediaPlayer its window handle, which is what happened when a clip opened in the same moment
    // the viewer appeared. So Load starts playback only once MediaPlayer.Hwnd is set; until then the
    // clock alone follows play, pause, seek and step.
    readonly bool _needsSurface;
    volatile bool _awaitingSurface;
    long _seekWhenPlaying = -1;
    System.Threading.Timer? _surfaceWait;

    /// <summary>True while a loaded clip waits for the viewer's video surface (tests).</summary>
    public bool AwaitingSurface => _awaitingSurface;

    void StartWhenSurfaceReady()
    {
        _surfaceWait?.Dispose();
        _surfaceWait = new System.Threading.Timer(_ =>
        {
            if (!_awaitingSurface) { _surfaceWait?.Dispose(); return; }
            if (MediaPlayer.Hwnd == IntPtr.Zero) return;
            _awaitingSurface = false;
            _surfaceWait?.Dispose();
            if (_clock.Now != _startMs) _seekWhenPlaying = _clock.Now;
            MediaPlayer.Play();
        }, null, 0, 15);
    }

    long _startMs;

    /// <summary>The LibVLC player that the ViewerView's VideoView binds to.</summary>
    public MediaPlayer MediaPlayer { get; }

    public bool IsLoaded => _media is not null;
    public bool IsPlaying => _clock.IsPlaying;
    public TimeSpan Duration => TimeSpan.FromMilliseconds(_clock.DurationMs);
    public double Fps => _clock.Fps;
    /// <summary>While playing, LibVLC shows each frame a little after its time (measured with
    /// tools/viewer-framecheck: ~1 frame, ~25-40 ms). Playing positions are moved back by this much.</summary>
    public static int PlayingLeadMs { get; set; } = 30;

    /// <summary>The position for marks and the readout. Paused: the clock (seek target + steps), exact.
    /// Playing: the clock minus <see cref="PlayingLeadMs"/>, snapped to the start of its frame, which is
    /// the frame on screen.</summary>
    public TimeSpan Position => TimeSpan.FromMilliseconds(
        _clock.IsPlaying ? _clock.SnapToFrame(_clock.Now - PlayingLeadMs) : _clock.Now);

    public int Volume
    {
        get => _volume;
        set { _volume = Math.Clamp(value, 0, 100); MediaPlayer.Volume = _volume; }
    }

    public event Action? EndReached;
    public event Action<string>? Failed;

    public void Load(string path, TimeSpan duration, double fps, TimeSpan start)
    {
        Unload();
        _clock = new PlayerClock(fps, (long)duration.TotalMilliseconds);
        // Read-only by nature (LibVLC never writes the input); FromPath, so no URL parsing.
        _media = new LibVLCSharp.Shared.Media(_vlc, path, FromType.FromPath);
        // Open at the requested frame by playing and pausing on Playing. NOT :start-paused: measured
        // 2026-11-24 (tools/records, MOM-F-001), a media opened with :start-paused ignores NextFrame.
        _media.AddOption($":start-time={start.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        _media.AddOption($":avcodec-hw={HardwareDecoder}");   // the decoder (see HardwareDecoder)
        _pauseWhenPlaying = true;
        MediaPlayer.Media = _media;
        MediaPlayer.Volume = 0;              // silent until we know whether to keep playing
        _clock.Seek((long)start.TotalMilliseconds);
        _startMs = _clock.Now;
        if (_needsSurface && MediaPlayer.Hwnd == IntPtr.Zero) { _awaitingSurface = true; StartWhenSurfaceReady(); }
        else MediaPlayer.Play();
        _seekedSinceStep = true;
    }

    public void Unload()
    {
        if (_media is null) return;
        _awaitingSurface = false;
        _seekWhenPlaying = -1;
        MediaPlayer.Stop();
        MediaPlayer.Media = null;
        _media.Dispose();
        _media = null;
    }

    public void Play()
    {
        if (_media is null) return;
        if (_clock.Now >= _clock.DurationMs) Seek(TimeSpan.Zero);   // play again from the start at the end
        if (_awaitingSurface) { _clock.Play(); return; }
        if (MediaPlayer.State is VLCState.Ended or VLCState.Stopped) MediaPlayer.Play();
        MediaPlayer.SetPause(false);
        // Measured (MOM-F-001 frame check): resuming after a paused seek/step, LibVLC 3 jumps the picture
        // ~1.3 s ahead of where it was paused. Seeking to our position on resume keeps picture and clock together.
        if (_seekedSinceStep || _steppedSincePlay) MediaPlayer.Time = _clock.Now;
        _steppedSincePlay = false;
        _clock.Play();
    }

    public void Pause()
    {
        if (_media is null) return;
        _clock.Pause();
        if (_awaitingSurface) return;
        MediaPlayer.SetPause(true);
    }

    public void Seek(TimeSpan at)
    {
        if (_media is null) return;
        _clock.Seek((long)at.TotalMilliseconds);
        if (_awaitingSurface) return;
        if (MediaPlayer.State is VLCState.Ended or VLCState.Stopped)
        {
            MediaPlayer.Play();
            MediaPlayer.SetPause(!_clock.IsPlaying);
        }
        MediaPlayer.Time = _clock.Now;
        _seekedSinceStep = true;
    }

    public void StepFrame(int direction)
    {
        if (_media is null || direction == 0) return;
        if (_clock.IsPlaying) Pause();
        if (_awaitingSurface) { _clock.Step(direction > 0 ? 1 : -1); return; }
        if (direction > 0)
        {
            // Probe (SDD 4.12): the first NextFrame after a seek doesn't advance; send one extra.
            if (_seekedSinceStep) MediaPlayer.NextFrame();
            MediaPlayer.NextFrame();
            _seekedSinceStep = false;
            _steppedSincePlay = true;
            _clock.Step(1);
        }
        else
        {
            _clock.Step(-1);
            MediaPlayer.Time = _clock.Now;   // approximate (decodes from the previous keyframe)
            _seekedSinceStep = true;
        }
    }

    public void Dispose()
    {
        Unload();
        _surfaceWait?.Dispose();
        MediaPlayer.Dispose();
        _vlc.Dispose();
    }

    /// <summary>libvlc\win-x64 next to the app (where VideoLAN.LibVLC.Windows and the installer put it),
    /// or null for LibVLCSharp's default search.</summary>
    static string? ReelkeeperLibVlcDirectory()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "libvlc", "win-x64");
        return Directory.Exists(dir) ? dir : null;
    }
}
