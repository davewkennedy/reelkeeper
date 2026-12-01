// The paused picture at the end of a clip (David, 2026-12-01: "The exact paused
// frame isn't available" every time a clip played to its end). The catalog's
// duration is the container's, which runs past the last video frame
// (hevc_8bit.mp4: 3.041 s vs 90 frames at 30 fps); a grab there must return
// the last frame. Real FFmpeg on a fixture video. The expected pictures are
// picked by frame NUMBER (select=eq(n,k)), independent of seeking.
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.Media;
using Reelkeeper.TestKit;

namespace Reelkeeper.App.Tests.Viewer;

// Real grabbers in one process share %TEMP%\reelkeeper-frames-<pid>, and Dispose removes it when empty:
// never run two of these classes at once.
[Collection("FrameGrabber")]
public class FrameGrabberEndTests
{
    [UnitFact("MOM-F-001")]
    public async Task A_grab_past_the_last_frame_returns_the_last_frame()
    {
        var video = Path.Combine(TestEnv.FixturesDir, "hevc_8bit.mp4");
        Assert.True(File.Exists(video), "fixture missing: " + video + " (run tools/fixtures/make-fixtures.ps1)");
        using var grabber = new FfmpegFrameGrabber();
        using var tmp = new TestEnv.TempDir("dr-grab-end");

        var pastEnd = await grabber.GrabAsync(video, TimeSpan.FromMilliseconds(3041), 30, 640, CancellationToken.None);
        Assert.NotNull(pastEnd);

        var last = await FrameByNumber(video, 89, tmp.Combine("n89.bmp"));      // the last of 90 frames
        var before = await FrameByNumber(video, 88, tmp.Combine("n88.bmp"));
        double toLast = MeanDiff(pastEnd!, last), toBefore = MeanDiff(pastEnd!, before);
        Assert.True(toLast * 10 < toBefore, $"past-end vs frame 89: {toLast:F3}; vs frame 88: {toBefore:F3}");
    }

    static async Task<string> FrameByNumber(string video, int n, string file)
    {
        var r = await ToolRunner.RunAsync(ToolLocator.Find("ffmpeg"),
            ["-hide_banner", "-nostdin", "-v", "error", "-y", "-i", video, "-an",
             "-vf", $"select=eq(n\\,{n}),scale='min(iw,640)':-2", "-frames:v", "1",
             "-pix_fmt", "bgr24", "-f", "image2", "-c:v", "bmp", file], TimeSpan.FromSeconds(30), CancellationToken.None);
        Assert.True(r.ExitCode == 0 && File.Exists(file), "ffmpeg select failed: " + r.StdErr);
        return file;
    }

    static double MeanDiff(string a, string b)
    {
        byte[] x = File.ReadAllBytes(a), y = File.ReadAllBytes(b);
        Assert.Equal(x.Length, y.Length);
        long sum = 0;
        for (int i = 54; i < x.Length; i++) sum += Math.Abs(x[i] - y[i]);   // after the 54-byte BMP header
        return (double)sum / (x.Length - 54);
    }
}
