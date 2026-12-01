// The clip timeline under the video (MOM-F-004, SDD 4.12): the position,
// the clip's moments as bars, and the pending in/out marks. Click or drag
// to seek; click a moment's bar to select it. Drawn by hand (not over the
// native video window). The moments list beside it is the keyboard /
// screen-reader way to the same moments (NF-N-005). Owner: John Redcorn.
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Reelkeeper.App.Viewer.Controls;
using Reelkeeper.App.Viewer.ViewModels;

public sealed class MomentsTimeline : Control
{
    public static readonly StyledProperty<TimeSpan> DurationProperty =
        AvaloniaProperty.Register<MomentsTimeline, TimeSpan>(nameof(Duration));
    public static readonly StyledProperty<TimeSpan> PositionProperty =
        AvaloniaProperty.Register<MomentsTimeline, TimeSpan>(nameof(Position));
    public static readonly StyledProperty<TimeSpan?> InPointProperty =
        AvaloniaProperty.Register<MomentsTimeline, TimeSpan?>(nameof(InPoint));
    public static readonly StyledProperty<TimeSpan?> OutPointProperty =
        AvaloniaProperty.Register<MomentsTimeline, TimeSpan?>(nameof(OutPoint));
    public static readonly StyledProperty<IReadOnlyList<MomentMark>?> MomentsProperty =
        AvaloniaProperty.Register<MomentsTimeline, IReadOnlyList<MomentMark>?>(nameof(Moments));

    public TimeSpan Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    public TimeSpan Position { get => GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
    public TimeSpan? InPoint { get => GetValue(InPointProperty); set => SetValue(InPointProperty, value); }
    public TimeSpan? OutPoint { get => GetValue(OutPointProperty); set => SetValue(OutPointProperty, value); }
    public IReadOnlyList<MomentMark>? Moments { get => GetValue(MomentsProperty); set => SetValue(MomentsProperty, value); }

    /// <summary>A click/drag on the track (seek there).</summary>
    public event Action<TimeSpan>? SeekRequested;
    /// <summary>A click on a moment's bar.</summary>
    public event Action<MomentMark>? MomentClicked;

    const double TrackTop = 6, TrackHeight = 8, LaneTop = 20, LaneHeight = 10, LaneGap = 3;
    static readonly IBrush TrackBrush = new SolidColorBrush(Color.Parse("#3A3A3A"));
    static readonly IBrush PlayedBrush = new SolidColorBrush(Color.Parse("#8A8A8A"));
    static readonly IBrush MomentBrush = new SolidColorBrush(Color.Parse("#C9A227"));
    static readonly IBrush SelectedBrush = new SolidColorBrush(Color.Parse("#F2D36B"));
    static readonly IBrush OutOfRangeBrush = new SolidColorBrush(Color.Parse("#B04A3A"));
    static readonly IBrush PendingBrush = new SolidColorBrush(Color.Parse("#5FA8D3"), 0.45);
    static readonly IPen PlayheadPen = new Pen(Brushes.White, 2);
    static readonly IPen MarkPen = new Pen(new SolidColorBrush(Color.Parse("#5FA8D3")), 2);
    static readonly IPen SelectedPen = new Pen(Brushes.White, 1);

    bool _dragging;
    INotifyCollectionChanged? _observed;

    static MomentsTimeline()
    {
        AffectsRender<MomentsTimeline>(DurationProperty, PositionProperty, InPointProperty, OutPointProperty, MomentsProperty);
        FocusableProperty.OverrideDefaultValue<MomentsTimeline>(false);
    }

    public MomentsTimeline()
    {
        MinHeight = 44;
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetName(this, "Clip timeline");
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MomentsProperty)
        {
            if (_observed is not null) _observed.CollectionChanged -= OnMomentsChanged;
            _observed = change.NewValue as INotifyCollectionChanged;
            if (_observed is not null) _observed.CollectionChanged += OnMomentsChanged;
        }
    }

    void OnMomentsChanged(object? s, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    /// <summary>Lanes so overlapping moments (allowed, SDD 4.12) don't hide each other.</summary>
    internal static IReadOnlyList<(MomentMark Mark, int Lane)> Lanes(IEnumerable<MomentMark> moments)
    {
        var laneEnds = new List<TimeSpan>();
        var result = new List<(MomentMark, int)>();
        foreach (var m in moments.OrderBy(m => m.Start).ThenBy(m => m.End))
        {
            int lane = laneEnds.FindIndex(end => end <= m.Start);
            if (lane < 0) { lane = laneEnds.Count; laneEnds.Add(m.End); } else laneEnds[lane] = m.End;
            result.Add((m, lane));
        }
        return result;
    }

    double X(TimeSpan t) => Duration <= TimeSpan.Zero ? 0
        : Math.Clamp(t.TotalMilliseconds / Duration.TotalMilliseconds, 0, 1) * Bounds.Width;

    TimeSpan At(double x) => Bounds.Width <= 0 ? TimeSpan.Zero
        : TimeSpan.FromMilliseconds(Math.Clamp(x / Bounds.Width, 0, 1) * Duration.TotalMilliseconds);

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        ctx.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));      // hit-testable everywhere
        ctx.FillRectangle(TrackBrush, new Rect(0, TrackTop, w, TrackHeight), 3);
        ctx.FillRectangle(PlayedBrush, new Rect(0, TrackTop, X(Position), TrackHeight), 3);

        if (Moments is { } ms)
        {
            foreach (var (m, lane) in Lanes(ms))
            {
                var r = MomentRect(m, lane);
                ctx.FillRectangle(m.OutOfRange ? OutOfRangeBrush : m.IsSelected ? SelectedBrush : MomentBrush, r, 2);
                if (m.IsSelected) ctx.DrawRectangle(SelectedPen, r, 2);
            }
        }
        if (InPoint is { } i && OutPoint is { } o)
        {
            var (a, b) = i <= o ? (i, o) : (o, i);
            ctx.FillRectangle(PendingBrush, new Rect(X(a), TrackTop - 3, Math.Max(2, X(b) - X(a)), TrackHeight + 6));
        }
        if (InPoint is { } ip) ctx.DrawLine(MarkPen, new Point(X(ip), 0), new Point(X(ip), TrackTop + TrackHeight + 4));
        if (OutPoint is { } op) ctx.DrawLine(MarkPen, new Point(X(op), 0), new Point(X(op), TrackTop + TrackHeight + 4));
        var px = X(Position);
        ctx.DrawLine(PlayheadPen, new Point(px, 0), new Point(px, Bounds.Height));
    }

    Rect MomentRect(MomentMark m, int lane)
    {
        var x0 = X(m.Start);
        return new Rect(x0, LaneTop + lane * (LaneHeight + LaneGap), Math.Max(4, X(m.End) - x0), LaneHeight);
    }

    protected override Size MeasureOverride(Size available)
    {
        int lanes = Moments is { Count: > 0 } ms ? Lanes(ms).Max(l => l.Lane) + 1 : 1;
        return new Size(0, Math.Max(MinHeight, LaneTop + lanes * (LaneHeight + LaneGap) + 4));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var p = e.GetPosition(this);
        if (p.Y >= LaneTop && Moments is { } ms)
        {
            foreach (var (m, lane) in Lanes(ms).Reverse())
                if (MomentRect(m, lane).Inflate(new Thickness(2, 1)).Contains(p)) { MomentClicked?.Invoke(m); e.Handled = true; return; }
        }
        _dragging = true;
        e.Pointer.Capture(this);
        SeekRequested?.Invoke(At(p.X));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) SeekRequested?.Invoke(At(e.GetPosition(this).X));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }
}
