using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Reelkeeper.App.Services;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.App.Shell.Views;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.TestKit;

namespace Reelkeeper.App.Tests;

/// <summary>CAT-F-007 in the App (tool ui): the real import dialog shows progress while an import runs and
/// cancelling from its button stops the import and says nothing was lost. The importer is a fake that reports
/// progress and then waits for cancellation, so the test needs no video files.</summary>
public class ImportDialogFlowTests
{
    static async Task Settle(int rounds = 20)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); await Task.Delay(25); }
    }

    sealed class SlowImport : IImportService
    {
        public readonly TaskCompletionSource Started = new();
        public IProgress<ImportProgress>? Progress;
        public async Task<ImportReport> ImportAsync(string folder, ImportOptions options, IProgress<ImportProgress>? progress, CancellationToken ct)
        {
            Progress = progress;
            progress?.Report(new ImportProgress(10, 40, @"D:\clips\a.mov", 8, 1, 1));
            Started.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { }
            return new ImportReport { Folder = folder, Added = 8, Cancelled = true };
        }
        public int ApplyRelinks(IReadOnlyCollection<RelinkOffer> offers) => 0;
    }

    sealed class NoDialogs : IDialogService
    {
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> PickCatalogFileAsync() => Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string cancelText = "Cancel") => Task.FromResult(true);
        public Task ShowAsync(object viewModel, string title) => Task.CompletedTask;
    }

    [AvaloniaFact(DisplayName = "[ui:CAT-F-007] The import dialog shows progress while importing and Cancel import stops it without losing what was added")]
    public async Task TheImportDialogShowsProgressAndCancels()
    {
        using var folder = new TestEnv.TempDir("dr-import-dialog");
        var import = new SlowImport();
        var vm = new ImportViewModel(import, new NoDialogs(), folder.Path);
        var window = new Window { Content = new ImportView { DataContext = vm }, Width = 600, Height = 500 };
        window.Show();
        await Settle(4);
        Assert.Equal(ImportPhase.Choose, vm.Phase);

        vm.StartCommand.Execute(null);
        await import.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Settle(8);
        Assert.Equal(ImportPhase.Running, vm.Phase);
        var bar = window.GetVisualDescendants().OfType<ProgressBar>().First(b => b.IsVisible);
        Assert.False(bar.IsIndeterminate, "the bar still says 'working' although the total is known");
        Assert.Equal(25, bar.Value, 1);                                              // 10 of 40 files seen
        Assert.Equal(8, vm.Added);
        Assert.Equal(1, vm.Skipped);
        Assert.Equal(@"D:\clips\a.mov", vm.CurrentFile);

        var cancel = window.GetVisualDescendants().OfType<Button>().First(b => b.IsVisible && (b.Content as string) == "Cancel import");
        var at = cancel.TranslatePoint(new Avalonia.Point(cancel.Bounds.Width / 2, cancel.Bounds.Height / 2), window)!.Value;   // a real click on the button
        window.MouseMove(at, Avalonia.Input.RawInputModifiers.None);
        window.MouseDown(at, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
        window.MouseUp(at, Avalonia.Input.MouseButton.Left, Avalonia.Input.RawInputModifiers.None);
        await Settle(12);
        Assert.Equal(ImportPhase.Done, vm.Phase);
        Assert.Contains("Cancelled", vm.Summary);
        Assert.Contains("nothing was lost", vm.Summary);
        Assert.Equal(8, vm.Added);                                                   // what was imported before stopping stays counted
        window.Close();
    }
}
