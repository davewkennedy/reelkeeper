// PlayerClock tests (SDD 4.12). Owner: John Redcorn.
using Reelkeeper.App.Viewer.Player;
namespace Reelkeeper.App.Tests.Viewer;

public class PlayerClockTests
{
    long t;
    PlayerClock Make(double fps = 30, long dur = 10_000) => new(fps, dur, () => t);

    [Fact] public void Interpolates_while_playing()
    {
        var c = Make(); c.Seek(1000); c.Play(); t += 400;
        Assert.Equal(1400, c.Now);
    }
    [Fact] public void Frozen_while_paused()
    {
        var c = Make(); c.Seek(1000); c.Play(); t += 200; c.Pause(); t += 5000;
        Assert.Equal(1200, c.Now);
    }
    [Fact] public void Stale_report_does_not_jump_back()
    {
        var c = Make(); c.Play(); t += 450; c.OnPlayerTime(152);
        Assert.Equal(450, c.Now);
    }
    [Fact] public void Newer_report_reanchors()
    {
        var c = Make(); c.Play(); t += 300; c.OnPlayerTime(352);
        Assert.Equal(352, c.Now);
    }
    [Fact] public void Big_drift_reanchors_even_backwards()
    {
        var c = Make(); c.Play(); t += 2000; c.OnPlayerTime(900);
        Assert.Equal(900, c.Now);
    }
    [Fact] public void Reports_ignored_while_paused()
    {
        var c = Make(); c.Seek(1000); c.OnPlayerTime(1250);
        Assert.Equal(1000, c.Now);
    }
    [Fact] public void Steps_by_frames_and_pauses()
    {
        var c = Make(); c.Seek(1000); c.Play();
        c.Step(1); c.Step(1);
        Assert.False(c.IsPlaying);
        Assert.Equal(1067, c.Now);
        c.Step(-1);
        Assert.Equal(1033, c.Now);
    }
    [Fact] public void Clamps_to_duration()
    {
        var c = Make(dur: 2000); c.Seek(1900); c.Play(); t += 5000;
        Assert.Equal(2000, c.Now);
        c.Seek(-50); Assert.Equal(0, c.Now);
    }
    [Fact] public void Rate_scales_interpolation()
    {
        var c = Make(); c.SetRate(2); c.Play(); t += 500;
        Assert.Equal(1000, c.Now);
    }
    [Fact] public void Bad_fps_falls_back_to_30()
    {
        Assert.Equal(30, Make(fps: 0).Fps);
        Assert.Equal(30, Make(fps: double.NaN).Fps);
    }
    [Theory, InlineData(1000, 1000), InlineData(1020, 1000), InlineData(1034, 1033)]
    public void Snaps_to_frame_start(long ms, long want) => Assert.Equal(want, Make().SnapToFrame(ms));
}
