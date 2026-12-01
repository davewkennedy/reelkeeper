using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Shell.Views;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace Reelkeeper.App.Tests;

/// <summary>BRW-F-006, the scrolling part (SRS: "grid scrolling shall lay out and render each scroll step in
/// under 33 ms, measured CPU-side, headless"). The real grid on a 20,000-clip catalog is scrolled one row at a
/// time across the whole library; each step is timed through layout and one render tick, which runs every
/// realized tile's Render() against the headless drawing context. There is no GPU here: this is the CPU-side
/// cost of a step, the proxy the SRS names.</summary>
public class ScrollPerfTests(ITestOutputHelper output)
{
    [AvaloniaFact(DisplayName = "[perf:BRW-F-006] Scrolling the grid lays out and renders each step under 33 milliseconds")]
    public async Task EachScrollStepOnA20kCatalogTakesUnder33Milliseconds()
    {
        UiWorld.Ensure(UiWorld.Large);
        var vm = Reelkeeper.App.App.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.Grid.ReloadAsync();
        for (int i = 0; i < 20; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
        Assert.True(vm.Grid.Total >= UiWorld.Large, $"the grid has {vm.Grid.Total} items, expected {UiWorld.Large}");

        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().First(s => s.Name == "Scroller");
        Assert.True(scroller.Extent.Height > scroller.Viewport.Height * 50, $"the grid is not long: extent {scroller.Extent.Height}, viewport {scroller.Viewport.Height}");
        var rowHeight = scroller.Extent.Height / Math.Max(1, vm.Grid.Rows.Count);

        void Step(double y)
        {
            scroller.Offset = new Avalonia.Vector(0, y);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();                               // measure + arrange the newly realized rows
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();     // one render tick: every dirty tile's Render() runs
        }

        for (int i = 0; i < 20; i++) Step(i * rowHeight);        // warm-up: JIT, caches
        var times = new List<double>();
        var steps = 400;
        var span = scroller.Extent.Height - scroller.Viewport.Height;
        for (int i = 0; i < steps; i++)
        {
            var y = span * i / (steps - 1);                      // across the whole library, top to bottom
            var sw = Stopwatch.StartNew();
            Step(y);
            times.Add(sw.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        double P(double q) => times[(int)Math.Min(times.Count - 1, q * times.Count)];
        output.WriteLine($"{steps} scroll steps over {vm.Grid.Total} items: median {P(.5):0.0} ms, p95 {P(.95):0.0} ms, max {times[^1]:0.0} ms (limit 33)");
        var realized = window.GetVisualDescendants().OfType<Reelkeeper.App.Controls.ClipTile>().Count();
        Assert.True(realized >= 6, $"only {realized} tiles realized: the measurement would be vacuous");
        Assert.True(P(.95) < 33, $"scroll steps: p95 {P(.95):0.0} ms, median {P(.5):0.0} ms, max {times[^1]:0.0} ms (limit 33 ms per step)");
    }
}
