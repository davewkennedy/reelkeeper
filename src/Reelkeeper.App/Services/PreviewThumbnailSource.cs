using Avalonia.Media.Imaging;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Services;

/// <summary>Reads thumbnails and skim strips from the open catalog's preview store (previews/ in the catalog folder, SDD 4.11).</summary>
public sealed class PreviewThumbnailSource : IThumbnailSource
{
    private readonly ICatalogService _catalogs;
    private IPreviewStore? _hooked;

    public PreviewThumbnailSource(ICatalogService catalogs)
    {
        _catalogs = catalogs;
        _catalogs.CurrentChanged += _ => Hook();
        Hook();
    }

    public event EventHandler<ClipId>? PreviewReady;

    private void Hook()
    {
        if (_hooked != null) _hooked.PreviewReady -= OnReady;
        _hooked = _catalogs.Previews;
        if (_hooked != null) _hooked.PreviewReady += OnReady;
    }

    private void OnReady(ClipId clip) => PreviewReady?.Invoke(this, clip);

    public Task<Bitmap?> LoadThumbnailAsync(ClipId clip, CancellationToken ct)
        => Task.FromResult(TryLoad(_catalogs.Previews?.ThumbnailPath(clip)));

    public Task<SkimStrip?> LoadSkimAsync(ClipId clip, CancellationToken ct)
    {
        if (_catalogs.Previews?.SkimStrip(clip) is not { } s) return Task.FromResult<SkimStrip?>(null);
        var bmp = TryLoad(s.Path);
        return Task.FromResult<SkimStrip?>(bmp is null ? null : new SkimStrip(bmp, s.Frames));
    }

    private static Bitmap? TryLoad(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new Bitmap(fs);
        }
        catch (IOException) { return null; }      // being written right now: PreviewReady will fire again
        catch (ArgumentException) { return null; } // not a complete image yet
    }
}
