using Reelkeeper.Catalog;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.Testing;

namespace Reelkeeper.Core.Tests;

/// <summary>Core services over a real temp SQLite catalog, the fake file system and the fake probe.</summary>
public abstract class ServiceTestBase : IDisposable
{
    protected readonly string Dir = Path.Combine(Path.GetTempPath(), "reelkeeper-svc-" + Guid.NewGuid().ToString("N")[..10]);
    protected readonly FakeClock Clock = new(new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc), TimeSpan.FromHours(-8));
    protected readonly FakeFileSystem Fs = new();
    protected readonly FakeMediaProbe Probe = new();
    protected readonly FakePreviewQueue Previews = new();
    protected readonly CatalogEvents Events = new();
    protected readonly List<CatalogChange> Changes = [];
    protected readonly CatalogService Catalog;
    protected readonly ImportService Import;
    protected readonly ClipService Clips;
    protected readonly OrganizeService Organize;
    protected readonly MomentService Moments;
    protected readonly CollectionService Collections;
    protected readonly SearchService Search;
    protected readonly ExportService Export;

    protected ServiceTestBase()
    {
        Events.Changed += Changes.Add;
        Catalog = new CatalogService(new SqliteCatalogFactory(Clock), Events, Clock,
                                     _ => new CatalogPreviews(new NoPreviews(), Previews));
        Catalog.Create(Dir);
        Import = new ImportService(Catalog, Events, Fs, Probe, Clock);
        Clips = new ClipService(Catalog, Events, Fs);
        Organize = new OrganizeService(Catalog, Events);
        Moments = new MomentService(Catalog, Events);
        Collections = new CollectionService(Catalog, Events);
        Search = new SearchService(Catalog, Events);
        Export = new ExportService(Catalog, Events, Fs, Clock);
    }

    public virtual void Dispose()
    {
        Catalog.Dispose();
        try { Directory.Delete(Dir, recursive: true); } catch (IOException) { }
        GC.SuppressFinalize(this);
    }

    protected ICatalogStore Store => Catalog.Require();

    /// <summary>A video file on the fake file system that the fake probe knows.</summary>
    protected void Video(string path, double seconds, DateTime? capturedLocal, int size = 5000, DateTime? mtimeUtc = null,
                         string? fingerprint = null)
    {
        Fs.AddFile(path, size, mtimeUtc);
        var media = FakeMediaProbe.Video(TimeSpan.FromSeconds(seconds),
            capturedLocal is { } c ? CaptureTime.FromLocal(c, -480, CaptureSource.QuickTimeCreationDate) : null);
        Probe.Add(path, media with { Fingerprint = fingerprint ?? $"v1:{size}:{Path.GetFileName(path)}:{seconds}" });
    }

    protected Task<ImportReport> ImportAsync(string folder, ImportOptions? options = null, CancellationToken ct = default)
        => Import.ImportAsync(folder, options ?? ImportOptions.Default, null, ct);

    protected List<ItemSummary> All() => [.. Search.Query(new ItemQuery { Count = 1000 }).Items];

    private sealed class NoPreviews : IPreviewStore
    {
        public string? ThumbnailPath(ClipId clip) => null;
        public string? MomentThumbnailPath(MomentId moment) => null;
        public (string Path, int Frames)? SkimStrip(ClipId clip) => null;
        public event Action<ClipId>? PreviewReady { add { } remove { } }
    }
}
