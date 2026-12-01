// Project Reelkeeper: IThumbnailer over ffmpeg (owner: Dale). SDD 4.3, 4.11; BRW-F-001/002/005.
// - Thumbnail: one 320 px wide JPEG. With no poster time set, the first non-black frame from 10% in:
//   candidates 10%, 20%, ... 90%; a frame is "black" when its mean luma (signalstats YAVG, TV range,
//   black = 16) is 24 or less. If every candidate is dark, the brightest is kept.
// - Skim strip: N frames evenly spaced, 160 px wide each, tiled in ONE row, so frame i is at x = i * 160.
//   Clips longer than 2 minutes decode key frames only (fast; still evenly spaced).
// ffmpeg applies the file's rotation itself, so previews are upright. Outputs are written to a temp
// file and moved into place, so a reader never sees half a JPEG.
using System.Globalization;
using System.Text.RegularExpressions;
using Reelkeeper.Core.Abstractions;

namespace Reelkeeper.Media;

public sealed partial class FfmpegThumbnailer(string? ffmpegPath = null, TimeSpan? timeout = null) : IThumbnailer
{
    public const int ThumbWidth = 320, StripFrameWidth = 160;
    const double DarkLuma = 24;
    readonly Lazy<string> exe = new(() => ffmpegPath ?? ToolLocator.Find("ffmpeg"));

    public async Task<TimeSpan> MakeThumbnailAsync(string videoPath, TimeSpan duration, TimeSpan? at, string outputPath,
                                                   CancellationToken cancellationToken)
    {
        if (at is { } fixedAt)
        {
            var t = Clamp(fixedAt, duration);
            var (ok, _) = await FrameAsync(videoPath, t, outputPath, cancellationToken).ConfigureAwait(false);
            if (!ok) throw new IOException($"could not make a thumbnail at {t} of {videoPath}");
            return t;
        }
        double best = -1;
        TimeSpan bestAt = TimeSpan.Zero;
        string? bestTmp = null;
        try
        {
            for (int pct = 10; pct <= 90; pct += 10)
            {
                var t = Clamp(duration * (pct / 100.0), duration);
                var tmp = outputPath + $".cand{pct}.tmp.jpg";
                var (ok, luma) = await FrameAsync(videoPath, t, tmp, cancellationToken, publish: false).ConfigureAwait(false);
                if (!ok) { TryDelete(tmp); continue; }
                if (luma > best)
                {
                    if (bestTmp != null) TryDelete(bestTmp);
                    best = luma; bestAt = t; bestTmp = tmp;
                }
                else TryDelete(tmp);
                if (luma > DarkLuma) break;
            }
            if (bestTmp == null)   // no candidate decoded (very short clip?): try the first frame
            {
                var (ok, _) = await FrameAsync(videoPath, TimeSpan.Zero, outputPath, cancellationToken).ConfigureAwait(false);
                if (!ok) throw new IOException("could not decode any frame of " + videoPath);
                return TimeSpan.Zero;
            }
            Publish(bestTmp, outputPath);
            bestTmp = null;
            return bestAt;
        }
        finally { if (bestTmp != null) TryDelete(bestTmp); }
    }

    public async Task MakeSkimStripAsync(string videoPath, TimeSpan duration, int frames, string outputPath,
                                         CancellationToken cancellationToken)
    {
        if (frames < 1) throw new ArgumentOutOfRangeException(nameof(frames));
        double secs = Math.Max(0.04, duration.TotalSeconds);
        string rate = (frames / secs).ToString("0.######", CultureInfo.InvariantCulture);
        var tmp = outputPath + ".tmp.jpg";
        var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-y" };
        if (duration > TimeSpan.FromMinutes(2)) args.AddRange(["-skip_frame", "nokey"]);
        // half a step in, so the frames sit in the middle of N equal slices
        args.AddRange(["-ss", (secs / frames / 2).ToString("0.###", CultureInfo.InvariantCulture), "-i", videoPath,
                       "-an", "-sn", "-vf", $"fps={rate},scale={StripFrameWidth}:-2,tile={frames}x1",
                       "-frames:v", "1", "-q:v", "5", "-f", "image2", tmp]);
        var r = await ToolRunner.RunAsync(exe.Value, args, timeout, cancellationToken).ConfigureAwait(false);
        if (r.TimedOut || r.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
        {
            TryDelete(tmp);
            throw new IOException($"skim strip failed for {videoPath}: {(r.TimedOut ? "timed out" : r.StdErr.Trim())}");
        }
        Publish(tmp, outputPath);
    }

    // One frame at t, 320 px wide, plus its mean luma.
    async Task<(bool Ok, double Luma)> FrameAsync(string videoPath, TimeSpan t, string outputPath, CancellationToken ct,
                                                  bool publish = true)
    {
        var tmp = publish ? outputPath + ".tmp.jpg" : outputPath;
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "info", "-y",
            "-ss", t.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture), "-i", videoPath,
            "-an", "-sn", "-frames:v", "1",
            "-vf", $"scale={ThumbWidth}:-2,signalstats,metadata=print:key=lavfi.signalstats.YAVG",
            "-q:v", "4", "-f", "image2", tmp,
        };
        var r = await ToolRunner.RunAsync(exe.Value, args, timeout, ct).ConfigureAwait(false);
        if (r.TimedOut || r.ExitCode != 0 || !File.Exists(tmp) || new FileInfo(tmp).Length == 0)
        {
            TryDelete(tmp);
            return (false, 0);
        }
        var m = YavgRe().Match(r.StdErr);
        double luma = m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 128;
        if (publish) Publish(tmp, outputPath);
        return (true, luma);
    }
    [GeneratedRegex(@"lavfi\.signalstats\.YAVG=([\d.]+)")]
    private static partial Regex YavgRe();

    static TimeSpan Clamp(TimeSpan t, TimeSpan duration)
    {
        var max = duration - TimeSpan.FromMilliseconds(100);
        if (max < TimeSpan.Zero) max = TimeSpan.Zero;
        return t < TimeSpan.Zero ? TimeSpan.Zero : t > max ? max : t;
    }

    static void Publish(string tmp, string final)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(final))!);
        File.Move(tmp, final, overwrite: true);
    }

    static void TryDelete(string p) { try { File.Delete(p); } catch (Exception) { /* best effort */ } }
}
