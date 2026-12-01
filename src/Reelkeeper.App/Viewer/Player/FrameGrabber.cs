// The exact paused picture (MOM-F-001, David's decision B, 2026-11-25): while
// paused, the viewer shows the frame FFmpeg decodes at the mark position in
// place of LibVLC's picture, because a paused LibVLC 3 seek can leave a stale
// frame on screen (up to ~34 frames away, tools/records/manual-evidence.txt).
// FFmpeg only reads the video (NF-S: never modified). Owner: John Redcorn.
using System.Globalization;
using Reelkeeper.Media;

namespace Reelkeeper.App.Viewer.Player;

/// <summary>Decodes single frames of a video to image files.</summary>
public interface IFrameGrabber
{
    /// <summary>The image file of the frame shown at <paramref name="at"/>: frame floor(at * fps), at most
    /// <paramref name="maxWidth"/> pixels wide, upright. Null when it can't be decoded.</summary>
    Task<string?> GrabAsync(string videoPath, TimeSpan at, double fps, int maxWidth, CancellationToken cancellationToken);
}

public sealed class FfmpegFrameGrabber : IFrameGrabber, IDisposable
{
    const int KeepFiles = 32;
    readonly Lazy<string?> _exe;
    readonly string _dir = Path.Combine(Path.GetTempPath(), "reelkeeper-frames-" + Environment.ProcessId);
    readonly Queue<string> _files = new();
    readonly TimeSpan _timeout;
    long _n;

    public FfmpegFrameGrabber(string? ffmpegPath = null, TimeSpan? timeout = null)
    {
        _exe = new(() => { try { return ffmpegPath ?? ToolLocator.Find("ffmpeg"); } catch (ToolNotFoundException) { return null; } });
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
        // Crashed sessions leave frames behind in %TEMP%: sweep once per process, in the background.
        if (Interlocked.Exchange(ref _staleSwept, 1) == 0) _ = Task.Run(() => RemoveStaleFolders());
    }

    /// <summary>The frame index shown at a time: the frame whose interval [k/fps, (k+1)/fps) holds it. Positions are
    /// whole milliseconds (PlayerClock rounds frame k to round(k * 1000 / fps)), so half a millisecond of tolerance.</summary>
    public static long FrameAt(TimeSpan at, double fps) => (long)Math.Floor((at.TotalMilliseconds + 0.5) * fps / 1000.0);

    /// <summary>How many frames before the target the input seek starts: covers the leading pictures of an
    /// open-GOP keyframe (bounded by the reorder depth; x265 defaults to 4 B-frames, HEVC allows up to 16 in the DPB).
    /// In frames, not seconds: 4K60 HEVC decodes in software at ~60-100 frames/s here, so each frame costs.</summary>
    public static int PreRollFrames { get; set; } = 12;

    /// <summary>FFmpeg's input seek returns the first frame with pts at or after the seek time; seeking half
    /// a frame before frame k's start lands on k with half a frame of margin on both sides.</summary>
    public static double SeekSeconds(long frame, double fps) => Math.Max(0, (frame - 0.5) / fps);

