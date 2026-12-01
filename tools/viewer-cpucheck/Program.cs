// Playback-crash decision (MORNING.txt): CPU cost of each LibVLC decode path
// on real playback with a real video window (LibVLC's own Direct3D11 window).
// One process per run, because the decoder option is read once per player.
// usage: CpuCheck <libvlcDir|-> <hwdec: none|dxva2|d3d11va|any> <video> <fps>
//        [seconds=15]
// Prints: process CPU (in cores, and % of all logical CPUs), displayed and
// lost pictures, playback speed (video seconds per wall second), and the
// LibVLC log lines that show which decoder really ran. Owner: John Redcorn.
using System.Diagnostics;
using System.Reflection;
using Reelkeeper.App.Viewer.Player;
using LibVLCSharp.Shared;

if (args[0] != "-") LibVlcPlayer.LibVlcDirectory = args[0];
string hw = args[1];
if (hw == "any") LibVlcPlayer.HardwareDecoder = "any";
else LibVlcPlayer.HardwareDecoder = hw;
var file = Path.GetFullPath(args[2]);
double fps = double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
int seconds = args.Length > 4 ? int.Parse(args[4]) : 15;

using var player = new LibVlcPlayer(["--stats", .. (Environment.GetEnvironmentVariable("CPU_OPTS") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)]);
var vlc = (LibVLC)typeof(LibVlcPlayer).GetField("_vlc", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(player)!;
var decoderLines = new List<string>();
vlc.Log += (_, e) =>
{
    var m = e.Message;
    // Only what shows the decode path: the hw module chosen, the format tried, the surfaces, failures.
    if (e.Module is "dxva2" or "d3d11va" || m.Contains("hw decoder") || m.StartsWith("trying format") || m.StartsWith("Using ")
        || m.Contains("pool succeed") || m.Contains("using direct") || (e.Level >= LogLevel.Warning && e.Module is "avcodec" or "direct3d11"))
        lock (decoderLines) if (decoderLines.Count < 200) decoderLines.Add($"[{e.Level}] {e.Module}: {m}");
};

player.Load(file, TimeSpan.FromSeconds(seconds + 10), fps, TimeSpan.Zero);
var sw = Stopwatch.StartNew();
while (player.MediaPlayer.State != VLCState.Paused && sw.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(20);
player.Play();
Thread.Sleep(2000);   // warm-up: decoder open, first keyframe, window up
var proc = Process.GetCurrentProcess();
proc.Refresh();
var cpu0 = proc.TotalProcessorTime;
var s0 = player.MediaPlayer.Media!.Statistics;
long t0 = player.MediaPlayer.Time;
sw.Restart();
Thread.Sleep(seconds * 1000);
proc.Refresh();
var cpu1 = proc.TotalProcessorTime;
var s1 = player.MediaPlayer.Media!.Statistics;
long t1 = player.MediaPlayer.Time;
double wall = sw.Elapsed.TotalSeconds;
player.Pause();

double cores = (cpu1 - cpu0).TotalSeconds / wall;
int shown = s1.DisplayedPictures - s0.DisplayedPictures, lost = s1.LostPictures - s0.LostPictures;
Console.WriteLine($"hwdec={hw} file={Path.GetFileName(file)} wall={wall:F1}s");
Console.WriteLine($"  cpu={cores:F2} cores ({100 * cores / Environment.ProcessorCount:F0}% of {Environment.ProcessorCount} logical CPUs)");
Console.WriteLine($"  displayed={shown} ({shown / wall:F1}/s, expected {fps:F0}/s) lost={lost} decoded={s1.DecodedVideo - s0.DecodedVideo}");
Console.WriteLine($"  speed={(t1 - t0) / 1000.0 / wall:F2}x real time");
Console.WriteLine("  decoder log:");
lock (decoderLines) foreach (var l in decoderLines.Distinct()) Console.WriteLine("    " + l);
player.Unload();
