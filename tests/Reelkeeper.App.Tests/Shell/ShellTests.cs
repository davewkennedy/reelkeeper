using Reelkeeper.App.Services;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Tests.Shell;

/// <summary>Shell view-model tests (Bobby): no window needed, so they run anywhere.</summary>
public class ShellTests
{
    private static ItemSummary Item(long id, int rating = 0) => new()
    {
        Id = new ItemId(id), Kind = ItemKind.Clip, ClipId = new ClipId(id), Path = $@"D:\v\{id}.mp4", FileName = $"{id}.mp4",
        Captured = CaptureTime.FromLocal(new DateTime(2024, 3, 1).AddHours(id), null, CaptureSource.FileName),
        Duration = TimeSpan.FromSeconds(10), Width = 1920, Height = 1080, Rating = rating,
    };

    // ----- BrowseState -----
    [Fact]
    public void BrowseState_changes_raise_once_and_build_the_query()
    {
        var s = new BrowseState(); var raised = 0; s.Changed += (_, _) => raised++;
        s.SetScope(new Scope.Trip(new TripId(3)), "Kauai");
        s.UpdateFilter(f => f with { MinRating = 4 });
        s.SetSort(SortField.Name, true);
        Assert.Equal(3, raised);
        var q = s.CreateQuery(200, 100);
        Assert.Equal(new Scope.Trip(new TripId(3)), q.Scope);
        Assert.Equal(4, q.Filter.MinRating);
        Assert.Equal(new SortOrder(SortField.Name, true), q.Sort);
        Assert.Equal((200, 100), (q.Offset, q.Count));
    }

    [Fact]
    public void BrowseState_unchanged_filter_and_sort_do_not_raise()
    {
        var s = new BrowseState(); var raised = 0; s.Changed += (_, _) => raised++;
        s.UpdateFilter(f => f);
        s.SetSort(SortField.CapturedAt, false);
        s.ClearFilters();
        Assert.Equal(0, raised);
        Assert.False(s.HasFilters);
    }

    [Fact]
    public void BrowseState_date_range_is_a_filter_and_clears()
    {
        var s = new BrowseState();
        s.SetDateRange(new DateOnly(2024, 3, 8), new DateOnly(2024, 3, 17));
        Assert.True(s.HasFilters);
        Assert.Equal(new DateOnly(2024, 3, 8), s.Filter.From);
        s.ClearFilters();
        Assert.False(s.HasFilters);
    }

    // ----- BrowseContext -----
    [Fact]
    public void BrowseContext_is_also_the_core_selection_service()
    {
        var ctx = new BrowseContext(); ISelectionService core = ctx; var coreRaised = 0; core.Changed += () => coreRaised++;
        ctx.SetSelection(new[] { new ItemId(1), new ItemId(2) }, new ItemId(2));
        Assert.Equal(new ItemId(2), core.Primary);
        Assert.Equal(2, core.Items.Count);
        Assert.Equal(1, coreRaised);
        core.Clear();
        Assert.Empty(ctx.Selection);
        Assert.Null(ctx.Active);
    }

    [Fact]
    public void BrowseContext_targets_are_the_selection_or_the_active_item()
    {
        var ctx = new BrowseContext();
        Assert.Empty(ctx.Targets());
        ctx.SetActive(new ItemId(7));
        Assert.Equal(new[] { new ItemId(7) }, ctx.Targets());
        ctx.SetSelection(new[] { new ItemId(1), new ItemId(2) }, new ItemId(1));
        Assert.Equal(2, ctx.Targets().Count);
    }

    // ----- PagedItems and GridRows -----
    private static PagedItems Paged(int total, List<int> requestedOffsets)
        => new((offset, count, ct) =>
        {
            lock (requestedOffsets) requestedOffsets.Add(offset);
            var items = Enumerable.Range(offset, Math.Max(0, Math.Min(count, total - offset))).Select(i => Item(i + 1)).ToList();
            return Task.FromResult(new QueryPage(items, total));
        }, a => a());

    [Fact]
    public async Task PagedItems_loads_the_first_page_and_pages_lazily()
    {
        var offsets = new List<int>(); var p = Paged(20000, offsets);
        await p.ReloadAsync();
        Assert.Equal(20000, p.Count);
        Assert.Equal(new[] { 0 }, offsets);
        Assert.Equal(new ItemId(1), p.TryGet(0)!.Id);
        Assert.Null(p.TryGet(5000));                  // not loaded yet: asked for
        await Task.Delay(300);
        Assert.Contains(5000 / PagedItems.PageSize * PagedItems.PageSize, offsets);
        Assert.Equal(new ItemId(5001), p.TryGet(5000)!.Id);
        Assert.Equal(5000, p.IndexOf(new ItemId(5001)));
        Assert.True(offsets.Count < 5, "only the pages that were looked at are fetched");
    }

    [Fact]
    public async Task PagedItems_reload_resets_and_raises()
    {
        var p = Paged(50, new List<int>()); var resets = 0; p.Reset += (_, _) => resets++;
        await p.ReloadAsync(); await p.ReloadAsync();
        Assert.Equal(2, resets);
        Assert.Equal(50, p.Count);
    }

    [Fact]
    public async Task GridRows_follow_the_column_count()
    {
        var p = Paged(10, new List<int>()); await p.ReloadAsync();
        var rows = new GridRows(p, null!) { Columns = 4 };
        Assert.Equal(3, rows.Count);                                   // 4 + 4 + 2
        Assert.Equal(2, ((GridRow)rows[2]!).Count);
        var resets = 0; rows.CollectionChanged += (_, _) => resets++;
        rows.Columns = 5;
        Assert.Equal(1, resets);
        Assert.Equal(2, rows.Count);
        rows.Columns = 5;                                              // same value: nothing happens
        Assert.Equal(1, resets);
    }

