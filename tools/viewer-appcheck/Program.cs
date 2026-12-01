// The viewer on the SHIPPED path: the real ViewerView + ViewerViewModel in a
// real window, LibVlcPlayer on hardware d3d11va (the shipped default), the
// trimmed LibVLC, and the exact paused frame (FfmpegFrameGrabber). Owner:
// John Redcorn. Two modes:
//   stress  <libvlcDir> <log> <rounds> <clip|fps|seconds>...
//       Hank's states closest to "no real output": minimized, view hidden
//       (back to the grid), rapid resize, unload while a seek is pending,
//       closing the viewer while playing. Every "play" is a play with seeks;
//       the log gets a line before each step, so a crash names its step.
//   measure <libvlcDir> <clip> <fps> <seconds> <seed>
//       MOM-F-001 on frame-coded videos (brightness = 16 + 3 * (n mod 72)):
//       paused seeks and steps: the picture the viewer SHOWS (the file in
//       PausedPicture, once not pending) vs the mark position; playing: a
//       LibVLC snapshot (the next picture the vout shows after the call) vs
//       the mark position at the call.
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Reelkeeper.App.Tests.Viewer;
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.App.Viewer.ViewModels;
using Reelkeeper.App.Viewer.Views;

namespace ViewerAppCheck;

public sealed class CheckApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        Dispatcher.UIThread.Post(async () =>
        {
            int code = 0;
            try { code = await Program.Run(Program.Args); }
            catch (Exception e) { Console.WriteLine("FAILED: " + e); code = 2; }
            Environment.Exit(code);
        });
    }
}

public static class Program
{
    public static string[] Args = [];
    static Window _win = null!;
    static ViewerView _view = null!;
    static ViewerViewModel _vm = null!;
    static FakeClipsAndMoments _svc = null!;
    static FfmpegFrameGrabber _grabber = null!;
    static StreamWriter? _log;
    static readonly List<string> DecoderLog = [];
    /// <summary>The decode that really ran: "d3d11va (GPU)" only if LibVLC said "Using D3D11VA".</summary>
    static string Decoder() { lock (DecoderLog) return DecoderLog.Any(l => l.StartsWith("Using D3D11VA")) ? "d3d11va (LibVLC: Using D3D11VA)" : DecoderLog.Any(l => l.StartsWith("Using DXVA2")) ? "dxva2" : "software (no hw decoder in LibVLC log)"; }

    [STAThread]
    public static int Main(string[] args)
    {
        Args = args;
        AppBuilder.Configure<CheckApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
        return 0;
    }

