using Avalonia.Media.Imaging;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Services;

public sealed record SkimStrip(Bitmap Image, int Frames);

/// <summary>Where thumbnails and skim strips come from (Reelkeeper.Media previews in the real app, generated ones in the prototype).</summary>
public interface IThumbnailSource
{
    Task<Bitmap?> LoadThumbnailAsync(ClipId clip, CancellationToken ct);
    Task<SkimStrip?> LoadSkimAsync(ClipId clip, CancellationToken ct);
    /// <summary>A preview for this clip was just made: drop what is cached and reload.</summary>
    event EventHandler<ClipId>? PreviewReady;
}

/// <summary>An LRU cache in front of an IThumbnailSource: decode once, keep the last few hundred, never block the UI thread.</summary>
public sealed class ThumbnailCache
{
    private readonly IThumbnailSource _source;
    private readonly int _capacity, _skimCapacity;
    private readonly Dictionary<ClipId, LinkedListNode<(ClipId Id, Bitmap Bmp)>> _thumbs = new();
    private readonly LinkedList<(ClipId Id, Bitmap Bmp)> _thumbOrder = new();
    private readonly Dictionary<ClipId, LinkedListNode<(ClipId Id, SkimStrip Strip)>> _skims = new();
    private readonly LinkedList<(ClipId Id, SkimStrip Strip)> _skimOrder = new();
    private readonly Dictionary<ClipId, Task<Bitmap?>> _thumbLoading = new();
    private readonly Dictionary<ClipId, Task<SkimStrip?>> _skimLoading = new();
    private readonly object _gate = new();

    public event EventHandler<ClipId>? PreviewReady;

    public ThumbnailCache(IThumbnailSource source, int capacity = 800, int skimCapacity = 40)
    {
        _source = source; _capacity = capacity; _skimCapacity = skimCapacity;
        source.PreviewReady += (_, id) => { Drop(id); PreviewReady?.Invoke(this, id); };
    }

    public Bitmap? TryGetThumbnail(ClipId id)
    {
        lock (_gate)
        {
            if (!_thumbs.TryGetValue(id, out var n)) return null;
            _thumbOrder.Remove(n); _thumbOrder.AddFirst(n);
            return n.Value.Bmp;
        }
    }

    public Task<Bitmap?> GetThumbnailAsync(ClipId id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_thumbs.TryGetValue(id, out var n)) return Task.FromResult<Bitmap?>(n.Value.Bmp);
            if (_thumbLoading.TryGetValue(id, out var running)) return running;
            var t = LoadThumbAsync(id, ct);
            _thumbLoading[id] = t;
            return t;
        }
    }

    private async Task<Bitmap?> LoadThumbAsync(ClipId id, CancellationToken ct)
    {
        try
        {
            var bmp = await Task.Run(() => _source.LoadThumbnailAsync(id, ct), CancellationToken.None).ConfigureAwait(false);
            lock (_gate)
            {
                _thumbLoading.Remove(id);
                if (bmp is null) return null;
                var node = _thumbOrder.AddFirst((id, bmp));
                _thumbs[id] = node;
                while (_thumbOrder.Count > _capacity) { _thumbs.Remove(_thumbOrder.Last!.Value.Id); _thumbOrder.RemoveLast(); }
            }
            return bmp;
        }
        catch { lock (_gate) _thumbLoading.Remove(id); return null; }
    }

    public Task<SkimStrip?> GetSkimAsync(ClipId id, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_skims.TryGetValue(id, out var n)) { _skimOrder.Remove(n); _skimOrder.AddFirst(n); return Task.FromResult<SkimStrip?>(n.Value.Strip); }
            if (_skimLoading.TryGetValue(id, out var running)) return running;
            var t = LoadSkimInnerAsync(id, ct);
            _skimLoading[id] = t;
            return t;
        }
    }

    private async Task<SkimStrip?> LoadSkimInnerAsync(ClipId id, CancellationToken ct)
    {
        try
        {
            var strip = await Task.Run(() => _source.LoadSkimAsync(id, ct), CancellationToken.None).ConfigureAwait(false);
            lock (_gate)
            {
                _skimLoading.Remove(id);
                if (strip is null) return null;
                var node = _skimOrder.AddFirst((id, strip));
                _skims[id] = node;
                while (_skimOrder.Count > _skimCapacity) { _skims.Remove(_skimOrder.Last!.Value.Id); _skimOrder.RemoveLast(); }
            }
            return strip;
        }
        catch { lock (_gate) _skimLoading.Remove(id); return null; }
    }

    public SkimStrip? TryGetSkim(ClipId id) { lock (_gate) return _skims.TryGetValue(id, out var n) ? n.Value.Strip : null; }

    private void Drop(ClipId id)
    {
        lock (_gate)
        {
            if (_thumbs.Remove(id, out var t)) _thumbOrder.Remove(t);
            if (_skims.Remove(id, out var s)) _skimOrder.Remove(s);
        }
    }
}
