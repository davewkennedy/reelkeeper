// The frame grabber only ever deletes its own frames (Peggy's hardening,
// 2026-11-25): Dispose is non-recursive, and the stale-folder sweep leaves
// anything that isn't purely a dead session's f<n>.bmp files. Owner: John Redcorn.
using Reelkeeper.App.Viewer.Player;

namespace Reelkeeper.App.Tests.Viewer;

// Real grabbers in one process share %TEMP%\reelkeeper-frames-<pid>, and Dispose removes it when empty:
// never run two of these classes at once.
[Collection("FrameGrabber")]
public class FrameGrabberCleanupTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "dr-grab-test-" + Guid.NewGuid().ToString("N")[..8]);
    public FrameGrabberCleanupTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (Exception) { } }

    string Folder(string name, params string[] files)
    {
        var d = Path.Combine(_root, name);
        Directory.CreateDirectory(d);
        foreach (var f in files) File.WriteAllText(Path.Combine(d, f), "x");
        return d;
    }

    const int DeadPid = 2_000_000_000;   // no such process

    [Fact]
    public void A_dead_sessions_folder_of_only_frames_is_removed()
    {
        var d = Folder($"reelkeeper-frames-{DeadPid}", "f1.bmp", "f2.bmp");
        Assert.Equal(1, FfmpegFrameGrabber.RemoveStaleFolders(_root));
        Assert.False(Directory.Exists(d));
    }

    [Fact]
    public void Anything_that_is_not_only_frames_is_left_alone()
    {
        var other = Folder($"reelkeeper-frames-{DeadPid - 1}", "f1.bmp", "notes.txt");
        var sub = Folder($"reelkeeper-frames-{DeadPid - 2}", "f1.bmp");
        Directory.CreateDirectory(Path.Combine(sub, "inner"));
        var alive = Folder($"reelkeeper-frames-{Environment.ProcessId}", "f1.bmp");                    // this process
        // another running process of ours (as a second Reelkeeper would be)
        using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c ping -n 6 127.0.0.1")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
        var running = Folder($"reelkeeper-frames-{child.Id}", "f1.bmp");
        var unrelated = Folder("reelkeeper-framesX", "f1.bmp");

        int removed = FfmpegFrameGrabber.RemoveStaleFolders(_root);
        try { child.Kill(); } catch (Exception) { }
        Assert.Equal(0, removed);
        Assert.True(File.Exists(Path.Combine(other, "notes.txt")) && File.Exists(Path.Combine(other, "f1.bmp")));
        Assert.True(File.Exists(Path.Combine(sub, "f1.bmp")));
        Assert.True(File.Exists(Path.Combine(alive, "f1.bmp")));
        Assert.True(File.Exists(Path.Combine(running, "f1.bmp")));
        Assert.True(File.Exists(Path.Combine(unrelated, "f1.bmp")));
    }

    [Fact]
    public void A_junction_with_a_frames_name_is_never_followed()
    {
        var target = Folder("elsewhere", "f1.bmp");   // looks exactly like a dead session's frames
        var link = Path.Combine(_root, $"reelkeeper-frames-{DeadPid - 3}");
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
                   { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!)
            p.WaitForExit();
        Assert.True(File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), "mklink /J failed");
        try
        {
            Assert.Equal(0, FfmpegFrameGrabber.RemoveStaleFolders(_root));
            Assert.True(File.Exists(Path.Combine(target, "f1.bmp")));
            Assert.True(Directory.Exists(link));
        }
        finally { Directory.Delete(link); }   // removes the junction only, never its target
    }

    [Fact]
    public void Dispose_never_removes_a_file_it_did_not_make()
    {
        var dir = Path.Combine(Path.GetTempPath(), "reelkeeper-frames-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        var foreign = Path.Combine(dir, "left-by-an-earlier-process.txt");
        File.WriteAllText(foreign, "x");
        try
        {
            new FfmpegFrameGrabber(ffmpegPath: "no-such-ffmpeg").Dispose();
            Assert.True(File.Exists(foreign));   // non-recursive: the folder stays because it isn't empty
        }
        finally { File.Delete(foreign); try { Directory.Delete(dir); } catch (Exception) { } }
    }
}
