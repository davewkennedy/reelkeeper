using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Reelkeeper.App.Services;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Controls;

/// <summary>
/// One grid cell, drawn directly (a few hundred of these scroll smoothly; a stack of controls per cell would not):
/// thumbnail, duration, rating, flag, label, selection, and skimming: moving the pointer across the thumbnail shows the
/// clip's frames in turn (BRW-F-002) from its pre-rendered skim strip. DataContext is the ItemTileViewModel.
/// </summary>
public sealed class ClipTile : Control
{
    public static readonly StyledProperty<GridViewModel?> GridProperty = AvaloniaProperty.Register<ClipTile, GridViewModel?>(nameof(Grid));
    public GridViewModel? Grid { get => GetValue(GridProperty); set => SetValue(GridProperty, value); }

    private static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#241F1B"));
    private static readonly IBrush BgSel = new SolidColorBrush(Color.Parse("#3B2519"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#A59B8F"));
    private static readonly IBrush Faint = new SolidColorBrush(Color.Parse("#5C554C"));
    private static readonly IBrush TextB = new SolidColorBrush(Color.Parse("#EEE8E0"));
    private static readonly IBrush Accent = new SolidColorBrush(Color.Parse("#E8793A"));
    private static readonly IBrush Shade = new SolidColorBrush(Color.Parse("#B0120F0C"));
    private static readonly IBrush Dim = new SolidColorBrush(Color.Parse("#99000000"));
    private static readonly IBrush Placeholder = new SolidColorBrush(Color.Parse("#2E2822"));
    private static readonly Pen SelPen = new(Accent, 2);
    private static readonly Pen ActivePen = new(new SolidColorBrush(Color.Parse("#F5A97C")), 2);
    private static readonly Typeface Face = new("Inter, Segoe UI, sans-serif");
    private static readonly Typeface FaceBold = new("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.SemiBold);
    private static readonly IBrush[] LabelBrushes =
    {
        Brushes.Transparent, new SolidColorBrush(Color.Parse("#E5484D")), new SolidColorBrush(Color.Parse("#F2C94C")),
        new SolidColorBrush(Color.Parse("#46A758")), new SolidColorBrush(Color.Parse("#3E8EDE")), new SolidColorBrush(Color.Parse("#9B5DE5")),
    };

    public const double InfoHeight = 46;

    /// <summary>"0:42" or "1:02:03": the duration as the badge and the screen reader show it.</summary>
    public static string FormatDuration(TimeSpan d) => d.TotalHours >= 1 ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}" : $"{d.Minutes}:{d.Seconds:00}";

    private void UpdateAutomationName()
        => AutomationProperties.SetName(this, _vm?.Summary is { } s ? $"{s.FileName}, {FormatDuration(s.Duration)}" : "Loading");
    private ItemTileViewModel? _vm;
    private double? _skimX;          // pointer x within the tile while hovering, else null
    private int _skimFrame = -1;
    private SkimStrip? _strip;
    private bool _stripRequested;

    static ClipTile()
    {
        AffectsRender<ClipTile>(GridProperty);
        FocusableProperty.OverrideDefaultValue<ClipTile>(false);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVmChanged;
        _vm = DataContext as ItemTileViewModel;
        _strip = null; _stripRequested = false; _skimX = null; _skimFrame = -1;
        if (_vm != null) { _vm.PropertyChanged += OnVmChanged; Ensure(); }
        UpdateAutomationName();
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); Ensure(); }

    private void OnVmChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ItemTileViewModel.Summary)) { Ensure(); UpdateAutomationName(); }
        InvalidateVisual();
    }

    private void Ensure() { if (_vm != null && Grid != null) _ = Grid.EnsureThumbnailAsync(_vm); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GridProperty) Ensure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? 220 : availableSize.Width;
        return new Size(w, w * 9 / 16 + InfoHeight);
    }

    // ----- skimming -----
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_vm?.Summary is null) return;
        var p = e.GetPosition(this);
        var thumbH = Bounds.Width * 9 / 16;
        if (p.Y > thumbH) { if (_skimX != null) { _skimX = null; _skimFrame = -1; InvalidateVisual(); } return; }
        _skimX = Math.Clamp(p.X, 0, Bounds.Width - 1);
        if (_strip == null && !_stripRequested && Grid != null)
        {
            _stripRequested = true;
            var clip = _vm.Summary.ClipId;
            _ = Grid.Thumbnails.GetSkimAsync(clip).ContinueWith(t => Avalonia.Threading.Dispatcher.UIThread.Post(() => { _strip = t.Result; InvalidateVisual(); }));
        }
        var frames = _strip?.Frames ?? 0;
        var f = frames > 0 ? Math.Min(frames - 1, (int)(_skimX.Value / Bounds.Width * frames)) : 0;
        if (f != _skimFrame) { _skimFrame = f; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_skimX != null) { _skimX = null; _skimFrame = -1; InvalidateVisual(); }
    }

    // ----- drawing -----
    private static FormattedText Text(string s, double size, IBrush brush, double maxW, Typeface? face = null)
        => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face ?? Face, size, brush)
        { MaxTextWidth = Math.Max(1, maxW), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width; var thumbH = w * 9 / 16; var full = new Rect(0, 0, w, Bounds.Height);
        var s = _vm?.Summary;
        var selected = _vm?.IsSelected == true; var active = _vm?.IsActive == true;
        ctx.DrawRectangle(selected ? BgSel : Bg, null, full, 8, 8);
        var thumb = new Rect(0, 0, w, thumbH);
        using (ctx.PushClip(new RoundedRect(thumb, 8, 8, 0, 0)))
        {
            ctx.DrawRectangle(Placeholder, null, thumb);
            if (s != null)
            {
                var bmp = _vm!.Thumbnail;
                if (_skimX != null && _strip is { } strip && strip.Frames > 0)
                {
                    var fw = strip.Image.PixelSize.Width / (double)strip.Frames; var fh = strip.Image.PixelSize.Height;
                    ctx.DrawImage(strip.Image, new Rect(_skimFrame * fw, 0, fw, fh), thumb);
                }
                else if (bmp != null)
                {
                    var iw = bmp.PixelSize.Width; var ih = bmp.PixelSize.Height; var target = w / thumbH; double sw = iw, sh = iw / target;
                    if (sh > ih) { sh = ih; sw = ih * target; }
                    ctx.DrawImage(bmp, new Rect((iw - sw) / 2, (ih - sh) / 2, sw, sh), thumb);
                }
                if (s.Flag == Flag.Reject || (s.Status is ClipStatus.Missing or ClipStatus.Offline)) ctx.DrawRectangle(Dim, null, thumb);
                if (_skimX != null && _strip is { Frames: > 0 })   // skim position
                    ctx.DrawRectangle(Accent, null, new Rect(0, thumbH - 3, _skimX.Value, 3));
            }
        }
        if (s != null)
        {
            // duration badge
            var dt = FormatDuration(s.Duration);
            var ft = Text(dt, 11, TextB, 90, FaceBold);
            var badge = new Rect(w - ft.Width - 18, thumbH - 24, ft.Width + 12, 18);
            ctx.DrawRectangle(Shade, null, badge, 5, 5); ctx.DrawText(ft, new Point(badge.X + 6, badge.Y + 2));
            // label (color dot), moment badge, flag
            var x = 8.0;
            if (s.Label != ColorLabel.None) { ctx.DrawEllipse(LabelBrushes[(int)s.Label], null, new Point(x + 6, 14), 6, 6); x += 18; }
            if (s.Kind == ItemKind.Moment)
            {
                var mt = Text($"◷ {s.Start:m\\:ss}-{s.End:m\\:ss}", 10.5, TextB, 110, FaceBold);
                var mb = new Rect(x, 6, mt.Width + 10, 18); ctx.DrawRectangle(Shade, null, mb, 5, 5); ctx.DrawText(mt, new Point(mb.X + 5, mb.Y + 2));
            }
            if (s.Flag == Flag.Pick) ctx.DrawText(Text("⚑", 15, Accent, 20), new Point(w - 22, 4));
            else if (s.Flag == Flag.Reject) ctx.DrawText(Text("✕", 14, new SolidColorBrush(Color.Parse("#E5584F")), 20), new Point(w - 22, 4));
            if ((s.Status is ClipStatus.Missing or ClipStatus.Offline))
            {
                var mt = Text(s.Status == ClipStatus.Offline ? "Offline" : "Missing", 11, TextB, 100, FaceBold); var mb = new Rect((w - mt.Width) / 2 - 8, thumbH / 2 - 11, mt.Width + 16, 22);
                ctx.DrawRectangle(new SolidColorBrush(Color.Parse("#C0E5584F")), null, mb, 6, 6); ctx.DrawText(mt, new Point(mb.X + 8, mb.Y + 3));
            }
            // info strip: title, stars, date
            var title = string.IsNullOrWhiteSpace(s.Title) ? s.FileName : s.Title!;
            ctx.DrawText(Text(title, 12.5, TextB, w - 16, FaceBold), new Point(8, thumbH + 5));
            var stars = new string('★', s.Rating) + new string('☆', 5 - s.Rating);
            ctx.DrawText(Text(stars, 12, s.Rating > 0 ? Accent : Faint, 90), new Point(8, thumbH + 25));
            var date = Text(s.Captured.Local.ToString("MMM d, yyyy", CultureInfo.CurrentCulture), 11.5, Muted, 110);
            ctx.DrawText(date, new Point(w - date.Width - 8, thumbH + 26));
        }
        if (active) ctx.DrawRectangle(null, ActivePen, full.Deflate(1), 8, 8);
        else if (selected) ctx.DrawRectangle(null, SelPen, full.Deflate(1), 8, 8);
    }
}
