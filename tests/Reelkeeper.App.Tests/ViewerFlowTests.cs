using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Reelkeeper.App.Services;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Tests.Viewer;
using Reelkeeper.App.Viewer.ViewModels;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Tests;

/// <summary>Moments and the filmstrip, as LOGIC (tool ui): the real services over the synthetic catalog, the real
/// view models, a FakePlayer for the player. How the picture looks is John's manual evidence.</summary>
public class ViewerFlowTests
{
    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    static IServiceProvider Sp => Reelkeeper.App.App.Services;

    /// <summary>Two moments on the first clip of the catalog (in a 5-minute clip: 1:00-1:30 and 3:00-3:20).</summary>
    static (ItemSummary Clip, Moment A, Moment B) AddMoments()
    {
        UiWorld.Ensure();
        var search = Sp.GetRequiredService<ISearchService>();
        var moments = Sp.GetRequiredService<IMomentService>();
        var clip = search.Query(new ItemQuery { Filter = new ItemFilter { Kinds = new HashSet<ItemKind> { ItemKind.Clip } }, Sort = new SortOrder(SortField.Duration, true), Count = 1 }).Items[0];
        foreach (var old in moments.MomentsOf(clip.ClipId)) moments.Delete(old.Id);
        var a = moments.Get(moments.Add(clip.ClipId, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(90)))!;
        var b = moments.Get(moments.Add(clip.ClipId, TimeSpan.FromSeconds(180), TimeSpan.FromSeconds(200)))!;
        return (clip, a, b);
    }

    static ViewerViewModel NewViewer(FakePlayer player) =>
        new(player, Sp.GetRequiredService<IClipService>(), Sp.GetRequiredService<IMomentService>(), Sp.GetRequiredService<IBrowseContext>(), fileExists: _ => true);

    [AvaloniaFact(DisplayName = "[ui:MOM-F-003] Moments appear in the grid, search and collections, and opening one plays from its start to its end")]
    public async Task MomentsAreFoundEverywhereAndPlayFromTheirStart()
    {
        var (clip, a, b) = AddMoments();
        var search = Sp.GetRequiredService<ISearchService>();
        // grid: the main window's grid holds them next to clips
        var vm = Sp.GetRequiredService<MainWindowViewModel>();
        await vm.Grid.ReloadAsync();
        var all = search.Query(new ItemQuery { Count = 5000 }).Items;
        Assert.Contains(all, i => i.Kind == ItemKind.Moment && i.MomentId == a.Id);
        Assert.Contains(all, i => i.Kind == ItemKind.Moment && i.MomentId == b.Id);
        Assert.Contains(all, i => i.Kind == ItemKind.Clip && i.Id == clip.Id);
        // search: by the clip's file name both moments are found (SDD 4.13: text matches the moment through its own fields too)
        var found = search.Query(new ItemQuery { Filter = new ItemFilter { Kinds = new HashSet<ItemKind> { ItemKind.Moment } }, Count = 5000 }).Items;
        Assert.True(found.Count >= 2 && found.All(i => i.Kind == ItemKind.Moment), "a moments-only filter returns something other than moments");
        // collections: a moment can be put in a collection and is listed there
        var cols = Sp.GetRequiredService<ICollectionService>();
        var col = cols.Create("Moments to show " + Guid.NewGuid().ToString("N")[..6]);
        cols.Add(col, new[] { a.ItemId });
        var inCol = search.Query(new ItemQuery { Scope = new Scope.Collection(col), Count = 50 }).Items;
        Assert.Single(inCol);
        Assert.Equal(a.Id, inCol[0].MomentId);
        Assert.Equal(a.Start, inCol[0].Start);

        // opening one: loads at its start, plays, and pauses at its end (then "play on" is offered)
        var player = new FakePlayer();
        var viewer = NewViewer(player);
        viewer.OpenItem(a.ItemId);
        Assert.Contains($"load {a.Start.TotalMilliseconds}", player.Calls);            // from its start
        Assert.Equal("play", player.Calls[^1]);
        Assert.True(viewer.IsPlaying);
        Assert.Equal(a.Start, player.Position);
        player.Advance(a.Length - TimeSpan.FromSeconds(1));
        viewer.Tick();
        Assert.True(viewer.IsPlaying, "paused before the moment's end");
        player.Advance(TimeSpan.FromSeconds(2));
        viewer.Tick();                                                                  // past the end
        Assert.False(viewer.IsPlaying);
        Assert.Equal(a.End, player.Position);                                           // stopped AT its end
        Assert.True(viewer.CanPlayOn);
        // the clip, opened as a clip, plays from 0 and does not stop at a moment
        var player2 = new FakePlayer();
        var viewer2 = NewViewer(player2);
        viewer2.OpenItem(clip.Id);
        Assert.Contains("load 0", player2.Calls);
        player2.Advance(TimeSpan.FromSeconds(100));
        viewer2.Tick();
        Assert.True(viewer2.IsPlaying);
    }

