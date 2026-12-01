// Integration tests on the real FFmpeg and the generated fixtures (owner: Dale). SDD 4.3, 4.11, 9.
// These NEVER skip: with no ffmpeg/ffprobe or no fixtures they FAIL with how to fix it (a skip would count
// as missing in test-all anyway). Fixtures: tools/fixtures/make-fixtures.ps1 -> tools/fixtures/out.
// The fixture files are only read; a test proves they're byte-identical afterwards (CAT-F-003).
using System.Security.Cryptography;
using System.Text.Json;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Media.Probe;
using Reelkeeper.Testing;
using Reelkeeper.TestKit;

namespace Reelkeeper.Media.Tests;

public sealed class FixtureSet
{
    public string Dir { get; }
    public string RelinkDir { get; }
    public JsonElement Manifest { get; }
    public string Ffprobe { get; }
    public string Ffmpeg { get; }

    public FixtureSet()
    {
        Dir = TestEnv.FixturesDir;
        RelinkDir = Path.Combine(Path.GetDirectoryName(Dir.TrimEnd('\\', '/'))!, "out-relink");
        var man = Path.Combine(Dir, "manifest.json");
        if (!File.Exists(man))
            throw new InvalidOperationException($"fixtures missing ({man}): run tools\\fixtures\\make-fixtures.ps1");
        Manifest = JsonDocument.Parse(File.ReadAllText(man)).RootElement.Clone();
        Ffprobe = ToolLocator.Find("ffprobe");   // throws ToolNotFoundException with the fix
        Ffmpeg = ToolLocator.Find("ffmpeg");
    }

    public IEnumerable<(string Path, bool Broken, JsonElement Expect)> Files() =>
        Manifest.GetProperty("files").EnumerateArray().Select(f =>
            (System.IO.Path.Combine(Dir, f.GetProperty("path").GetString()!), f.GetProperty("broken").GetBoolean(),
             f.GetProperty("expect")));
}

public class FixtureTests(FixtureSet fx) : IClassFixture<FixtureSet>
{
    static readonly TimeSpan Offset = TimeSpan.FromHours(-8);
    readonly FakeClock clock = new(DateTime.UtcNow, Offset);

