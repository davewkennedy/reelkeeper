using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Shell.Views;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Tests;

/// <summary>The right-hand panels on the live main window (tool ui).</summary>
public class PanelFlowTests
{
    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    [AvaloniaFact(DisplayName = "[ui:META-F-004] A clip's information is shown in the metadata panel")]
    public async Task SelectingAClipShowsItsInformationInTheMetadataPanel()
    {
        UiWorld.Ensure();
        var vm = Reelkeeper.App.App.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.Grid.ReloadAsync();
        await Settle();

        var tile = window.GetVisualDescendants().OfType<Reelkeeper.App.Controls.ClipTile>()
            .First(t => (t.DataContext as ItemTileViewModel)?.Summary != null);
        var summary = ((ItemTileViewModel)tile.DataContext!).Summary!;
        var clip = Reelkeeper.App.App.Services.GetRequiredService<ICatalogService>().Current!.GetClip(summary.ClipId)!;
        vm.Grid.Click((ItemTileViewModel)tile.DataContext!, KeyModifiers.None);
        await Settle(30);

        var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").Where(t => t.Length > 0).ToList();
        string Shown(string expected) => texts.Any(t => t.Contains(expected)) ? "" : $"[{expected}] ";
        var missing = string.Concat(
            Shown(clip.FileName),                                                              // file name and folder
            Shown(clip.Folder),
            Shown($"{clip.Width} × {clip.Height}"),                                       // resolution (the panel writes 1920 x 1080 with a times sign)
            Shown($"{clip.Fps:0.##} fps"),                                                     // frame rate
            Shown(clip.Codec),                                                                 // codec
            Shown($"{clip.Duration.Minutes}:{clip.Duration.Seconds:00}"),                      // duration
            Shown(clip.Captured.Local.ToString("HH:mm:ss")),                                   // capture date and time
            Shown(clip.Captured.Local.Year.ToString()),
            Shown(clip.CameraMake + " " + clip.CameraModel),                                   // camera make and model
            Shown("MB"));                                                                      // file size
        Assert.True(missing.Length == 0, $"the metadata panel does not show: {missing}(it shows: {string.Join(" | ", texts.Skip(40).Take(60))})");
        // META-F-002: where the date came from is shown too
        Assert.Contains(texts, t => t.StartsWith("Date from") || t.Contains("creation"));
    }
}

public class TimelineFlowTests
{
    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    [AvaloniaFact(DisplayName = "[ui:DATE-F-002] The library timeline shows clusters of activity and choosing a bar scopes the grid")]
    public async Task TimelineShowsBarsAndChoosingOneShowsThoseDays()
    {
        UiWorld.Ensure();
        var vm = Reelkeeper.App.App.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.Grid.ReloadAsync();
        await Settle();
        Assert.True(vm.HasTimeline, "the shell has no timeline slot");
        vm.ShowTimelineCommand.Execute(null);
        await Settle(30);
        Assert.True(vm.IsTimelineMode);
        var chart = window.GetVisualDescendants().OfType<Reelkeeper.App.Viewer.Controls.DateTimelineChart>().FirstOrDefault();
        Assert.NotNull(chart);
        var buckets = chart!.Buckets!;
        Assert.True(buckets.Count >= 20, $"only {buckets.Count} buckets");
        Assert.Equal(UiWorld.Clips, buckets.Sum(b => b.Count));                       // every clip is on the timeline
        var tallest = buckets.Max(b => b.Count);   // (the synthetic dates are evenly spread: bar heights are checked by value, not by cluster shape)
        Assert.True(chart.Bounds.Width > 0 && chart.Bounds.Height >= 160, "the chart is not laid out");
        // choosing the tallest bar returns to the grid showing exactly those days
        var bar = buckets.First(b => b.Count == tallest);
        var tl = (Reelkeeper.App.Viewer.ViewModels.DateTimelineViewModel)chart.DataContext!;
        tl.Choose(bar, false);
        await Settle(40);
        Assert.Equal(tallest, vm.Grid.Total);
    }
}

public class ReadOnlyFlowTests
{
    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    [AvaloniaFact(DisplayName = "[ui:NF-N-006] A catalog another program has open is opened read-only, with a clear banner, and changes are refused")]
    public async Task ASecondProgramGetsAReadOnlyCatalogWithAClearMessage()
    {
        UiWorld.Ensure();                                                  // the app's services exist
        var folder = Path.Combine(Path.GetTempPath(), "reelkeeper-ro-" + Guid.NewGuid().ToString("N")[..8]);
        Reelkeeper.TestKit.Core.SyntheticCatalog.Build(folder, 300);
        // "another program": a second, independent service provider holds the catalog for writing
        using var other = Reelkeeper.Hosting.ReelkeeperServices.Build();
        other.GetRequiredService<ICatalogService>().Open(folder, readOnlyIfLocked: false);
        var catalogs = Reelkeeper.App.App.Services.GetRequiredService<ICatalogService>();
        try
        {
            var info = catalogs.Open(folder, readOnlyIfLocked: true);
            Assert.True(info.ReadOnly, "the second program did not get a read-only catalog");
            var vm = Reelkeeper.App.App.Services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
            window.Show();
            await vm.Grid.ReloadAsync();
            await Settle(30);
            Assert.True(vm.IsReadOnly);
            Assert.Equal(300, vm.Grid.Total);                              // browsing still works
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            Assert.Contains(texts, t => t.Contains("read-only") && t.Contains("another Reelkeeper has it open") && t.Contains("changes are switched off"));
            // a change is refused, in words, and nothing changes
            var org = Reelkeeper.App.App.Services.GetRequiredService<IOrganizeService>();
            var item = Reelkeeper.App.App.Services.GetRequiredService<ISearchService>().Query(new ItemQuery { Count = 1 }).Items[0];
            var ex = Assert.ThrowsAny<Exception>(() => org.SetRating(new[] { item.Id }, 5));
            Assert.Contains("read-only", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(item.Rating, Reelkeeper.App.App.Services.GetRequiredService<ISearchService>().Query(new ItemQuery { Count = 1 }).Items[0].Rating);
            // and the holder, meanwhile, can still write
            var holderOrg = other.GetRequiredService<IOrganizeService>();
            holderOrg.SetRating(new[] { item.Id }, 4);
        }
        finally { catalogs.Close(); }
    }
}