    static void Step(string s) { _log?.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {s}"); _log?.Flush(); }
    static Task Wait(int ms) => Task.Delay(ms);

    public static async Task<int> Run(string[] a)
    {
        LibVlcPlayer.LibVlcDirectory = a[1];
        _svc = new FakeClipsAndMoments();
        _grabber = new FfmpegFrameGrabber();
        var player = new LibVlcPlayer();
        var vlc = (LibVLCSharp.Shared.LibVLC)typeof(LibVlcPlayer).GetField("_vlc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(player)!;
        vlc.Log += (_, e) => { if (e.Message.StartsWith("Using D3D11VA") || e.Message.StartsWith("Using DXVA2") || e.Message.Contains("hw decoder module")) lock (DecoderLog) DecoderLog.Add(e.Message); };
        _vm = new ViewerViewModel(player, _svc, _svc, new FakeBrowse()) { Frames = _grabber };
        _view = new ViewerView { DataContext = _vm };
        _win = new Window { Width = 960, Height = 640, Title = "Reelkeeper viewer check", Content = _view };
        _win.Show();
        await Wait(500);
        return a[0] == "stress" ? await Stress(a) : await Measure(a);
    }

    // ------------------------------------------------------------------ stress

    static async Task<int> Stress(string[] a)
    {
        _log = new StreamWriter(a[2], append: true);
        int rounds = int.Parse(a[3]);
        var clips = a.Skip(4).Select(s => s.Split('|')).Select(p => _svc.AddClip(p[0], TimeSpan.FromSeconds(double.Parse(p[2])), double.Parse(p[1]))).ToList();
        int plays = 0;
        var host = (Panel)new Grid();
        _win.Content = host;
        host.Children.Add(_view);
        for (int r = 0; r < rounds; r++)
            foreach (var clip in clips)
            {
                var half = clip.Duration / 2;
                // 1. play, seek while playing, pause (overlay), paused seeks, play again
                Step($"r{r} {clip.FileName} open+play"); _vm.OpenClip(clip); await Wait(700);
                Step("seek playing"); _vm.SeekTo(half); await Wait(300); _vm.SeekTo(clip.Duration / 4); await Wait(300);
                Step("pause + paused seeks"); _vm.Pause(); await Wait(150); _vm.SeekTo(half); await Wait(150); _vm.HandleKey(Key.Right, KeyModifiers.None); await Wait(250);
                Step("play from paused"); _vm.Play(); await Wait(500); plays++;
                // 2. minimized during play and seek
                Step("minimize"); _win.WindowState = WindowState.Minimized; await Wait(300);
                Step("seek minimized"); _vm.SeekTo(half); await Wait(300); _vm.Pause(); _vm.SeekTo(clip.Duration / 3); await Wait(200); _vm.Play(); await Wait(300);
                Step("restore"); _win.WindowState = WindowState.Normal; await Wait(400); plays++;
                // 3. the view hidden (back to the grid) mid-play, then shown again
                Step("hide view"); _view.IsVisible = false; await Wait(300); _vm.SeekTo(half); await Wait(300);
                Step("show view"); _view.IsVisible = true; await Wait(400); plays++;
                // 4. rapid resize while playing and seeking
                Step("resize");
                for (int i = 0; i < 20; i++) { _win.Width = 500 + (i % 2) * 700; _win.Height = 360 + (i % 3) * 200; if (i % 5 == 0) _vm.SeekTo(TimeSpan.FromMilliseconds(clip.Duration.TotalMilliseconds * i / 25)); await Wait(40); }
                _win.Width = 960; _win.Height = 640; await Wait(300); plays++;
                // 5. unload while a seek is pending (open the next clip / close right after seeking)
                Step("seek then unload"); _vm.SeekTo(half); _vm.Close(); await Wait(200);
                Step("reopen, seek then open other"); _vm.OpenClip(clip); await Wait(500); _vm.SeekTo(half); _vm.OpenClip(clips[(clips.IndexOf(clip) + 1) % clips.Count]); await Wait(600); plays++;
                // 6. close the viewer during playback (the view leaves the tree, as on Esc to the grid)
                Step("detach view while playing"); _vm.Play(); await Wait(300); host.Children.Remove(_view); await Wait(300); _vm.Close();
                host.Children.Add(_view); await Wait(200); plays++;
                Step($"ok plays={plays}");
            }
        // 7. the window closed while playing, then the process exits
        Step("close window while playing"); _vm.OpenClip(clips[0]); await Wait(600); _win.Close(); await Wait(300);
        _vm.Dispose(); _grabber.Dispose();
        Step($"DONE plays={plays} decoder={Decoder()}");
        Console.WriteLine($"DONE plays={plays} decoder={Decoder()}");
        _log.Dispose();
        return 0;
    }

    // ------------------------------------------------------------------ measure

    static async Task<int> Measure(string[] a)
    {
        var path = Path.GetFullPath(a[2]);
        double fps = double.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture);
        var dur = TimeSpan.FromSeconds(double.Parse(a[4], System.Globalization.CultureInfo.InvariantCulture));
        var rnd = new Random(int.Parse(a[5]));
        var clip = _svc.AddClip(path, dur, fps);
        _vm.OpenClip(clip, autoplay: false);
        await Wait(1500);
        var rows = new List<(string Kind, double Err)>();
        var waits = new List<double>();
        bool overlayViolations = false;
        int timeouts = 0;
        _calib = Calibrate(path, _vm.PictureMaxWidth);

        async Task Paused(string kind)
        {
            var sw = Stopwatch.StartNew();
            while ((_vm.PausedPicturePending || _vm.PausedPicture is null) && sw.ElapsedMilliseconds < 15000) await Wait(10);
            waits.Add(sw.Elapsed.TotalMilliseconds);
            if (_vm.PausedPicturePending) { timeouts++; Console.WriteLine($"  {kind}: still decoding after 15 s, not measured"); return; }
            if (_vm.ShowVideo || !_vm.ShowPausedPicture) overlayViolations = true;
            long mark = FfmpegFrameGrabber.FrameAt(_vm.Position, fps);   // the frame the mark falls in
            var shownFrame = BmpFrame(_vm.PausedPicture!, mark);
            rows.Add((kind, mark - shownFrame));
            if (mark != shownFrame) Console.WriteLine($"  OUTLIER {kind}: position={_vm.Position.TotalMilliseconds} ms mark frame={mark} shown={shownFrame} wait={sw.ElapsedMilliseconds} ms");
        }

        for (int i = 0; i < 20; i++) { _vm.SeekTo(TimeSpan.FromMilliseconds(rnd.Next(0, (int)dur.TotalMilliseconds - 500))); await Wait(30); await Paused("seek"); }
        _vm.SeekTo(TimeSpan.FromMilliseconds(500 + rnd.Next(0, (int)dur.TotalMilliseconds - 2500))); await Paused("seek");
        for (int i = 0; i < 15; i++) { _vm.HandleKey(Key.Right, KeyModifiers.None); await Wait(30); await Paused("step+"); }
        for (int i = 0; i < 10; i++) { _vm.HandleKey(Key.Left, KeyModifiers.None); await Wait(30); await Paused("step-"); }

        // Playing: snapshot = the next picture shown after the call. Position is read at the call.
        var snapDir = Path.Combine(Path.GetTempPath(), "reelkeeper-snap-" + Environment.ProcessId);
        Directory.CreateDirectory(snapDir);
        var lp = (LibVlcPlayer)_vm.Player;
        // APP_LEAD: PlayingLeadMs for this run (checks that the snapshot test is sensitive to the mark).
        if (Environment.GetEnvironmentVariable("APP_LEAD") is { Length: > 0 } lead) LibVlcPlayer.PlayingLeadMs = int.Parse(lead);
        double frameMs = 1000 / fps;
        _vm.SeekTo(TimeSpan.Zero); await Wait(400);
        _vm.Play(); await Wait(600);
        for (int i = 0; i < 20 && _vm.IsPlaying; i++)
        {
            var f = Path.Combine(snapDir, $"s{i}.png");
            int jitter = rnd.Next(0, (int)frameMs);   // spread the calls over the frame phase
            await Wait(jitter);
            double before = lp.Position.TotalMilliseconds * fps / 1000.0;
            bool ok = await Task.Run(() => lp.MediaPlayer.TakeSnapshot(0, f, 0, 0));
            double after = lp.Position.TotalMilliseconds * fps / 1000.0;
            await Wait(150);
            if (!ok || !File.Exists(f)) { Console.WriteLine("  snapshot failed"); continue; }
            int shown = PngFrame(f, before);
            rows.Add(("play", Math.Floor(before + 1e-3) - shown));
            Console.WriteLine($"  play lead={LibVlcPlayer.PlayingLeadMs} jitter={jitter}ms mark@call={before:F1} mark@return={after:F1} snapshot={shown} offset={shown - Math.Floor(before + 1e-3):+0;-0}");
        }
        _vm.Pause();

        Console.WriteLine($"clip={Path.GetFileName(path)} fps={fps} decoder={Decoder()} lead={LibVlcPlayer.PlayingLeadMs} overlay-always-shown-when-paused={!overlayViolations} timeouts={timeouts}");
        foreach (var g in rows.GroupBy(r => r.Kind))
        {
            var abs = g.Select(r => Math.Abs(r.Err)).ToList();
            Console.WriteLine($"{g.Key,-6} n={abs.Count,3} max|err|={abs.Max():F0} frames  mean={g.Average(r => r.Err):+0.00;-0.00}");
        }
        waits.Sort();
        Console.WriteLine($"paused picture wait: median {waits[waits.Count / 2]:F0} ms, max {waits[^1]:F0} ms");
        _grabber.Dispose();
        try { Directory.Delete(snapDir, true); } catch (Exception) { }
        return 0;
    }

    // Frame from a 24-bit BMP's centre (the source is gray 16 + 3n; yuv and back to RGB returns it: v = 16 + 3n).
    static int BmpFrame(string bmp, double expect)
    {
        var b = File.ReadAllBytes(bmp);
        int off = BitConverter.ToInt32(b, 10), w = BitConverter.ToInt32(b, 18), h = Math.Abs(BitConverter.ToInt32(b, 22));
        int stride = (w * 3 + 3) & ~3;
        return Identify(b[off + (h / 2) * stride + (w / 2) * 3 + 1], expect);
    }

    // Frame from a snapshot PNG's centre (decoded by Avalonia/Skia).
    static int PngFrame(string png, double expect)
    {
        using var bmp = new Avalonia.Media.Imaging.Bitmap(png);
        int w = bmp.PixelSize.Width, h = bmp.PixelSize.Height;
        var px = new byte[4];
        unsafe
        {
            fixed (byte* p = px)
                bmp.CopyPixels(new PixelRect(w / 2, h / 2, 1, 1), (nint)p, 4, 4);
        }
        return Identify(px[1], expect);
    }

    // The green level of frames 0..71 through the viewer's own FFmpeg conversion (FfmpegFrameGrabber's filters):
    // 10-bit sources come back a few levels off 16 + 3n, so the level is looked up, not computed.
    static byte[] _calib = [];
    static byte[] Calibrate(string video, int maxWidth)
    {
        var tmp = Path.Combine(Path.GetTempPath(), $"reelkeeper-calib-{Environment.ProcessId}.raw");
        var psi = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
        foreach (var x in new[] { "-hide_banner", "-v", "error", "-y", "-i", video, "-frames:v", "72", "-vf",
                     $"scale='min(iw,{maxWidth})':-2,format=bgr24,crop=2:2", "-f", "rawvideo", tmp }) psi.ArgumentList.Add(x);
        using (var p = Process.Start(psi)!) { p.StandardError.ReadToEnd(); p.WaitForExit(); }
        var raw = File.ReadAllBytes(tmp); File.Delete(tmp);
        var g = new byte[72];
        for (int n = 0; n < 72; n++) g[n] = raw[n * 12 + 1];   // 2x2 bgr24 = 12 bytes a frame; pixel 0, green
        return g;
    }
    static int Identify(byte green, double expect)
    {
        int best = 0;
        for (int n = 1; n < 72; n++) if (Math.Abs(_calib[n] - green) < Math.Abs(_calib[best] - green)) best = n;
        return Unwrap(best, expect);
    }

    static int Unwrap(double raw, double expect) => (int)Math.Round(raw + 72 * Math.Round((expect - raw) / 72.0));
}
