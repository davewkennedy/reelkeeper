using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

/// <summary>Raises CatalogChange after committed writes (any thread; the App marshals to the UI).</summary>
public sealed class CatalogEvents : ICatalogEvents
{
    public event Action<CatalogChange>? Changed;
    public void Raise(CatalogChange change) => Changed?.Invoke(change);
}

/// <summary>The previews of one open catalog (made by the host when a catalog opens; SDD 4.11).</summary>
public sealed record CatalogPreviews(IPreviewStore Store, IPreviewQueue Queue) : IDisposable
{
    public void Dispose() => (Queue as IDisposable)?.Dispose();
}

/// <summary>
/// The open catalog (CAT-F-001). Other services reach the store through <see cref="Current"/>;
/// with none open they throw InvalidOperationException("no catalog is open").
/// </summary>
public sealed class CatalogService(ICatalogFactory factory, ICatalogEvents events, IClock clock,
                                   Func<CatalogInfo, CatalogPreviews>? previews = null) : ICatalogService, IDisposable
{
    private readonly List<string> recent = [];
    private CatalogPreviews? currentPreviews;
    private readonly object gate = new();

    public ICatalogStore? Current { get; private set; }
    public CatalogInfo? Info => Current?.Info;
    public IPreviewStore? Previews => currentPreviews?.Store;
    public IPreviewQueue? PreviewQueue => currentPreviews?.Queue;
    public IReadOnlyList<string> Recent { get { lock (gate) return [.. recent]; } }
    public event Action<CatalogInfo?>? CurrentChanged;

    /// <summary>Serializes access to the store (it isn't thread-safe): every service runs its store work under this.</summary>
    public object StoreGate { get; } = new();

    public string? Create(string folder)
    {
        var warning = factory.LocationWarning(folder);
        Switch(factory.Create(folder));
        return warning;
    }

    public CatalogInfo Open(string folderOrFile, bool readOnlyIfLocked = true)
    {
        Switch(factory.Open(folderOrFile, readOnlyIfLocked));
        return Current!.Info;
    }

    public void Close() => Switch(null);

    public string Backup()
    {
        var store = Require();
        var dest = Path.Combine(store.Info.Folder, CatalogInfo.BackupsFolderName, $"{clock.UtcNow:yyyyMMdd-HHmmss}.reelkeeper");
        lock (StoreGate) store.Backup(dest);
        return dest;
    }

    public ICatalogStore Require() => Current ?? throw new InvalidOperationException("no catalog is open");

    private void Switch(ICatalogStore? next)
    {
        lock (StoreGate)
        {
            currentPreviews?.Dispose();
            currentPreviews = null;
            Current?.Dispose();
            Current = next;
            if (next is not null)
            {
                if (previews is not null) currentPreviews = previews(next.Info);
                lock (gate)
                {
                    recent.RemoveAll(r => string.Equals(r, next.Info.Folder, StringComparison.OrdinalIgnoreCase));
                    recent.Insert(0, next.Info.Folder);
                    if (recent.Count > 10) recent.RemoveRange(10, recent.Count - 10);
                }
            }
        }
        CurrentChanged?.Invoke(next?.Info);
        events.Raise(CatalogChange.Of(ChangeKind.Catalog));
    }

    public void Dispose() => Switch(null);
}

/// <summary>Shared plumbing for services: the open store under its gate, and change events after writes.</summary>
public abstract class CatalogServiceBase(CatalogService catalog, ICatalogEvents events)
{
    protected CatalogService Catalog { get; } = catalog;
    protected ICatalogEvents Events { get; } = events;

    protected T Read<T>(Func<ICatalogStore, T> body)
    {
        var store = Catalog.Require();
        lock (Catalog.StoreGate) return body(store);
    }

    /// <summary>Runs a write in one transaction, then raises the change.</summary>
    protected T Write<T>(ChangeKind what, IReadOnlyCollection<ItemId>? items, Func<ICatalogStore, T> body)
    {
        var store = Catalog.Require();
        T result;
        lock (Catalog.StoreGate)
        {
            using var tx = store.Begin();
            result = body(store);
            tx.Commit();
        }
        Events.Raise(CatalogChange.Of(what, items));
        return result;
    }

    protected void Write(ChangeKind what, IReadOnlyCollection<ItemId>? items, Action<ICatalogStore> body)
        => Write(what, items, s => { body(s); return 0; });
}
