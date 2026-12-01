using System.Collections.Concurrent;
using System.Diagnostics;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

/// <summary>NF-N-003: importing 1,000 clips makes them browsable with thumbnails within 5 minutes (skim strips may
/// still be generating; this test waits for them too, which is the stricter measurement).
/// The 1,000 files are real recordings: each is a stream-copy remux of one of the daily fixtures with its own
/// metadata, so every file is distinct to the importer (own fingerprint) and every preview is real ffmpeg work.
/// Preparing the files is NOT part of the measured time.</summary>
public class ImportScaleTests(Xunit.Abstractions.ITestOutputHelper output)
{
    const int Count = 1000;

    static string Ffmpeg()
    {
        var dir = Environment.GetEnvironmentVariable("REELKEEPER_FFMPEG_DIR");
        if (string.IsNullOrEmpty(dir) && Directory.Exists(@"C:\ProgramData\chocolatey\bin")) dir = @"C:\ProgramData\chocolatey\bin";
        var exe = dir is null ? "ffmpeg" : Path.Combine(dir, "ffmpeg.exe");
        return exe;
    }

    [PerfFact("NF-N-003")]
    public void ThousandClipsAreBrowsableWithThumbnailsInUnderFiveMinutes()
    {
        var sources = Directory.GetFiles(TestEnv.FixturesDir, "DAY_*.MOV", SearchOption.AllDirectories).OrderBy(p => p).ToList();
        Assert.True(sources.Count >= 30, $"need the daily fixtures (found {sources.Count})");
        using var videos = new TestEnv.TempDir("dr-scale");
        var ffmpeg = Ffmpeg();
        var failures = new ConcurrentBag<string>();
        var prep = Stopwatch.StartNew();
        Parallel.For(0, Count, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
        {
            var dest = videos.Combine($"clip{i:0000}.mov");
            var r = TestEnv.Run(ffmpeg, new[] { "-v", "error", "-y", "-i", sources[i % sources.Count], "-c", "copy",
                "-metadata", $"comment=scale test {i}", dest }, timeoutMs: 60_000);
            if (r.ExitCode != 0 || !File.Exists(dest)) failures.Add($"{i}: {r.Stderr}");
        });
        Assert.True(failures.IsEmpty, $"could not prepare {failures.Count} files: {failures.FirstOrDefault()}");
        output.WriteLine($"prepared {Count} files in {prep.Elapsed.TotalSeconds:0} s (not measured)");

        using var cat = new Cat();
        cat.Create();
        var sw = Stopwatch.StartNew();
        // without --no-wait the command returns only when every preview (thumbnail and strip) is made
        var r = cat.Run(TimeSpan.FromMinutes(12), "import", videos.Path, "--json", "--quiet");
        var total = sw.Elapsed;
        Assert.True(r.ExitCode == 0, $"the import exited {r.ExitCode}: {Cat.Trim(r.All)}");
        using var doc = r.Json();
        Assert.Equal(Count, doc.RootElement.GetProperty("Report").GetProperty("Added").GetInt32());
        Assert.Equal(Count, cat.Total());
        var previews = Path.Combine(cat.Folder, "previews");
        var thumbs = Directory.GetFiles(previews, "*.jpg").Count(f => !f.EndsWith(".strip.jpg", StringComparison.OrdinalIgnoreCase));
        var strips = Directory.GetFiles(previews, "*.strip.jpg").Length;
        output.WriteLine($"import + all previews: {total.TotalSeconds:0.0} s for {Count} clips ({thumbs} thumbnails, {strips} strips); limit 300 s");
        Assert.True(thumbs == Count, $"{thumbs} of {Count} clips have a thumbnail");
        Assert.True(total < TimeSpan.FromMinutes(5), $"importing {Count} clips with thumbnails took {total.TotalSeconds:0} s (limit 300 s)");
    }
}