    static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? D(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    static readonly Dictionary<string, CaptureSource> Src = new()
    {
        ["quicktime_creationdate"] = CaptureSource.QuickTimeCreationDate, ["creation_time"] = CaptureSource.CreationTime,
        ["filename"] = CaptureSource.FileName, ["file_mtime"] = CaptureSource.FileMtime,
    };

    [IntegFact("META-F-001,META-F-002,CAT-F-005")]
    public async Task EveryFixtureProbesToItsExpectedValues()
    {
        var probe = new FfprobeMediaProbe(clock, fx.Ffprobe);
        var problems = new List<string>();
        int n = 0;
        foreach (var (path, broken, e) in fx.Files())
        {
            n++;
            var name = Path.GetFileName(path);
            var r = await probe.ProbeAsync(path, CancellationToken.None);
            if (broken) { if (r.Ok) problems.Add($"{name}: broken file probed as OK"); continue; }
            if (!r.Ok) { problems.Add($"{name}: {r.Error}"); continue; }
            var m = r.Media!;
            var c = m.Captured!.Value;
            DateTime want = S(e, "captured_local") is { } loc ? DateTime.Parse(loc)
                : DateTime.SpecifyKind(DateTime.Parse(S(e, "captured_utc")!, null,
                      System.Globalization.DateTimeStyles.AdjustToUniversal) + Offset, DateTimeKind.Unspecified);
            if (S(e, "captured_src") == "file_mtime")   // the file time is local on the generating PC
                want = DateTime.SpecifyKind(File.GetLastWriteTimeUtc(path) + Offset, DateTimeKind.Unspecified);
            void Check(bool ok, string what) { if (!ok) problems.Add($"{name}: {what}"); }
            Check(c.Local == want, $"captured {c.Local:s}, expected {want:s}");
            Check(c.Source == Src[S(e, "captured_src")!], $"source {c.Source}");
            Check(c.OffsetMinutes == (int?)D(e, "captured_offset_min"), $"offset {c.OffsetMinutes}");
            Check(m.Location?.Latitude == D(e, "lat") && m.Location?.Longitude == D(e, "lon"), $"gps {m.Location}");
            Check(m.CameraMake == S(e, "make") && m.CameraModel == S(e, "model"), $"camera {m.CameraMake}/{m.CameraModel}");
            Check(m.Width == D(e, "width") && m.Height == D(e, "height"), $"size {m.Width}x{m.Height}");
            Check(m.Codec == S(e, "codec"), $"codec {m.Codec}");
            Check(Math.Abs(m.Duration.TotalSeconds - D(e, "duration_s")!.Value) < 0.2, $"duration {m.Duration}");
            Check(Math.Abs(m.Fps - D(e, "fps")!.Value) < 0.01, $"fps {m.Fps}");
            Check(m.Fingerprint.StartsWith("v1:", StringComparison.Ordinal), "fingerprint");
        }
        Assert.True(n > 80, $"only {n} fixtures in the manifest");
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [IntegFact("CAT-F-005")]
    public async Task AMissingFileIsAnErrorNotAnException()
    {
        var r = await new FfprobeMediaProbe(clock, fx.Ffprobe).ProbeAsync(Path.Combine(fx.Dir, "no-such.mp4"), default);
        Assert.False(r.Ok);
        Assert.Contains("not found", r.Error);
    }

    [IntegFact("CAT-F-006")]
    public async Task FingerprintMatchesForTheSameBytesAndDiffersForOthers()
    {
        var probe = new FfprobeMediaProbe(clock, fx.Ffprobe);
        async Task<string> Fp(string p) => (await probe.ProbeAsync(p, default)).Media!.Fingerprint;
        var a = await Fp(Path.Combine(fx.Dir, "IMG_0101.MOV"));
        Assert.Equal(a, await Fp(Path.Combine(fx.RelinkDir, "dup", "IMG_0101 (copy).MOV")));
        Assert.NotEqual(a, await Fp(Path.Combine(fx.Dir, "IMG_0102.MOV")));
        Assert.NotEqual(await Fp(Path.Combine(fx.RelinkDir, "changed", "v1", "clip.mp4")),
                        await Fp(Path.Combine(fx.RelinkDir, "changed", "v2", "clip.mp4")));
    }

    [IntegFact("BRW-F-001,BRW-F-005")]
    public async Task DefaultPosterSkipsBlackFramesAndAChosenPosterIsUsed()
    {
        using var tmp = new TestEnv.TempDir();
        var th = new FfmpegThumbnailer(fx.Ffmpeg);
        var video = Path.Combine(fx.Dir, "black_start.mp4");
        var at = await th.MakeThumbnailAsync(video, TimeSpan.FromSeconds(6), null, tmp.Combine("a.jpg"), default);
        Assert.Equal(2.4, at.TotalSeconds, 1);
        Assert.True(new FileInfo(tmp.Combine("a.jpg")).Length > 1000);
        var chosen = await th.MakeThumbnailAsync(video, TimeSpan.FromSeconds(6), TimeSpan.FromSeconds(5), tmp.Combine("b.jpg"), default);
        Assert.Equal(5, chosen.TotalSeconds, 1);
        Assert.Equal((320, 180), JpegSize(tmp.Combine("b.jpg")));
        Assert.Empty(Directory.GetFiles(tmp.Path, "*.tmp*"));
    }

    [IntegFact("BRW-F-002")]
    public async Task SkimStripIsOneRowOfTwentyFrames()
    {
        using var tmp = new TestEnv.TempDir();
        await new FfmpegThumbnailer(fx.Ffmpeg).MakeSkimStripAsync(Path.Combine(fx.Dir, "IMG_0104.MOV"),
            TimeSpan.FromSeconds(3), 20, tmp.Combine("s.jpg"), default);
        var (w, h) = JpegSize(tmp.Combine("s.jpg"));
        Assert.Equal(20 * 160, w);
        Assert.Equal(284, h);   // the rotated (portrait) clip: 160 wide frames are 284 high
    }

    [IntegFact("BRW-F-001,BRW-F-002")]
    public async Task PreviewQueueMakesThumbnailsAndStripsAndReportsIdle()
    {
        using var tmp = new TestEnv.TempDir();
        var store = new PreviewStore(tmp.Combine("previews"));
        var ready = new List<ClipId>();
        store.PreviewReady += id => { lock (ready) ready.Add(id); };
        using var q = new PreviewQueue(new FfmpegThumbnailer(fx.Ffmpeg), store, workers: 2);
        string[] names = ["IMG_0101.MOV", "PXL_20210704_091500123.mp4", "holiday.mkv", "nodate.avi"];
        for (int i = 0; i < names.Length; i++)
            q.Enqueue(new PreviewRequest(new ClipId(i + 1), Path.Combine(fx.Dir, names[i]), TimeSpan.FromSeconds(2), null));
        q.Prioritize([new ClipId(4)]);
        await q.WhenIdleAsync(new CancellationTokenSource(TimeSpan.FromSeconds(120)).Token);
        Assert.Equal(0, q.Pending);
        for (int i = 1; i <= names.Length; i++)
        {
            Assert.NotNull(store.ThumbnailPath(new ClipId(i)));
            Assert.Equal(20, store.SkimStrip(new ClipId(i))!.Value.Frames);
        }
        Assert.Equal(names.Length, ready.Count);
    }

    [IntegFact("CAT-F-003")]
    public async Task ProbingAndPreviewsNeverModifyTheVideoFiles()
    {
        var files = new[] { "IMG_0101.MOV", "GX010123.MP4", "holiday.mkv" }.Select(n => Path.Combine(fx.Dir, n)).ToArray();
        var before = files.Select(f => (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), File.GetLastWriteTimeUtc(f))).ToArray();
        using var tmp = new TestEnv.TempDir();
        var probe = new FfprobeMediaProbe(clock, fx.Ffprobe);
        var th = new FfmpegThumbnailer(fx.Ffmpeg);
        foreach (var f in files)
        {
            await probe.ProbeAsync(f, default);
            await th.MakeThumbnailAsync(f, TimeSpan.FromSeconds(2), null, tmp.Combine("t.jpg"), default);
            await th.MakeSkimStripAsync(f, TimeSpan.FromSeconds(2), 20, tmp.Combine("s.jpg"), default);
        }
        var after = files.Select(f => (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), File.GetLastWriteTimeUtc(f))).ToArray();
        Assert.Equal(before, after);
    }

    // width/height from a baseline or progressive JPEG's SOF marker
    static (int, int) JpegSize(string path)
    {
        var b = File.ReadAllBytes(path);
        for (int i = 2; i + 9 < b.Length;)
        {
            if (b[i] != 0xFF) { i++; continue; }
            byte marker = b[i + 1];
            int len = (b[i + 2] << 8) | b[i + 3];
            if (marker is 0xC0 or 0xC1 or 0xC2)
                return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
            i += 2 + len;
        }
        throw new InvalidDataException("no SOF in " + path);
    }
}
