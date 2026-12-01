// Bars of items per day/week/month (DATE-F-002). Drawn by hand; scrolls
// horizontally inside a ScrollViewer. The bar list is also reachable by
// keyboard: Left/Right move a focus bar, Enter chooses it. Owner: John Redcorn.
using System.Collections.Specialized;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Reelkeeper.App.Viewer.ViewModels;

namespace Reelkeeper.App.Viewer.Controls;

public sealed class DateTimelineChart : Control
{
    public static readonly StyledProperty<IReadOnlyList<TimelineBucket>?> BucketsProperty =
        AvaloniaProperty.Register<DateTimelineChart, IReadOnlyList<TimelineBucket>?>(nameof(Buckets));
    public static readonly StyledProperty<int> MaxCountProperty =
        AvaloniaProperty.Register<DateTimelineChart, int>(nameof(MaxCount));
    public static readonly StyledProperty<DateOnly?> SelectedFromProperty =
        AvaloniaProperty.Register<DateTimelineChart, DateOnly?>(nameof(SelectedFrom));
    public static readonly StyledProperty<DateOnly?> SelectedToProperty =
        AvaloniaProperty.Register<DateTimelineChart, DateOnly?>(nameof(SelectedTo));

    public IReadOnlyList<TimelineBucket>? Buckets { get => GetValue(BucketsProperty); set => SetValue(BucketsProperty, value); }
    public int MaxCount { get => GetValue(MaxCountProperty); set => SetValue(MaxCountProperty, value); }
    public DateOnly? SelectedFrom { get => GetValue(SelectedFromProperty); set => SetValue(SelectedFromProperty, value); }
    public DateOnly? SelectedTo { get => GetValue(SelectedToProperty); set => SetValue(SelectedToProperty, value); }

    public event Action<TimelineBucket?>? Hover;
    public event Action<TimelineBucket, bool>? Chosen;

    const double BarWidth = 9, Gap = 2, AxisHeight = 22, TopPad = 8;
    static readonly IBrush BarBrush = new SolidColorBrush(Color.Parse("#E8793A"));
    static readonly IBrush SelectedBarBrush = new SolidColorBrush(Color.Parse("#F5A97C"));
    static readonly IBrush EmptyBrush = new SolidColorBrush(Color.Parse("#2E2822"));
    static readonly IBrush TextBrush = new SolidColorBrush(Color.Parse("#A59B8F"));
    static readonly IPen YearPen = new Pen(new SolidColorBrush(Color.Parse("#38322B")), 1);
    static readonly IPen FocusPen = new Pen(Brushes.White, 1.5);
    INotifyCollectionChanged? _observed;
    int _focus = -1;

    static DateTimelineChart()
    {
        AffectsRender<DateTimelineChart>(BucketsProperty, MaxCountProperty, SelectedFromProperty, SelectedToProperty);
        AffectsMeasure<DateTimelineChart>(BucketsProperty);
        FocusableProperty.OverrideDefaultValue<DateTimelineChart>(true);
    }

    public DateTimelineChart()
    {
        MinHeight = 160;
        AutomationProperties.SetName(this, "Library timeline: items per period; Left and Right move, Enter shows that period");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BucketsProperty)
        {
            if (_observed is not null) _observed.CollectionChanged -= Changed;
            _observed = change.NewValue as INotifyCollectionChanged;
            if (_observed is not null) _observed.CollectionChanged += Changed;
            _focus = -1;
        }
    }

    void Changed(object? s, NotifyCollectionChangedEventArgs e) { InvalidateMeasure(); InvalidateVisual(); }

    int Count => Buckets?.Count ?? 0;

    protected override Size MeasureOverride(Size available) => new(Math.Max(1, Count * (BarWidth + Gap) + 8), MinHeight);

    int IndexAt(Point p) => p.X < 0 ? -1 : (int)(p.X / (BarWidth + Gap)) is var i && i < Count ? i : -1;

    public override void Render(DrawingContext ctx)
    {
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        if (Buckets is not { Count: > 0 } bs) return;
        double chartH = Bounds.Height - AxisHeight - TopPad;
        double max = Math.Max(1, MaxCount);
        int lastYear = 0;
        var tf = new Typeface(FontFamily.Default);
        for (int i = 0; i < bs.Count; i++)
        {
            var b = bs[i];
            double x = i * (BarWidth + Gap);
            if (b.From.Year != lastYear)
            {
                lastYear = b.From.Year;
                ctx.DrawLine(YearPen, new Point(x - 1, TopPad), new Point(x - 1, Bounds.Height - 4));
                var ft = new FormattedText(lastYear.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, tf, 11, TextBrush);
                ctx.DrawText(ft, new Point(x + 2, Bounds.Height - AxisHeight + 4));
            }
            bool sel = SelectedFrom is { } f && SelectedTo is { } t && b.To >= f && b.From <= t;
            // sqrt scale: one huge day doesn't flatten the rest
            double h = b.Count == 0 ? 2 : Math.Max(3, Math.Sqrt(b.Count / max) * chartH);
            var r = new Rect(x, TopPad + chartH - h, BarWidth, h);
            ctx.FillRectangle(b.Count == 0 ? EmptyBrush : sel ? SelectedBarBrush : BarBrush, r, 1.5f);
            if (i == _focus && IsFocused) ctx.DrawRectangle(FocusPen, r.Inflate(2));
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var i = IndexAt(e.GetPosition(this));
        Hover?.Invoke(i >= 0 ? Buckets![i] : null);
    }

    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); Hover?.Invoke(null); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var i = IndexAt(e.GetPosition(this));
        if (i < 0) return;
        _focus = i;
        Chosen?.Invoke(Buckets![i], e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Count == 0) return;
        switch (e.Key)
        {
            case Key.Right: _focus = Math.Min(Count - 1, _focus + 1); break;
            case Key.Left: _focus = Math.Max(0, _focus < 0 ? Count - 1 : _focus - 1); break;
            case Key.Home: _focus = 0; break;
            case Key.End: _focus = Count - 1; break;
            case Key.Enter when _focus >= 0: Chosen?.Invoke(Buckets![_focus], e.KeyModifiers.HasFlag(KeyModifiers.Shift)); break;
            default: return;
        }
        Hover?.Invoke(_focus >= 0 ? Buckets![_focus] : null);
        if (this.FindAncestorOfType<ScrollViewer>() is { } sv)
        {
            double x = _focus * (BarWidth + Gap);
            if (x < sv.Offset.X || x > sv.Offset.X + sv.Viewport.Width - BarWidth)
                sv.Offset = new Vector(Math.Max(0, x - sv.Viewport.Width / 2), sv.Offset.Y);
        }
        InvalidateVisual();
        e.Handled = true;
    }
}
