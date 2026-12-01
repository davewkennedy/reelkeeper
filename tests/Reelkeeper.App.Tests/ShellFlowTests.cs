using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Reelkeeper.App.Controls;
using Reelkeeper.App.Services;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Shell.Views;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Tests;

/// <summary>Headless flows on the real main window (tool ui). Each test is tagged with the requirement it
/// demonstrates in its DisplayName: "[ui:ID] text".</summary>
public class ShellFlowTests
{
    const string WarningGlyph = "⚠";

    // a fresh window per test: the headless harness builds a fresh Application (and view models) for each test
    static async Task<(MainWindow Window, MainWindowViewModel Vm)> OpenMainWindowAsync()
    {
        UiWorld.Ensure();
        var vm = Reelkeeper.App.App.Services.GetRequiredService<MainWindowViewModel>();
        var window = new MainWindow { DataContext = vm, Width = 1400, Height = 900 };
        window.Show();
        await vm.Grid.ReloadAsync();
        await Settle();
        return (window, vm);
    }

    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    static IEnumerable<T> Find<T>(Visual root) where T : Visual => root.GetVisualDescendants().OfType<T>();

    static string DurationText(TimeSpan d) => d.TotalHours >= 1
        ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}" : $"{d.Minutes}:{d.Seconds:00}";

    static List<ClipTile> LoadedTiles(Visual w) =>
        Find<ClipTile>(w).Where(t => (t.DataContext as ItemTileViewModel)?.Summary != null).ToList();

    [AvaloniaFact(DisplayName = "[ui:BRW-F-001] Grid shows the selection as tiles, each with its file name and duration")]
    public async Task GridShowsTilesWithDuration()
    {
        var (window, vm) = await OpenMainWindowAsync();
        Assert.True(vm.Grid.Total >= UiWorld.Clips, $"the grid has {vm.Grid.Total} items");
        // the tiles are drawn on a canvas, so what a user (and a screen reader) gets is the tile's accessible name
        var tiles = LoadedTiles(window);
        Assert.True(tiles.Count >= 6, $"only {tiles.Count} loaded tiles are realized in the grid");
        var bad = new List<string>();
        foreach (var t in tiles.Take(12))
        {
            var s = ((ItemTileViewModel)t.DataContext!).Summary!;
            var name = AutomationProperties.GetName(t) ?? "";
            if (!name.Contains(DurationText(s.Duration)) || !name.Contains(s.FileName))
                bad.Add($"{s.FileName}: accessible name '{name}', expected the file name and '{DurationText(s.Duration)}'");
        }
        Assert.True(bad.Count == 0, $"{bad.Count} tiles lack their file name or duration: {string.Join(" | ", bad.Take(3))}");
    }

    [AvaloniaFact(DisplayName = "[ui:ORG-F-006] Rating, flags and color labels are set from the keyboard with single keys")]
    public async Task KeysSetRatingFlagAndLabel()
    {
        var (window, vm) = await OpenMainWindowAsync();
        var organize = Reelkeeper.App.App.Services.GetRequiredService<IOrganizeService>();
        var tile = LoadedTiles(window).First();
        var item = ((ItemTileViewModel)tile.DataContext!).Summary!.Id;
        vm.Grid.Click((ItemTileViewModel)tile.DataContext!, KeyModifiers.None);          // select exactly one item
        await Settle(4);
        window.Focus();

        async Task<ItemRecord> Press(Key key, PhysicalKey phys, string sym)
        {
            window.KeyPress(key, RawInputModifiers.None, phys, sym);
            window.KeyRelease(key, RawInputModifiers.None, phys, sym);
            await Settle(8);
            return organize.GetItems(new[] { item }).Single();
        }

        Assert.Equal(4, (await Press(Key.D4, PhysicalKey.Digit4, "4")).Rating);
        Assert.Equal(0, (await Press(Key.D0, PhysicalKey.Digit0, "0")).Rating);
        Assert.Equal(Flag.Pick, (await Press(Key.P, PhysicalKey.P, "p")).Flag);
        Assert.Equal(Flag.Reject, (await Press(Key.X, PhysicalKey.X, "x")).Flag);
        Assert.Equal(Flag.None, (await Press(Key.U, PhysicalKey.U, "u")).Flag);
        Assert.Equal(ColorLabel.Red, (await Press(Key.D6, PhysicalKey.Digit6, "6")).Label);
        Assert.Equal(ColorLabel.Green, (await Press(Key.D8, PhysicalKey.Digit8, "8")).Label);
    }

    sealed class RecordingDialogs : IDialogService
    {
        public readonly List<(object Vm, string Title)> Shown = new();
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> PickCatalogFileAsync() => Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string cancelText = "Cancel") => Task.FromResult(true);
        public Task ShowAsync(object viewModel, string title) { Shown.Add((viewModel, title)); return Task.CompletedTask; }
    }

    [AvaloniaFact(DisplayName = "[ui:COL-F-003] A smart collection whose stored rule is broken shows a warning and opens the editor from its menu")]
    public async Task BrokenRuleShowsAWarningAndTheEditorOpensFromTheContextMenu()
    {
        UiWorld.Ensure();
        // the real left panel, with a recording dialog service in place of the modal windows
        var fromService = Reelkeeper.App.App.Services.GetRequiredService<ICollectionService>().List();
        Assert.True(fromService.Count >= 2, $"the collection service itself lists {fromService.Count} collections in {UiWorld.Folder}");
        var dialogs = new RecordingDialogs();
        var left = ActivatorUtilities.CreateInstance<LeftPanelViewModel>(Reelkeeper.App.App.Services, dialogs);
        await left.RefreshAsync();                                                       // load the lists from the open catalog
        var view = new LeftPanelView { DataContext = left };
        var host = new Window { Content = view, Width = 420, Height = 900 };
        host.Show();
        await Settle();

        Assert.True(left.Collections.Any(c => c.Name == UiWorld.BrokenName),
            $"the left panel lists these collections: [{string.Join(", ", left.Collections.Select(c => c.Name))}]");
        var broken = left.Collections.Single(c => c.Name == UiWorld.BrokenName);
        Assert.Equal(WarningGlyph, broken.Glyph);
        Assert.False(string.IsNullOrWhiteSpace(broken.Warning), "the broken collection has no warning text");
        Assert.Equal(0, broken.Count);                                                    // shown with 0 items, not a crash
        Assert.True(left.Collections.Single(c => c.Name == "Five stars").Glyph != WarningGlyph, "a healthy smart collection is marked as broken");

        // the warning is what the user sees: the name's tooltip and the warning glyph in the live panel
        Assert.True(Find<TextBlock>(host).Any(t => t.Text == UiWorld.BrokenName),
            $"the panel shows these texts: [{string.Join(" | ", Find<TextBlock>(host).Select(t => t.Text).Where(t => !string.IsNullOrEmpty(t)).Take(30))}]");
        var nameText = Find<TextBlock>(host).First(t => t.Text == UiWorld.BrokenName);
        Assert.Equal(broken.Warning, ToolTip.GetTip(nameText)?.ToString());
        Assert.Contains(Find<TextBlock>(host), t => t.Text == WarningGlyph);

        // right-click menu -> Edit rule...  -> the editor is requested, showing the problem
        var button = nameText.GetVisualAncestors().OfType<Button>().First();
        var menu = button.ContextMenu!;
        menu.Open(button);
        await Settle(4);
        var edit = menu.Items.OfType<MenuItem>().Single(m => (m.Header as string) == "Edit rule...");
        Assert.True(edit.IsVisible, "Edit rule... is hidden for a smart collection");
        edit.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Settle(8);
        var (vm, title) = Assert.Single(dialogs.Shown);
        Assert.Equal("Edit smart collection", title);
        Assert.IsType<SmartRuleEditorViewModel>(vm);
        var editor = (SmartRuleEditorViewModel)vm;
        Assert.Contains("could not be read", editor.Error ?? "");                          // the editor says what is wrong with the stored rule
        Assert.Contains("Build it again", editor.Error ?? "");                             // and what to do
        Assert.False(editor.IsNew, "a broken stored rule opened the editor as a NEW collection");
        host.Close();
    }

    [AvaloniaFact(DisplayName = "[ui:COL-F-003] A valid rule written the way the CLI writes it is not shown as broken, and the editor opens it with no error")]
    public async Task AValidCliStyleRuleIsNotShownAsBroken()
    {
        UiWorld.Ensure();
        var cols = Reelkeeper.App.App.Services.GetRequiredService<ICollectionService>();
        // lower-case names, as typed on the command line, parsed by the one rule reader both programs share
        var rule = cols.ParseRule("{\"type\":\"group\",\"match\":\"any\",\"rules\":[{\"type\":\"cond\",\"field\":\"rating\",\"op\":\"atleast\",\"value\":\"3\"},{\"type\":\"cond\",\"field\":\"camera\",\"op\":\"contains\",\"value\":\"Pixel\"}]}");
        var id = cols.CreateSmart("From the command line", rule);
        var full = cols.Get(id)!;
        Assert.NotNull(full.Rule);
        Assert.Null(full.RuleError);
        Assert.Null(cols.List().Single(c => c.Id == id).Error);

        var dialogs = new RecordingDialogs();
        var left = ActivatorUtilities.CreateInstance<LeftPanelViewModel>(Reelkeeper.App.App.Services, dialogs);
        await left.RefreshAsync();
        var item = left.Collections.Single(c => c.Name == "From the command line");
        Assert.True(item.Glyph != WarningGlyph, "a valid rule is marked as broken");
        Assert.True(string.IsNullOrWhiteSpace(item.Warning), "a valid rule has a warning: " + item.Warning);
        // and after the App rewrites it (open the editor, save without changes) it is still valid
        var editor = new SmartRuleEditorViewModel(Array.Empty<TripSummary>(), _ => null, _ => null, _ => 0, "From the command line", full.Rule, null);
        Assert.True(string.IsNullOrEmpty(editor.Error), "the editor reports: " + editor.Error);
        Assert.False(editor.IsNew);
    }
}
