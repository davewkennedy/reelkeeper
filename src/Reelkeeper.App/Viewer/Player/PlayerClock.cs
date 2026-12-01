// PlayerClock (SDD 4.12): the viewer's own idea of the current position,
// because LibVLC 3's MediaPlayer.Time is coarse (250-500 ms updates while
// playing) and does not move on NextFrame. I/O marks use Now, never Time.
namespace Reelkeeper.App.Viewer.Player;

public sealed class PlayerClock
{
    readonly Func<long> _ticksMs;     // monotonic milliseconds (Stopwatch)
    long _anchorPos;                  // position at the anchor, ms
    long _anchorAt;                   // monotonic time of the anchor, ms
    bool _playing;

    public PlayerClock(double fps, long durationMs, Func<long>? monotonicMs = null)
    {
        Fps = fps > 0 && double.IsFinite(fps) ? fps : 30;
        DurationMs = Math.Max(0, durationMs);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        _ticksMs = monotonicMs ?? (() => sw.ElapsedMilliseconds);
    }

    public double Fps { get; }
    public long DurationMs { get; }
    public double Rate { get; private set; } = 1.0;
    public bool IsPlaying => _playing;
    public double FrameMs => 1000.0 / Fps;

    /// <summary>Current position in ms, clamped to [0, duration].</summary>
    public long Now
    {
        get
        {
            double p = _anchorPos;
            if (_playing) p += (_ticksMs() - _anchorAt) * Rate;
            return Clamp((long)Math.Round(p));
        }
    }

    public void Play() { Reanchor(Now); _playing = true; }
    public void Pause() { Reanchor(Now); _playing = false; }
    public void SetRate(double rate) { Reanchor(Now); Rate = rate > 0 ? rate : 1.0; }

    /// <summary>A seek: the target is the position, playing or paused.</summary>
    public void Seek(long ms) => Reanchor(Clamp(ms));

    /// <summary>One frame forward (NextFrame) or back (seek); paused only.</summary>
    public long Step(int frames)
    {
        _playing = false;
        // Step by frame index, not by adding ms, so rounding never accumulates.
        long index = (long)Math.Round(Now / FrameMs) + frames;
        Reanchor(Clamp((long)Math.Round(index * FrameMs)));
        return Now;
    }

    /// <summary>
    /// A report from the player (TimeChanged). While playing it re-anchors
    /// only forward of where we are, or when we have drifted more than half a
    /// second, so a stale report doesn't make the timeline jump back. While
    /// paused, reports are ignored: our seek/step position is authoritative.
    /// </summary>
    public void OnPlayerTime(long ms)
    {
        if (!_playing) return;
        long now = Now;
        if (ms > now || Math.Abs(ms - now) > 500) Reanchor(Clamp(ms));
    }

    /// <summary>Snap a position to the start of its frame.</summary>
    public long SnapToFrame(long ms) => Clamp((long)(Math.Floor(ms / FrameMs + 1e-6) * FrameMs));

    void Reanchor(long pos) { _anchorPos = pos; _anchorAt = _ticksMs(); }
    long Clamp(long ms) => Math.Clamp(ms, 0, DurationMs);
}