    // ----- smart-collection editor -----
    private static SmartRuleEditorViewModel Editor(SmartRule? existing = null, string name = "")
        => new(Array.Empty<TripSummary>(), p => p == "Places > Borrego" ? new KeywordId(9) : null, id => id == 9 ? "Places > Borrego" : null, null, name, existing);

    [Fact]
    public void Editor_builds_a_group_from_its_rows()
    {
        var vm = Editor(name: "Best");
        vm.Rows[0].Field = RuleRowViewModel.Fields.First(f => f.Field == RuleField.Rating);
        vm.Rows[0].Op = vm.Rows[0].Ops.First(o => o.Op == RuleOp.AtLeast);
        vm.Rows[0].Choice = vm.Rows[0].Choices.First(c => c.Value == "4");
        vm.AddRowCommand.Execute(null);
        vm.Rows[1].Field = RuleRowViewModel.Fields.First(f => f.Field == RuleField.Flag);
        vm.Rows[1].Choice = vm.Rows[1].Choices.First(c => c.Value == "Pick");
        vm.MatchAll = false;
        vm.SaveCommand.Execute(null);
        var group = Assert.IsType<RuleGroup>(vm.ResultRule);
        Assert.Equal(RuleMatch.Any, group.Match);
        Assert.Equal(new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "4"), group.Rules[0]);
        Assert.Equal(new RuleCondition(RuleField.Flag, RuleOp.Equals, "Pick"), group.Rules[1]);
        Assert.Equal("Best", vm.ResultName);
    }

    [Fact]
    public void Editor_refuses_bad_input_with_a_reason()
    {
        var vm = Editor(name: "X");
        vm.Rows[0].Field = RuleRowViewModel.Fields.First(f => f.Field == RuleField.CapturedDate);
        vm.Rows[0].Value = "March 3";
        vm.SaveCommand.Execute(null);
        Assert.Null(vm.ResultRule);
        Assert.Contains("yyyy-mm-dd", vm.Error);

        vm.Rows[0].Field = RuleRowViewModel.Fields.First(f => f.Field == RuleField.Keyword);
        vm.Rows[0].Value = "Nowhere";
        vm.SaveCommand.Execute(null);
        Assert.Contains("doesn't exist", vm.Error);

        vm.Rows[0].Value = "Places > Borrego";
        vm.SaveCommand.Execute(null);
        Assert.Equal(new RuleCondition(RuleField.Keyword, RuleOp.Equals, "9"), ((RuleGroup)vm.ResultRule!).Rules[0]);
    }

    [Fact]
    public void Editor_needs_a_name_and_loads_an_existing_rule()
    {
        var rule = new RuleGroup(RuleMatch.All, new SmartRule[]
        {
            new RuleCondition(RuleField.Duration, RuleOp.Between, "30", "90"), new RuleCondition(RuleField.Keyword, RuleOp.Equals, "9"),
        });
        var vm = Editor(rule, "Short Borrego");
        Assert.Equal(2, vm.Rows.Count);
        Assert.True(vm.Rows[0].HasSecond);
        Assert.Equal("Places > Borrego", vm.Rows[1].Value);   // keyword ids are shown as paths
        vm.Name = " ";
        vm.SaveCommand.Execute(null);
        Assert.Null(vm.ResultRule);
        vm.Name = "Short Borrego";
        vm.SaveCommand.Execute(null);
        var saved = Assert.IsType<RuleGroup>(vm.ResultRule);     // an unedited rule round-trips
        Assert.Equal(rule.Match, saved.Match);
        Assert.Equal(rule.Rules, saved.Rules);
    }

    // ----- time shift -----
    [Fact]
    public void ShiftTime_builds_a_signed_delta_and_a_plain_sentence()
    {
        var vm = new ShiftTimeViewModel(12) { Hours = 1, Minutes = 30 };
        Assert.Equal(TimeSpan.FromMinutes(90), vm.Delta);
        Assert.Contains("12 clips will be moved later by 1 h 30 min", vm.Summary);
        vm.Later = false;
        Assert.Equal(TimeSpan.FromMinutes(-90), vm.Delta);
        vm.ApplyCommand.Execute(null);
        Assert.Equal(TimeSpan.FromMinutes(-90), vm.Result);
        var none = new ShiftTimeViewModel(1);
        none.ApplyCommand.Execute(null);
        Assert.Null(none.Result);
    }

#if DEBUG
    // ----- smart collection with an unreadable rule (Peggy's gap): the fake has one, so the UI path can be asserted -----
    [Fact]
    public void A_broken_smart_collection_carries_its_message_to_the_panel_and_the_editor()
    {
        ICollectionService fake = new Reelkeeper.App.Dev.FakeCatalog(10, true);
        var broken = Assert.Single(fake.List(), c => c.Error != null);
        Assert.Equal(0, broken.ItemCount);
        var item = new NavItem { Collection = broken, Name = broken.Name };
        Assert.Equal(Reelkeeper.App.Dev.FakeCatalog.BrokenRuleMessage, item.Warning);   // the tooltip text
        Assert.True(item.IsSmart);

        var full = fake.Get(broken.Id)!;
        Assert.Null(full.Rule);
        var editor = new SmartRuleEditorViewModel(Array.Empty<TripSummary>(), _ => null, _ => null, null, broken.Name, full.Rule, full.RuleError);
        Assert.StartsWith("The saved rule could not be read: invalid rule:", editor.Error);
        Assert.Single(editor.Rows);                                                     // an empty row to build from
        Assert.False(editor.IsNew);                                                      // it is an edit of an existing collection
        Assert.Equal("Edit smart collection", editor.Heading);
    }
#endif
}
