// Project Reelkeeper: IMediaProbe over ffprobe (owner: Dale). SDD 4.3, 4.11, 4.13.
// Never throws for a bad file (CAT-F-005): unreadable, unsupported, broken or timed-out files come back
// as ProbeResult.Failure with a short reason. Files are only opened for reading (CAT-F-003).
using System.Security.Cryptography;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Media.Probe;

namespace Reelkeeper.Media;

public sealed class FfprobeMediaProbe(IClock clock, string? ffprobePath = null, TimeSpan? timeout = null) : IMediaProbe
{
    readonly Lazy<string> exe = new(() => ffprobePath ?? ToolLocator.Find("ffprobe"));

    public async Task<ProbeResult> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        FileInfo fi;
        try
        {
            fi = new FileInfo(path);
            if (!fi.Exists) return ProbeResult.Failure("file not found");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ProbeResult.Failure("cannot read file: " + e.Message);
        }
        if (fi.Length == 0) return ProbeResult.Failure("empty file");

        ToolResult r;
        try
        {
            r = await ToolRunner.RunAsync(exe.Value,
                ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", "-i", path],
                timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (ToolNotFoundException) { throw; }   // a setup problem, not a bad file: surface it
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { return ProbeResult.Failure("ffprobe could not run: " + e.Message); }
        if (r.TimedOut) return ProbeResult.Failure("ffprobe timed out");
        if (r.ExitCode != 0) return ProbeResult.Failure("not a readable video: " + FirstLine(r.StdErr));
        ParsedProbe parsed;
        try
        {
            parsed = FfprobeParser.Parse(r.StdOut, fi.Name, fi.LastWriteTimeUtc, clock.UtcNow, clock.LocalOffsetAt);
        }
        catch (ProbeException e) { return ProbeResult.Failure(e.Message); }
        try
        {
            var fp = await Fingerprint.ComputeAsync(path, parsed.Media.Duration, cancellationToken).ConfigureAwait(false);
            return ProbeResult.Success(Fingerprint.Attach(parsed.Media, fp));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ProbeResult.Failure("cannot read file: " + e.Message);
        }
    }

    static string FirstLine(string s)
    {
        var line = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .FirstOrDefault() ?? "unknown error";
        return line.Length > 200 ? line[..200] : line;
    }
}

/// <summary>SDD 4.13: size + SHA-256 of the first and last 4 MB (the whole file when it's 8 MB or less) +
/// duration. "v1:&lt;size&gt;:&lt;sha256 hex&gt;:&lt;duration ms&gt;". Used to relink moved files and to spot
/// the same file at two paths.</summary>
public static class Fingerprint
{
    public const int Chunk = 4 * 1024 * 1024;

    public static async Task<string> ComputeAsync(string path, TimeSpan duration, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        long size = fs.Length;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 16];
        async Task HashRange(long from, long count)
        {
            fs.Seek(from, SeekOrigin.Begin);
            while (count > 0)
            {
                int n = await fs.ReadAsync(buf.AsMemory(0, (int)Math.Min(buf.Length, count)), ct).ConfigureAwait(false);
                if (n <= 0) break;
                sha.AppendData(buf, 0, n);
                count -= n;
            }
        }
        if (size <= 2L * Chunk) await HashRange(0, size).ConfigureAwait(false);
        else
        {
            await HashRange(0, Chunk).ConfigureAwait(false);
            await HashRange(size - Chunk, Chunk).ConfigureAwait(false);
        }
        return $"v1:{size}:{Convert.ToHexStringLower(sha.GetHashAndReset())}:{(long)duration.TotalMilliseconds}";
    }

    /// <summary>The probe result with its fingerprint set.</summary>
    public static Reelkeeper.Core.Model.MediaInfo Attach(Reelkeeper.Core.Model.MediaInfo media, string fingerprint) =>
        media with { Fingerprint = fingerprint };
}
