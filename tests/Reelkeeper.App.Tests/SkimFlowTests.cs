using System.Reflection;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Reelkeeper.App.Controls;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Shell.Views;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Tests;

/// <summary>BRW-F-002 as logic (tool ui): real fixtures are imported into a temp catalog, the real preview queue makes
/// the skim strips (ffmpeg), and moving the pointer across a tile in the live grid picks frame
/// floor(x / width * 20) of the strip. What the frame looks like is human judgement (manual evidence).</summary>
public class SkimFlowTests
{
    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    static readonly FieldInfo SkimFrame = typeof(ClipTile).GetField("_skimFrame", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("ClipTile has no _skimFrame field any more: update this test with the tile's skim state");
    static readonly FieldInfo Strip = typeof(ClipTile).GetField("_strip", BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("ClipTile has no _strip field any more");

    [AvaloniaFact(DisplayName = "[ui:BRW-F-002] Moving the pointer across a thumbnail skims through the clip")]
    public async Task PointerPositionPicksTheSkimFrame()
    {
        if (Environment.GetEnvironmentVariable("REELKEEPER_FFMPEG_DIR") is null && Directory.Exists(@"C:\ProgramData\chocolatey\bin"))
            Environment.SetEnvironmentVariable("REELKEEPER_FFMPEG_DIR", @"C:\ProgramData\chocolatey\bin");
        using var videos = new TestEnv.TempDir("dr-skim-videos");
        foreach (var f in Directory.GetFiles(TestEnv.FixturesDir, "DAY_0*.MOV", SearchOption.AllDirectories).Take(3))
            TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        Assert.True(Directory.GetFiles(videos.Path).Length == 3, "need three daily fixtures");

        UiWorld.Ensure();                                         // make sure the app's services exist, then switch catalogs
        var catalogs = Reelkeeper.App.App.Services.GetRequiredService<ICatalogService>();
        var folder = Path.Combine(Path.GetTempPath(), "reelkeeper-skim-" + Guid.NewGuid().ToString("N")[..8]);
        catalogs.Create(folder);
        try
        {
            var report = await Reelkeeper.App.App.Services.GetRequiredService<IImportService>()
                .ImportAsync(videos.Path, ImportOptions.Default, null, CancellationToken.None);
            Assert.Equal(3, report.Added);
            await catalogs.PreviewQueue!.WhenIdleAsync(new CancellationTokenSource(TimeSpan.FromMinutes(2)).Token);

            var vm = Reelkeeper.App.App.Services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            await vm.Grid.ReloadAsync();
            await Settle(30);
            var tile = window.GetVisualDescendants().OfType<ClipTile>().First(t => (t.DataContext as ItemTileViewModel)?.Summary != null);
            var clip = ((ItemTileViewModel)tile.DataContext!).Summary!.ClipId;
            var onDisk = catalogs.Previews!.SkimStrip(clip);
            Assert.True(onDisk is not null, "the preview queue made no skim strip for the clip");
            Assert.Equal(20, onDisk!.Value.Frames);

            double Local(double x) => Math.Clamp(x, 0, tile.Bounds.Width - 1);
            async Task<int> HoverAt(double x)
            {
                var p = tile.TranslatePoint(new Point(Local(x), 20), window)!.Value;
                window.MouseMove(p, RawInputModifiers.None);
                await Settle(8);
                return (int)SkimFrame.GetValue(tile)!;
            }
            await HoverAt(5);                                     // the first move requests the strip
            await Settle(30);
            Assert.NotNull(Strip.GetValue(tile));                 // and it loads
            var w = tile.Bounds.Width;
            Assert.True(w > 100, $"the tile is {w} px wide");
            var seen = new List<int>();
            foreach (var frac in new[] { 0.5 / 20, 3.5 / 20, 5.5 / 20, 10.5 / 20, 14.5 / 20, 19.5 / 20 })   // the middle of a frame's band: whole-pixel mouse positions never straddle a boundary
            {
                var x = Local(frac * w);
                var expected = Math.Min(19, (int)(x / w * 20));
                var got = await HoverAt(x);
                Assert.True(got == expected, $"pointer at {x:0} of {w:0} px (fraction {frac}): frame {got}, expected {expected}");
                seen.Add(got);
            }
            Assert.True(seen.Distinct().Count() >= 5, $"the frame hardly changes across the tile: {string.Join(",", seen)}");
            Assert.True(seen.SequenceEqual(seen.OrderBy(i => i)), "skimming left to right does not move forward through the clip");
            // leaving the thumbnail stops skimming
            window.MouseMove(tile.TranslatePoint(new Point(w / 2, tile.Bounds.Height - 3), window)!.Value, RawInputModifiers.None);
            await Settle(8);
            Assert.Equal(-1, (int)SkimFrame.GetValue(tile)!);
        }
        finally { catalogs.Close(); }
    }
}
