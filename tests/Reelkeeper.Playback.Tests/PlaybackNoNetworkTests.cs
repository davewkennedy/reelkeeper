// NF-N-001 with real playback (owner: Dale): the App's own LibVlcPlayer, with the App's options, on the
// SHIPPED trimmed LibVLC (tools\installer\make-libvlc.ps1: the 97 plugins of libvlc-keep.txt), plays the
// fixtures (H.264 MP4/MOV, HEVC 8-bit and 10-bit, MKV, AVI): play, seek, frame step, stop. All the while
// NetWatcher watches this process and its children; nothing may leave loopback.
// Output is null (dummy vout/aout), so it runs headless. It FAILS (never skips) without the fixtures or
// the LibVLC NuGet package. Proves "it plays" on the trimmed set and "no network" in one run.
using System.Diagnostics;
using System.Text.Json;
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.TestKit;
using Xunit.Abstractions;

namespace Reelkeeper.Playback.Tests;

public sealed class TrimmedLibVlc : IDisposable
{
    public string Dir { get; }
    readonly string root = Path.Combine(Path.GetTempPath(), "reelkeeper-libvlc-" + Guid.NewGuid().ToString("N")[..8]);

    public TrimmedLibVlc()
    {
        Dir = Path.Combine(root, "win-x64");
        var script = Path.Combine(TestEnv.RepoRoot, "tools", "installer", "make-libvlc.ps1");
        var p = Process.Start(new ProcessStartInfo("powershell.exe",
                    $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -Dest \"{Dir}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var err = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 || !File.Exists(Path.Combine(Dir, "libvlc.dll")))
            throw new InvalidOperationException("make-libvlc.ps1 failed (restore Reelkeeper.App first): " + err);
        LibVlcPlayer.LibVlcDirectory = Dir;   // before the first player: Core.Initialize runs once per process
        // Software decoding here: the app's hardware d3d11va crashes with the dummy video output this headless
        // test uses (~3 runs in 20; 0 with a real window: John's stress, 2026-11-25). Hardware: manual evidence.
        LibVlcPlayer.HardwareDecoder = "none";
    }

    public int PluginCount => Directory.GetFiles(Path.Combine(Dir, "plugins"), "*.dll", SearchOption.AllDirectories).Length;

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (Exception) { /* libvlc.dll stays mapped until exit */ }
    }
}

public class PlaybackNoNetworkTests(TrimmedLibVlc vlc, ITestOutputHelper output) : IClassFixture<TrimmedLibVlc>
{
    // fixture file -> what it exercises
    static readonly (string File, string What)[] Clips =
    [
        ("IMG_0101.MOV", "H.264 MOV"),
        ("PXL_20210704_091500123.mp4", "H.264 MP4"),
        ("hevc_8bit.mp4", "HEVC 8-bit MP4"),
        ("IMG_3001_HDR.MOV", "HEVC 10-bit MOV"),
        ("holiday.mkv", "H.264 MKV"),
        ("nodate.avi", "MPEG-4 AVI"),
        ("IMG_0104.MOV", "rotated H.264"),
    ];

    static bool WaitFor(Func<bool> cond, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout) { if (cond()) return true; Thread.Sleep(20); }
        return cond();
    }

    [IntegFact("NF-N-001")]
    public void ThePlayerPlaysEveryFormatOnTheShippedLibVlcWithoutTouchingTheNetwork()
    {
        var man = Path.Combine(TestEnv.FixturesDir, "manifest.json");
        Assert.True(File.Exists(man), $"fixtures missing ({man}): run tools\\fixtures\\make-fixtures.ps1");
        var expect = JsonDocument.Parse(File.ReadAllText(man)).RootElement.GetProperty("files").EnumerateArray()
            .ToDictionary(f => f.GetProperty("path").GetString()!, f => f.GetProperty("expect"));
        Assert.Equal(97, vlc.PluginCount);   // the shipped set, not NuGet's 321

        var problems = new List<string>();
        using var watcher = new NetWatcher(Process.GetCurrentProcess());
        using (var player = new LibVlcPlayer("--vout=dummy", "--aout=dummy"))
        {
            string? failure = null;
            player.Failed += m => failure = m;
            foreach (var (file, what) in Clips)
            {
                var e = expect[file];
                var path = Path.Combine(TestEnv.FixturesDir, file);
                var duration = TimeSpan.FromSeconds(e.GetProperty("duration_s").GetDouble());
                var fps = e.GetProperty("fps").GetDouble();
                failure = null;
                player.Load(path, duration, fps, TimeSpan.Zero);
                // Load plays, then pauses itself on Playing (from a thread-pool hop): let it settle first, or that
                // late pause would undo our Play.
                WaitFor(() => player.MediaPlayer.State == LibVLCSharp.Shared.VLCState.Paused || failure != null,
                        TimeSpan.FromSeconds(10));
                player.Play();
                bool played = WaitFor(() => player.Position >= TimeSpan.FromMilliseconds(400) || failure != null, TimeSpan.FromSeconds(10));
                if (!played || failure != null) { problems.Add($"{what} ({file}): did not play ({failure ?? "position stayed at " + player.Position})"); player.Unload(); continue; }
                player.Pause();
                var seekTo = duration / 2;
                player.Seek(seekTo);
                WaitFor(() => Math.Abs((player.Position - seekTo).TotalMilliseconds) < 250, TimeSpan.FromSeconds(5));
                if (Math.Abs((player.Position - seekTo).TotalMilliseconds) >= 250)
                    problems.Add($"{what}: seek to {seekTo} landed at {player.Position}");
                var before = player.Position;
                player.StepFrame(+1);
                WaitFor(() => player.Position > before, TimeSpan.FromSeconds(3));
                if (player.Position <= before) problems.Add($"{what}: frame step didn't advance ({before} -> {player.Position})");
                if (failure != null) problems.Add($"{what}: failed: {failure}");
                output.WriteLine($"{what,-16} {file}: played, seek {player.Position}, ok");
                player.Unload();
            }
        }
        watcher.Stop();

        // the libvlc that ran is the trimmed one we ship
        var modules = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().ToList();
        foreach (var dll in new[] { "libvlc.dll", "libvlccore.dll" })
        {
            var m = modules.FirstOrDefault(x => x.ModuleName.Equals(dll, StringComparison.OrdinalIgnoreCase));
            Assert.True(m != null, dll + " was never loaded");
            Assert.StartsWith(vlc.Dir, m!.FileName, StringComparison.OrdinalIgnoreCase);
        }
        var netModules = modules.Where(m => m.ModuleName.ToLowerInvariant() is "wininet.dll" or "winhttp.dll").Select(m => m.ModuleName).ToList();
        output.WriteLine($"network-ish modules loaded (information): {(netModules.Count == 0 ? "none" : string.Join(", ", netModules))}");
        output.WriteLine($"NetWatcher: {watcher.Polls} polls; loopback (test host, information): {watcher.Loopback.Count}");
        foreach (var l in watcher.Loopback) output.WriteLine("  " + l);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
        Assert.True(watcher.NonLoopback.Count == 0,
            "network activity during playback:\n" + string.Join("\n", watcher.NonLoopback));
    }
}
