using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Reelkeeper.App.Controls;
using Reelkeeper.App.Shell.ViewModels;

namespace Reelkeeper.App.Shell.Views;

public partial class GridView : UserControl
{
    private readonly ScrollViewer _scroller;

    public GridView()
    {
        InitializeComponent();
        _scroller = this.FindControl<ScrollViewer>("Scroller")!;
        AddHandler(PointerPressedEvent, OnTilePressed, RoutingStrategies.Tunnel);
        DoubleTapped += OnDoubleTapped;
        DataContextChanged += (_, _) => Hook();
        _scroller.SizeChanged += (_, _) => UpdateColumns();
    }

    private GridViewModel? Vm => DataContext as GridViewModel;

    private void Hook()
    {
        if (Vm is not { } vm) return;
        vm.ScrollToIndex = ScrollTo;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(GridViewModel.TileSize)) UpdateColumns(); };
        UpdateColumns();
    }

    private void UpdateColumns()
    {
        if (Vm is null || _scroller.Bounds.Width <= 0) return;
        var usable = _scroller.Bounds.Width - 28 - 14;   // margins and the scroll bar
        Vm.Columns = Math.Max(1, (int)((usable + TileRow.Gap) / (Vm.TileSize + TileRow.Gap)));
    }

    private void ScrollTo(int index)
    {
        if (Vm is null) return;
        var cw = (_scroller.Bounds.Width - 42 - TileRow.Gap * (Vm.Columns - 1)) / Vm.Columns;
        var rowH = TileRow.TileHeight(cw) + TileRow.Gap;
        var top = 14 + index / Vm.Columns * rowH;
        var view = _scroller.Offset.Y; var h = _scroller.Viewport.Height;
        if (top < view) _scroller.Offset = new Vector(0, Math.Max(0, top - 14));
        else if (top + rowH > view + h) _scroller.Offset = new Vector(0, top + rowH - h + 8);
    }

    private ItemTileViewModel? TileUnder(object? source)
    {
        for (var v = source as Visual; v != null; v = v.GetVisualParent())
            if (v is ClipTile t) return t.DataContext as ItemTileViewModel;
        return null;
    }

    private void OnTilePressed(object? sender, PointerPressedEventArgs e)
    {
        Focus();
        if (Vm is null || TileUnder(e.Source) is not { } tile) return;
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed && tile.IsSelected) return;
        Vm.Click(tile, e.KeyModifiers);
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm is not null && TileUnder(e.Source) is { } tile) Vm.OpenViewerOn(tile);
    }

    private MainWindowViewModel? Shell => (TopLevel.GetTopLevel(this) as Window)?.DataContext as MainWindowViewModel;
    private void OnOpenViewer(object? s, RoutedEventArgs e) => Vm?.OpenActive();
    private void OnAddToCollection(object? s, RoutedEventArgs e) => Shell?.AddToCollectionCommand.Execute(null);
    private void OnLabel(object? s, RoutedEventArgs e) { if (s is Avalonia.Controls.MenuItem { Tag: string t } && Enum.TryParse<Reelkeeper.Core.Model.ColorLabel>(t, out var l)) _ = Shell?.SetLabelAsync(l); }
    private void OnShiftTime(object? s, RoutedEventArgs e) => Shell?.ShiftTimeCommand.Execute(null);
    private void OnRemove(object? s, RoutedEventArgs e) => Shell?.RemoveSelectedCommand.Execute(null);
}
