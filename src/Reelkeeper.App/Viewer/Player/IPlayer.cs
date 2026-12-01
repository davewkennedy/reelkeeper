// The viewer's player (SDD 4.12). LibVlcPlayer is the real one; tests use
// FakePlayer (tests/Reelkeeper.App.Tests/Viewer). Owner: John Redcorn.
// Position comes from PlayerClock, never from MediaPlayer.Time directly.
namespace Reelkeeper.App.Viewer.Player;

public interface IPlayer : IDisposable
{
    /// <summary>Opens a file paused at <paramref name="start"/>. Duration and fps come from the catalog
    /// (the probe), so the clock works before the player reports anything.</summary>
    void Load(string path, TimeSpan duration, double fps, TimeSpan start);
    /// <summary>Stops and releases the current file.</summary>
    void Unload();

    void Play();
    void Pause();
    void Seek(TimeSpan at);
    /// <summary>+1 steps forward one frame exactly (NextFrame); -1 steps back about one frame (a seek).
    /// Either leaves the player paused.</summary>
    void StepFrame(int direction);

    /// <summary>0-100.</summary>
    int Volume { get; set; }
    bool IsLoaded { get; }
    bool IsPlaying { get; }
    TimeSpan Duration { get; }
    double Fps { get; }
    /// <summary>The current position (PlayerClock.Now).</summary>
    TimeSpan Position { get; }

    /// <summary>Raised when playback reaches the end of the file (may be raised on a player thread).</summary>
    event Action? EndReached;
    /// <summary>Raised when the file can't be played (may be raised on a player thread).</summary>
    event Action<string>? Failed;
}
