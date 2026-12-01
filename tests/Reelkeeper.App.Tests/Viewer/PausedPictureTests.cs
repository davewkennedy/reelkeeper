// The exact paused picture (MOM-F-001, decision B): while paused the viewer
// shows the frame decoded at the mark position, never LibVLC's picture.
// Owner: John Redcorn.
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.App.Viewer.ViewModels;
using Reelkeeper.TestKit;

namespace Reelkeeper.App.Tests.Viewer;

/// <summary>Each grab waits until the test completes it. Finish waits (by condition, not time) until the VM has taken
/// the result: it is idle again or has started the next decode.</summary>
sealed class FakeGrabber : IFrameGrabber
{
    public List<(TimeSpan At, TaskCompletionSource<string?> Done)> Pending { get; } = [];
    public Task<string?> GrabAsync(string videoPath, TimeSpan at, double fps, int maxWidth, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<string?>();
        Pending.Add((at, tcs));
        return tcs.Task;
    }
    public ViewerViewModel? Vm { get; set; }
    public async Task Finish(int i, string? file)
    {
        int before = Pending.Count;
        Pending[i].Done.SetResult(file);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (Vm!.IsDecodingPicture && Pending.Count == before && sw.ElapsedMilliseconds < 2000) await Task.Delay(5);
    }
}

public class PausedPictureTests
{
    readonly FakePlayer player = new();
    readonly FakeClipsAndMoments svc = new();
    readonly FakeBrowse browse = new();
    readonly FakeGrabber grabber = new();
    static TimeSpan S(double s) => TimeSpan.FromSeconds(s);

    ViewerViewModel Make() { var vm = new ViewerViewModel(player, svc, svc, browse, _ => true) { Frames = grabber }; grabber.Vm = vm; return vm; }

    [UnitFact("MOM-F-001")]
    public async Task Paused_shows_the_decoded_frame_at_the_mark_position_and_hides_the_video()
    {
        var vm = Make();
        vm.OpenClip(svc.AddClip(@"C:\v\a.mp4", S(10)), autoplay: false);
        vm.SeekTo(S(2)); vm.Tick();
        Assert.True(vm.ShowPausedPicture);
        Assert.False(vm.ShowVideo);
        Assert.True(vm.PausedPicturePending);
        var (at, _) = Assert.Single(grabber.Pending, p => p.At == S(2));
        await grabber.Finish(grabber.Pending.FindIndex(p => p.At == at), "f2.bmp");
        vm.Tick();
        Assert.Equal("f2.bmp", vm.PausedPicture);
        Assert.False(vm.PausedPicturePending);
    }

    [UnitFact("MOM-F-001")]
    public void Playing_shows_the_video()
    {
        var vm = Make();
        vm.OpenClip(svc.AddClip(@"C:\v\a.mp4", S(10)));
        Assert.True(vm.IsPlaying);
        Assert.False(vm.ShowPausedPicture);
        Assert.True(vm.ShowVideo);
    }

    [UnitFact("MOM-F-001")]
    public async Task One_decode_at_a_time_and_the_latest_position_wins()
    {
        var vm = Make();
        vm.OpenClip(svc.AddClip(@"C:\v\a.mp4", S(10)), autoplay: false);
        vm.Tick();                                       // frame 0 requested
        vm.SeekTo(S(1)); vm.Tick();
        vm.SeekTo(S(3)); vm.Tick();                      // both while the first decode runs
        Assert.Single(grabber.Pending);
        await grabber.Finish(0, "f0.bmp");               // done: decode again, at the latest position only
        Assert.Equal(2, grabber.Pending.Count);
        Assert.Equal(S(3), grabber.Pending[1].At);
        Assert.True(vm.PausedPicturePending);            // f0 is shown dimmed until f3 arrives
        await grabber.Finish(1, "f3.bmp");
        Assert.Equal("f3.bmp", vm.PausedPicture);
        Assert.False(vm.PausedPicturePending);
    }

    [UnitFact("MOM-F-001")]
    public async Task A_frame_step_decodes_the_new_frame_and_same_frame_positions_dont()
    {
        var vm = Make();
        vm.OpenClip(svc.AddClip(@"C:\v\a.mp4", S(10)), autoplay: false);
        vm.Tick();
        await grabber.Finish(0, "f0.bmp");
        vm.Tick();
        Assert.Single(grabber.Pending);                  // same frame: nothing new
        vm.HandleKey(Avalonia.Input.Key.Right, Avalonia.Input.KeyModifiers.None); vm.Tick();
        Assert.Equal(2, grabber.Pending.Count);
    }

    [Fact]
    public async Task When_the_frame_cannot_be_decoded_it_falls_back_to_the_video_and_says_so()
    {
        var vm = Make();
        vm.OpenClip(svc.AddClip(@"C:\v\a.mp4", S(10)), autoplay: false);
        vm.Tick();
        await grabber.Finish(0, null);
        Assert.False(vm.ShowPausedPicture);
        Assert.True(vm.ShowVideo);
        Assert.Contains("exact paused frame", vm.Status);
    }

    [Fact]
    public async Task A_late_frame_of_the_previous_clip_is_not_shown()
    {
        var vm = Make();
        vm.OpenClip(svc.AddClip(@"C:\v\a.mp4", S(10)), autoplay: false);
        vm.Tick();
        vm.OpenClip(svc.AddClip(@"C:\v\b.mp4", S(10)), autoplay: false);
        await grabber.Finish(0, "a0.bmp");
        Assert.Null(vm.PausedPicture);
        Assert.Equal(2, grabber.Pending.Count);          // b's frame is requested instead
    }

    [Theory]   // FFmpeg's input seek returns the first frame at or after the seek time
    [InlineData(0, 30, 0, 0)]
    [InlineData(1000, 30, 30, 0.983333)]
    [InlineData(33, 30, 1, 0.016667)]        // the clock's frame 1 (whole ms)
    [InlineData(1033, 30, 31, 1.016667)]
    [InlineData(1032, 30, 30, 0.983333)]
    [InlineData(500, 59.94, 29, 0.475475)]
    public void Frame_index_and_seek_time(double ms, double fps, long frame, double seek)
    {
        Assert.Equal(frame, FfmpegFrameGrabber.FrameAt(TimeSpan.FromMilliseconds(ms), fps));
        Assert.Equal(seek, FfmpegFrameGrabber.SeekSeconds(frame, fps), 5);
    }
}