    public async Task<string?> GrabAsync(string videoPath, TimeSpan at, double fps, int maxWidth, CancellationToken cancellationToken)
    {
        if (_exe.Value is not { } exe || fps <= 0) return null;
        Directory.CreateDirectory(_dir);
        if (IsReparsePoint(_dir)) return null;   // a junction with our name: never write through it (falls back)
        var file = Path.Combine(_dir, $"f{Interlocked.Increment(ref _n)}.bmp");
        long k = FrameAt(at, fps);
        double target = SeekSeconds(k, fps);
        // Open-GOP files (HEVC CRA keyframes): an input seek just before a CRA lands ON it, and the frames
        // shown before it (its leading pictures) are skipped, so frame k-2 came back as k (measured,
        // tools/viewer-appcheck). So: input-seek PreRollFrames earlier, then drop frames up to the target on the
        // output side (decoded, exact).
        double input = Math.Max(0, target - PreRollFrames / fps);
        // BMP: lossless (the frame check reads its pixels) and no encode cost.
        string[] args =
        [
            "-hide_banner", "-nostdin", "-v", "error", "-y",
            "-ss", input.ToString("0.######", CultureInfo.InvariantCulture), "-i", videoPath,
            "-ss", (target - input).ToString("0.######", CultureInfo.InvariantCulture),
            "-an", "-sn", "-dn", "-frames:v", "1",
            "-vf", $"scale='min(iw,{maxWidth})':-2", "-pix_fmt", "bgr24", "-f", "image2", "-c:v", "bmp", file,
        ];
        var r = await ToolRunner.RunAsync(exe, args, _timeout, cancellationToken).ConfigureAwait(false);
        if (!r.TimedOut && r.ExitCode == 0 && !HasPicture(file))
        {
            // Past the last frame (David, 2026-12-01: "The exact paused frame isn't available" at the end of every
            // clip). The catalog's duration is the container's, which often runs a few ms past the last video frame
            // (hevc_8bit.mp4: 3.041 s vs 90 frames at 30 fps), and the end of play parks there. FFmpeg then exits 0
            // with no picture. The picture on screen is the last frame, so decode the final second and keep its
            // last frame (image2 -update 1 overwrites one file with each frame).
            TryDelete(file);
            string[] last =
            [
                "-hide_banner", "-nostdin", "-v", "error", "-y",
                "-sseof", "-1", "-i", videoPath,
                "-an", "-sn", "-dn",
                "-vf", $"scale='min(iw,{maxWidth})':-2", "-pix_fmt", "bgr24", "-update", "1", "-f", "image2", "-c:v", "bmp", file,
            ];
            r = await ToolRunner.RunAsync(exe, last, _timeout, cancellationToken).ConfigureAwait(false);
        }
        if (r.TimedOut || r.ExitCode != 0 || !HasPicture(file))
        {
            TryDelete(file);
            return null;
        }
        lock (_files)
        {
            _files.Enqueue(file);
            while (_files.Count > KeepFiles) TryDelete(_files.Dequeue());
        }
        return file;
    }

    static bool HasPicture(string file) => File.Exists(file) && new FileInfo(file).Length > 0;

    /// <summary>Deletes the frames this grabber made, then the folder only if that left it empty (non-recursive): it
    /// can never remove anything else, even if a folder of the same name was left by an earlier process.</summary>
    public void Dispose()
    {
        lock (_files)
            while (_files.Count > 0) TryDelete(_files.Dequeue());
        if (IsReparsePoint(_dir)) return;   // a junction: not ours to remove
        try { Directory.Delete(_dir, recursive: false); } catch (Exception) { /* not empty or in use: leave it */ }
    }

    static int _staleSwept;
    static readonly System.Text.RegularExpressions.Regex FrameFile = new(@"^f\d+\.bmp$");
    static readonly System.Text.RegularExpressions.Regex FramesDir = new(@"^reelkeeper-frames-(\d+)$");

    /// <summary>Once per process: removes reelkeeper-frames-&lt;pid&gt; folders left by crashed sessions, but only a folder
    /// whose process is gone and which holds nothing but this grabber's own f&lt;n&gt;.bmp files (no subfolders).
    /// Files first, then the folder non-recursively. Best effort; never throws.</summary>
    public static int RemoveStaleFolders(string? tempRoot = null)
    {
        int removed = 0;
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(tempRoot ?? Path.GetTempPath(), "reelkeeper-frames-*"))
            {
                var m = FramesDir.Match(Path.GetFileName(dir));
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out int pid) || pid == Environment.ProcessId) continue;
                if (IsReparsePoint(dir)) continue;  // a junction or link with our name: it points somewhere else
                if (ProcessAlive(pid)) continue;   // another running Reelkeeper: its frames are in use
                if (Directory.EnumerateDirectories(dir).Any()) continue;
                var files = Directory.EnumerateFiles(dir).ToList();
                if (files.Any(f => !FrameFile.IsMatch(Path.GetFileName(f)))) continue;   // not only ours: leave it
                foreach (var f in files) TryDelete(f);
                try { Directory.Delete(dir, recursive: false); removed++; } catch (Exception) { /* in use */ }
            }
        }
        catch (Exception) { /* temp folder unreadable: nothing to do */ }
        return removed;
    }

    static bool IsReparsePoint(string dir)
    {
        try { return File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception) { return true; }   // can't tell: treat as not ours
    }

    static bool ProcessAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (Exception) { return false; }   // no such process (HasExited throws only for protected system processes)
    }

    static void TryDelete(string p) { try { File.Delete(p); } catch (Exception) { /* best effort */ } }
}
