using Reelkeeper.Catalog;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Testing;

namespace Reelkeeper.Catalog.Tests;

/// <summary>A fresh temp catalog per test, plus helpers to add clips directly through the store.</summary>
public abstract class CatalogTestBase : IDisposable
{
    protected readonly string Dir = Path.Combine(Path.GetTempPath(), "reelkeeper-cat-" + Guid.NewGuid().ToString("N")[..10]);
    protected readonly FakeClock Clock = new(new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc));
    protected readonly SqliteCatalogFactory Factory;
    protected readonly ICatalogStore Store;

    protected CatalogTestBase()
    {
        Factory = new SqliteCatalogFactory(Clock);
        Store = Factory.Create(Dir);
    }

    public virtual void Dispose()
    {
        Store.Dispose();
        try { Directory.Delete(Dir, recursive: true); } catch (IOException) { /* best effort */ }
        GC.SuppressFinalize(this);
    }

    private int seq;

    /// <summary>Adds a clip at E:\{folder}\{name} captured at the given local time.</summary>
    protected ClipId AddClip(string folder, string name, DateTime capturedLocal, double seconds = 10, string? make = null,
                             string? model = null, string volume = "VOL-E")
    {
        var path = $@"E:\{folder}\{name}";
        return Store.AddClip(new NewClip
        {
            Location = new FileLocation(volume, $@"{folder}\{name}".ToLowerInvariant(), path),
            Folder = $@"E:\{folder}",
            FileSize = 1000 + seq,
            FileModifiedUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Fingerprint = $"v1:{1000 + seq}:hash{seq++}:{(long)(seconds * 1000)}",
            Captured = CaptureTime.FromLocal(capturedLocal, 60, CaptureSource.QuickTimeCreationDate),
            Media = FakeMediaProbe.Video(TimeSpan.FromSeconds(seconds), make: make, model: model),
            ImportedAtUtc = Clock.UtcNow.AddSeconds(seq),
        });
    }

    protected ItemId Item(ClipId c) => Store.ItemOfClip(c);

    protected List<ItemId> Ids(Scope scope, ItemFilter? filter = null) => [.. Store.QueryIds(scope, filter ?? ItemFilter.None)];
}
