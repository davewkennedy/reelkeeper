// MOM-F-001 measurement: the viewer's mark position (LibVlcPlayer.Position,
// i.e. PlayerClock) vs the frame LibVLC actually shows. The test video's
// brightness encodes its frame number (16 + 3 * (n mod 72)); the shown frame
// is read through vmem callbacks while playing, and from the viewer's exact paused frame\n// (FfmpegFrameGrabber) while paused. usage: FrameCheck <video> <fps>
using System.Runtime.InteropServices;
using Reelkeeper.App.Viewer.Player;

var file = Path.GetFullPath(args[0]);
double fps = double.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
var duration = TimeSpan.FromSeconds(double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture));
const int W = 64, H = 64, P = W * 4;
var buf = Marshal.AllocHGlobal(P * H);
int shown = -1;
using var player = new LibVlcPlayer((Environment.GetEnvironmentVariable("FC_OPTS") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
player.MediaPlayer.EnableHardwareDecoding = false;   // vmem needs CPU frames (hw decode: get_buffer fails)
player.MediaPlayer.SetVideoFormat("RV32", W, H, P);
player.MediaPlayer.SetVideoCallbacks((_, planes) => { Marshal.WriteIntPtr(planes, buf); return IntPtr.Zero; }, null,
    (_, _) => Volatile.Write(ref shown, Marshal.ReadByte(buf, (H / 2) * P + (W / 2) * 4 + 1)));

double v0 = 16, slope = 3;
// Unwrap the 72-frame brightness cycle around the frame we expect.
int Shown(double expect)
{
    double raw = (Volatile.Read(ref shown) - v0) / slope;
    double k = Math.Round((expect - raw) / 72.0);
    return (int)Math.Round(raw + 72 * k);
}
double ClockFrame() => player.Position.TotalMilliseconds * fps / 1000.0;

// MOM-F-001 decision B: while paused the viewer shows FFmpeg's frame at the position (FfmpegFrameGrabber),
// not LibVLC's picture. FC_EXACT=0 measures LibVLC's paused picture instead (the old FAIL).
bool exact = Environment.GetEnvironmentVariable("FC_EXACT") != "0";
using var grabber = new FfmpegFrameGrabber();
var grabMs = new List<double>();
// The source is gray 16 + 3n; through yuv and back to RGB it returns as v = 16 + 3n.
async Task<double> PausedErr()
{
    var cf = ClockFrame();
    if (!exact) return cf - Shown(cf);
    var sw = System.Diagnostics.Stopwatch.StartNew();
    var bmp = await grabber.GrabAsync(file, player.Position, fps, 64, CancellationToken.None) ?? throw new Exception("grab failed");
    grabMs.Add(sw.Elapsed.TotalMilliseconds);
    var b = File.ReadAllBytes(bmp);
    int off = BitConverter.ToInt32(b, 10), w = BitConverter.ToInt32(b, 18), h = Math.Abs(BitConverter.ToInt32(b, 22));
    int stride = (w * 3 + 3) & ~3;
    int v = b[off + (h / 2) * stride + (w / 2) * 3 + 1];
    double raw = (v - 16) / 3.0;
    double k = Math.Round((cf - raw) / 72.0);
    return cf - Math.Round(raw + 72 * k);
}

player.Load(file, duration, fps, TimeSpan.Zero);
await Task.Delay(1200);
// The encoding is 16 + 3n (RGB from limited-range Y round-trips it; checked in the first probe).
// Make sure frames are arriving: step until the first one is shown.
for (int i = 0; i < 10 && Volatile.Read(ref shown) < 0; i++) { player.StepFrame(+1); await Task.Delay(300); }
Console.WriteLine($"fps={fps} first shown raw={Volatile.Read(ref shown)} clockFrame={ClockFrame():F1}");

var errors = new List<(string Kind, double Err)>();
var seed = int.Parse(Environment.GetEnvironmentVariable("FC_SEED") ?? "42");
var rnd = new Random(seed);
// Step tests start from a seeded point too, so every column is sampled.
var stepStart = TimeSpan.FromMilliseconds(500 + rnd.Next(0, Math.Max(1, (int)duration.TotalMilliseconds - 2500)));
// 1. Paused seeks (clicking the timeline, then I/O).
for (int i = 0; i < 20; i++)
{
    var t = TimeSpan.FromMilliseconds(rnd.Next(0, (int)duration.TotalMilliseconds - 500));
    player.Seek(t);
    await Task.Delay(int.Parse(Environment.GetEnvironmentVariable("FC_SETTLE") ?? "700"));
    var cf = ClockFrame();
    errors.Add(("seek", await PausedErr()));
    if (Environment.GetEnvironmentVariable("FC_LOG") == "1") Console.WriteLine($"  seek {t.TotalMilliseconds} clock={cf:F1} shown={Shown(cf)} raw={Volatile.Read(ref shown)} vlcTime={player.MediaPlayer.Time}");
}
// 2. Frame steps forward and back (arrow keys, then I/O).
player.Seek(stepStart); await Task.Delay(700);
for (int i = 0; i < 15; i++) { player.StepFrame(+1); await Task.Delay(250); var cf = ClockFrame(); errors.Add(("step+", await PausedErr())); if (Environment.GetEnvironmentVariable("FC_LOG") == "1") Console.WriteLine($"  step+ clock={cf:F1} shown={Shown(cf)} state={player.MediaPlayer.State}"); }
for (int i = 0; i < 10; i++) { player.StepFrame(-1); await Task.Delay(700); errors.Add(("step-", await PausedErr())); }
// 3. Marks while playing (I/O pressed during playback).
player.Seek(TimeSpan.FromMilliseconds(int.Parse(Environment.GetEnvironmentVariable("FC_PLAYFROM") ?? "0"))); await Task.Delay(700);
if (Environment.GetEnvironmentVariable("FC_LOG") == "1") Console.WriteLine($"  before play: clock={ClockFrame():F1} raw={Volatile.Read(ref shown)} state={player.MediaPlayer.State}");
var t0 = DateTime.UtcNow;
player.Play();
if (Environment.GetEnvironmentVariable("FC_LOG") == "1") Console.WriteLine($"  Play() took {(DateTime.UtcNow - t0).TotalMilliseconds:F0} ms");
await Task.Delay(20);
var end = DateTime.UtcNow + TimeSpan.FromMilliseconds(Math.Min(3000, duration.TotalMilliseconds - 800));
while (DateTime.UtcNow < end) { await Task.Delay(47); var cf = ClockFrame(); errors.Add(("play", cf - Shown(cf))); if (Environment.GetEnvironmentVariable("FC_LOG") == "1" && Math.Abs(cf - Shown(cf)) > (Environment.GetEnvironmentVariable("FC_ALL") == "1" ? -1 : 2)) Console.WriteLine($"  play clock={cf:F1} shown={Shown(cf)} raw={Volatile.Read(ref shown)}"); }
player.Pause();

foreach (var g in errors.GroupBy(e => e.Kind))
{
    var abs = g.Select(e => Math.Abs(e.Err)).OrderBy(x => x).ToList();
    Console.WriteLine($"{g.Key,-6} n={abs.Count,3} max|err|={abs[^1]:F2} frames  p95={abs[(int)(abs.Count * 0.95) - (abs.Count >= 20 ? 0 : 0)]:F2}  mean={g.Average(e => e.Err):+0.00;-0.00} frames");
}
if (grabMs.Count > 0) { grabMs.Sort(); Console.WriteLine($"grab   n={grabMs.Count,3} median={grabMs[grabMs.Count / 2]:F0} ms  max={grabMs[^1]:F0} ms"); }
var all = errors.Select(e => Math.Abs(e.Err)).Max();
Console.WriteLine($"OVERALL max|err|={all:F2} frames -> {(all <= 2.0 ? "PASS" : "FAIL")} (limit 2 frames)");
Marshal.FreeHGlobal(buf);
