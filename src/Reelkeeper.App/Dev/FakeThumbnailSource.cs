#if DEBUG
// PROTOTYPE ONLY (Bobby): draws gradient thumbnails and skim strips from the clip id, so the grid and skimming can be
// built and tested before Dale's preview store exists. Delete with FakeCatalog.cs (the real one reads IPreviewStore files).
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Reelkeeper.App.Services;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Dev;

public sealed class FakeThumbnailSource : IThumbnailSource
{
    public event EventHandler<ClipId>? PreviewReady { add { } remove { } }

    private static (byte r, byte g, byte b) Hsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360 / 60; var c = v * s; var x = c * (1 - Math.Abs(h % 2 - 1)); var m = v - c;
        (double r, double g, double b) = h switch { < 1 => (c, x, 0.0), < 2 => (x, c, 0.0), < 3 => (0.0, c, x), < 4 => (0.0, x, c), < 5 => (x, 0.0, c), _ => (c, 0.0, x) };
        return ((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
    }

    private static Bitmap Make(int w, int h, Func<int, int, (byte r, byte g, byte b)> px)
    {
        var data = new int[w * h];
        for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) { var (r, g, b) = px(x, y); data[y * w + x] = unchecked((int)(0xFF000000u | (uint)(r << 16) | (uint)(g << 8) | b)); }
        var bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = bmp.Lock();
        Marshal.Copy(data, 0, fb.Address, data.Length);
        return bmp;
    }

    public Task<Bitmap?> LoadThumbnailAsync(ClipId clip, CancellationToken ct)
    {
        var hue = clip.Value * 37 % 360;
        var bmp = Make(320, 180, (x, y) =>
        {
            var t = (x / 320.0 + y / 180.0) / 2;
            var (r, g, b) = Hsv(hue + t * 40, 0.55, 0.30 + 0.45 * (1 - t));
            // a "horizon" and a sun, so thumbnails look like footage at a glance
            if (y > 120) { r = (byte)(r * 0.6); g = (byte)(g * 0.6); b = (byte)(b * 0.6); }
            var dx = x - 220; var dy = y - 60; if (dx * dx + dy * dy < 420) return (240, 220, 170);
            return (r, g, b);
        });
        return Task.FromResult<Bitmap?>(bmp);
    }

    public Task<SkimStrip?> LoadSkimAsync(ClipId clip, CancellationToken ct)
    {
        const int frames = 20, fw = 160, fh = 90;
        var hue = clip.Value * 37 % 360;
        var bmp = Make(frames * fw, fh, (x, y) =>
        {
            var f = x / fw; var lx = x % fw;
            var (r, g, b) = Hsv(hue + f * 9, 0.55, 0.30 + 0.45 * (1 - (lx / (double)fw + y / (double)fh) / 2));
            var sunX = 20 + f * 6; var dx = lx - sunX; var dy = y - 30; if (dx * dx + dy * dy < 110) return (240, 220, 170);   // the sun moves across the frames
            return (r, g, b);
        });
        return Task.FromResult<SkimStrip?>(new SkimStrip(bmp, frames));
    }
}
#endif
