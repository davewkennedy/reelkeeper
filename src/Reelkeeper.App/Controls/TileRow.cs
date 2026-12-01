using Avalonia;
using Avalonia.Controls;
using Reelkeeper.App.Shell.ViewModels;

namespace Reelkeeper.App.Controls;

/// <summary>One grid row: lays out its ClipTiles evenly across the width. DataContext is a GridRow.</summary>
public sealed class TileRow : Panel
{
    public const double Gap = 12;
    public static double TileHeight(double tileWidth) => tileWidth * 9 / 16 + ClipTile.InfoHeight;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Children.Clear();
        if (DataContext is not GridRow row) return;
        for (var i = 0; i < row.Count; i++)
            Children.Add(new ClipTile { Grid = row.Grid, DataContext = row.Grid.Items.Tile(row.First + i) });
    }

    private double CellWidth(double total, int cols) => Math.Max(40, (total - Gap * (cols - 1)) / cols);

    protected override Size MeasureOverride(Size available)
    {
        var cols = (DataContext as GridRow) is { } r ? r.Grid.Columns : 1;
        var w = double.IsInfinity(available.Width) ? 800 : available.Width;
        var cw = CellWidth(w, cols);
        foreach (var c in Children) c.Measure(new Size(cw, TileHeight(cw)));
        return new Size(w, TileHeight(cw) + Gap);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var cols = (DataContext as GridRow) is { } r ? r.Grid.Columns : 1;
        var cw = CellWidth(finalSize.Width, cols);
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(new Rect(i * (cw + Gap), 0, cw, TileHeight(cw)));
        return finalSize;
    }
}
