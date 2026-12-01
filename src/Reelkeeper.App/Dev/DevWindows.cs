#if DEBUG
// DEV ONLY (Bobby): open one dialog on its own, so it can be screenshotted without clicking (--dev-editor, --dev-shift, --dev-merge).
using Avalonia.Controls;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Dev;

internal static class DevWindows
{
    public static Window? For(string[] args, IServiceProvider sp)
    {
        object? vm = null;
        if (args.Contains("--dev-editor-real"))   // the real catalog (screenshots): edit smart collection 1
        {
            var cs = sp.GetRequiredService<ICollectionService>(); var org = sp.GetRequiredService<IOrganizeService>(); var se = sp.GetRequiredService<ISearchService>(); var c1 = cs.Get(new CollectionId(1))!; var rule = c1.Rule ?? new RuleGroup(RuleMatch.All, new SmartRule[] { new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "4"), new RuleCondition(RuleField.CapturedDate, RuleOp.Between, "2016-03-01", "2016-04-30"), new RuleCondition(RuleField.Flag, RuleOp.NotEquals, "Reject") });
            vm = new SmartRuleEditorViewModel(sp.GetRequiredService<ITripService>().List(), org.FindKeyword, _ => null, r => se.CountMatches(r), c1.Name, rule);
        }
        else if (args.Contains("--dev-editor"))
            vm = new SmartRuleEditorViewModel(sp.GetRequiredService<ITripService>().List(), _ => null, _ => null, r => 1234, "Best of Borrego",
                new RuleGroup(RuleMatch.All, new SmartRule[] { new RuleCondition(RuleField.Rating, RuleOp.AtLeast, "4"), new RuleCondition(RuleField.CapturedDate, RuleOp.Between, "2024-03-08", "2024-03-17"), new RuleCondition(RuleField.Flag, RuleOp.NotEquals, "Reject") }));
        else if (args.Contains("--dev-broken-rule"))
            vm = new SmartRuleEditorViewModel(sp.GetRequiredService<ITripService>().List(), _ => null, _ => null, r => 0, "Old lens rule", null, FakeCatalog.BrokenRuleMessage);
        else if (args.Contains("--dev-shift")) vm = new ShiftTimeViewModel(12);
        else if (args.Contains("--dev-files")) { var f = sp.GetRequiredService<FilesCheckViewModel>(); _ = f.LoadAsync(); vm = f; }
        else if (args.Contains("--dev-merge")) { var t = sp.GetRequiredService<ITripService>().List(); vm = new MergeTripsViewModel(t, t[0].Id); }
        if (vm is null) return null;
        return new Window { Width = 760, SizeToContent = SizeToContent.Height, Title = "dev", Content = new ContentControl { Content = vm } };
    }
}
#endif
