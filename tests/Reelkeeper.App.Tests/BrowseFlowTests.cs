using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Shell.Views;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Tests;

/// <summary>Browsing and finding through the live left panel and filter bar (tool ui): folders, dates, trips,
/// filters and the visible result count.</summary>
public class BrowseFlowTests
{
    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    static async Task<(MainWindow Window, MainWindowViewModel Vm)> OpenAsync()
    {
        UiWorld.Ensure();
        var vm = Reelkeeper.App.App.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.Left.RefreshAsync();
        await vm.Grid.ReloadAsync();
        await Settle();
        return (window, vm);
    }

    static IEnumerable<NavNode> Walk(IEnumerable<NavNode> nodes) => nodes.SelectMany(n => new[] { n }.Concat(Walk(n.Children)));

    [AvaloniaFact(DisplayName = "[ui:COL-F-001] The library can be browsed by folder, reflecting the folders on disk")]
    public async Task FolderTreeScopesTheGrid()
    {
        var (window, vm) = await OpenAsync();
        var all = Walk(vm.Left.Folders).ToList();
        Assert.True(all.Count >= 10, $"the folder tree has only {all.Count} nodes");
        Assert.Contains(all, n => n.Name.StartsWith("trip", StringComparison.OrdinalIgnoreCase));         // the folders of the synthetic library
        var leaf = all.First(n => n.Children.Count == 0 && n.Count > 0 && n.Count < UiWorld.Clips);
        vm.Left.SelectedFolder = leaf;                                                                      // what a click on the node does
        await Settle(30);
        Assert.Equal(leaf.Count, vm.Grid.Total);                                                           // the grid shows exactly that folder
        Assert.Contains(leaf.Title, vm.ScopeText);                                                         // and the header says so
        // the live panel shows the folder names and counts
        var top = vm.Left.Folders.First();                                                                  // the tree is collapsed: its top level is what is on screen
        var texts = window.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains(texts, t => t == top.Name);
        Assert.Contains(texts, t => t == top.CountText);                                                    // with its count
    }

    [AvaloniaFact(DisplayName = "[ui:DATE-F-001] The library can be browsed by date: year, month and day, with counts")]
    public async Task DateTreeShowsYearsMonthsDaysWithCountsAndScopesTheGrid()
    {
        var (window, vm) = await OpenAsync();
        var years = vm.Left.Dates.ToList();
        Assert.True(years.Count >= 5, $"only {years.Count} years in the date tree");
        Assert.Equal(UiWorld.Clips, years.Sum(y => y.Count));                                              // every clip is under exactly one year
        var year = years.First(y => y.Children.Count > 0);
        Assert.Equal(year.Count, year.Children.Sum(m => m.Count));                                         // months add up to their year
        var month = year.Children.First(m => m.Children.Count > 0);
        Assert.Equal(month.Count, month.Children.Sum(d => d.Count));                                       // days add up to their month
        vm.Left.SelectedDate = month;
        await Settle(30);
        Assert.Equal(month.Count, vm.Grid.Total);
        vm.Left.SelectedDate = month.Children.First();
        await Settle(30);
        Assert.Equal(month.Children.First().Count, vm.Grid.Total);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == years[0].Name);
    }

    [AvaloniaFact(DisplayName = "[ui:TRIP-F-004] The user can browse by trip")]
    public async Task TripsCanBeBrowsedFromTheLeftPanel()
    {
        UiWorld.Ensure();
        var trips = Reelkeeper.App.App.Services.GetRequiredService<ITripService>();
        if (trips.List().Count == 0) trips.Propose();
        var (window, vm) = await OpenAsync();
        Assert.True(vm.Left.Trips.Count >= 1, "the left panel lists no trips after a proposal");
        var trip = vm.Left.Trips.OrderBy(t => t.Count).First(t => t.Count >= 3);
        vm.Left.ChooseItemCommand.Execute(trip);
        await Settle(30);
        Assert.Equal(trip.Count, vm.Grid.Total);                                                            // the grid shows that trip's clips
        Assert.Contains(trip.Name, vm.ScopeText);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == trip.Name);
    }

    [AvaloniaFact(DisplayName = "[ui:FIND-F-002] Filters combine and the result count is visible")]
    public async Task FiltersNarrowTheGridAndTheCountIsShown()
    {
        var (window, vm) = await OpenAsync();
        var organize = Reelkeeper.App.App.Services.GetRequiredService<IOrganizeService>();
        var search = Reelkeeper.App.App.Services.GetRequiredService<ISearchService>();
        var everything = vm.Grid.Total;
        Assert.Equal($"{everything:N0} items", vm.Filter.CountText);                                        // no filter: the plain count

        vm.Filter.Text = "beach";                                                                           // text: titles/captions
        await Settle(40);
        var textOnly = vm.Grid.Total;
        Assert.InRange(textOnly, 1, everything - 1);
        Assert.Equal($"{textOnly:N0} match", vm.Filter.CountText);                                         // the count is visible and says "match"

        vm.Filter.MinRating = 4;                                                                            // plus an attribute: they combine (AND)
        await Settle(40);
        var both = vm.Grid.Total;
        Assert.InRange(both, 1, textOnly);
        Assert.Equal($"{both:N0} match", vm.Filter.CountText);

        vm.Filter.Camera = "iPhone";                                                                        // plus metadata
        await Settle(40);
        Assert.True(vm.Grid.Total <= both);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), t => (t.Text ?? "").EndsWith(" match"));   // the count is on screen
        Assert.True(vm.Filter.HasFilters);
    }
}