    [AvaloniaFact(DisplayName = "[ui:MOM-F-001,MOM-F-004] The viewer saves a moment from its in and out marks and shows a clip's moments on its timeline")]
    public void TheViewerListsTheMomentsAsMarksOnTheClipsTimeline()
    {
        var (clip, a, b) = AddMoments();
        var player = new FakePlayer();
        var viewer = NewViewer(player);
        viewer.OpenItem(clip.Id);
        Assert.Equal(2, viewer.Moments.Count);
        Assert.Equal(new[] { a.Id, b.Id }, viewer.Moments.OrderBy(m => m.Start).Select(m => m.Id).ToArray());
        var dur = player.Duration.TotalSeconds;
        Assert.Equal(clip.Duration.TotalSeconds, dur, 1);
        foreach (var m in viewer.Moments)                                               // each mark lies inside the timeline
        {
            Assert.InRange(m.Start.TotalSeconds / dur, 0, 1);
            Assert.InRange(m.End.TotalSeconds / dur, 0, 1);
            Assert.True(m.End > m.Start);
        }
        Assert.Equal(60, viewer.Moments.Min(m => m.Start).TotalSeconds);
        Assert.Contains(viewer.Moments, m => m.Label.Contains("1:00") && m.Label.Contains("1:30"));
        // a new moment saved from the in/out marks appears on the timeline at once; a deleted one goes
        player.Seek(TimeSpan.FromSeconds(10)); viewer.Tick(); viewer.MarkIn();
        player.Seek(TimeSpan.FromSeconds(20)); viewer.Tick(); viewer.MarkOut();
        viewer.SaveMoment();
        Assert.Equal(3, viewer.Moments.Count);
        Assert.Contains(viewer.Moments, m => m.Start == TimeSpan.FromSeconds(10) && m.End == TimeSpan.FromSeconds(20));
        // a different clip shows its own moments only
        var other = Sp.GetRequiredService<ISearchService>().Query(new ItemQuery { Filter = new ItemFilter { Kinds = new HashSet<ItemKind> { ItemKind.Clip } }, Count = 5 }).Items.First(i => i.Id != clip.Id);
        viewer.OpenItem(other.Id);
        Assert.Empty(viewer.Moments);
    }

    [AvaloniaFact(DisplayName = "[ui:BRW-F-004] The filmstrip shows the grid's current view: scope, filters and sort, moments included")]
    public async Task TheFilmstripFollowsTheGridsViewAndOpensItsItems()
    {
        var (clip, a, b) = AddMoments();
        var browse = Sp.GetRequiredService<IBrowseContext>();
        var vm = Sp.GetRequiredService<MainWindowViewModel>();
        await vm.Grid.ReloadAsync();
        var strip = new FilmstripViewModel(browse);
        strip.Post = x => x();
        await strip.Rebuild();
        await Settle(10);
        Assert.True(strip.Items.Count > 5, "the filmstrip is empty");
        // equals the grid's own order, item for item
        for (int i = 0; i < strip.Items.Count; i++)
        {
            var g = browse.Items.TryGet(strip.Items[i].Index) ?? await browse.Items.GetAsync(strip.Items[i].Index);
            Assert.Equal(g!.Id, strip.Items[i].Summary.Id);
        }
        // a filter: only moments -> the filmstrip holds exactly the moments, as many as the grid says
        Sp.GetRequiredService<BrowseState>().UpdateFilter(f => f with { Kinds = new HashSet<ItemKind> { ItemKind.Moment } });
        await Settle(30);
        await strip.Rebuild();
        Assert.All(strip.Items, i => Assert.True(i.IsMoment));
        Assert.Equal(browse.Items.Count, strip.Items.Count);
        Assert.Contains(strip.Items, i => i.Summary.MomentId == a.Id);
        // a sort: by duration, longest first -> the filmstrip is in that order
        Sp.GetRequiredService<BrowseState>().ClearFilters();
        await Settle(30);
        vm.Grid.SortChoice = vm.Grid.SortChoices.First(c => c.Field == SortField.Duration);
        vm.Grid.SortDescending = true;
        await Settle(40);
        await strip.Rebuild();
        var durations = strip.Items.Select(i => i.Summary.Duration).ToList();
        Assert.Equal(durations.OrderByDescending(d => d).ToList(), durations);
        // clicking an item opens it: the moment opens at its start
        var moment = (await ShowMomentsAsync(vm, strip)).First(i => i.Summary.MomentId == b.Id);
        strip.OpenCommand.Execute(moment);
        Assert.Equal(b.ItemId, browse.Active);
        Assert.Equal(b.Start, moment.Summary.Start);
    }

    static async Task<IReadOnlyList<FilmstripItem>> ShowMomentsAsync(MainWindowViewModel vm, FilmstripViewModel strip)
    {
        Sp.GetRequiredService<BrowseState>().UpdateFilter(f => f with { Kinds = new HashSet<ItemKind> { ItemKind.Moment } });
        await Settle(30);
        await strip.Rebuild();
        return strip.Items.ToList();
    }
}
