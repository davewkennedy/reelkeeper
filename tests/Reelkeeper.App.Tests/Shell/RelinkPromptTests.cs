using Reelkeeper.App.Services;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Tests.Shell;

/// <summary>The relink prompt after an import (SDD 4.13; Offline offers default to NO).</summary>
public class RelinkPromptTests
{
    private sealed class StubImport(ImportReport report) : IImportService
    {
        public List<RelinkOffer> Applied = new();
        public Task<ImportReport> ImportAsync(string folder, ImportOptions options, IProgress<ImportProgress>? progress, CancellationToken ct) => Task.FromResult(report);
        public int ApplyRelinks(IReadOnlyCollection<RelinkOffer> offers) { Applied.AddRange(offers); return offers.Count; }
    }

    private sealed class StubDialogs : IDialogService
    {
        public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
        public Task<string?> PickCatalogFileAsync() => Task.FromResult<string?>(null);
        public Task<bool> ConfirmAsync(string title, string message, string okText = "OK", string cancelText = "Cancel") => Task.FromResult(true);
        public Task ShowAsync(object viewModel, string title) => Task.CompletedTask;
    }

    private static (ImportViewModel Vm, StubImport Import) Make(params (long Clip, ClipStatus Status)[] offers)
    {
        var report = new ImportReport { Folder = Path.GetTempPath(), Relinks = offers.Select(o => new RelinkOffer(new ClipId(o.Clip), $@"E:\old\{o.Clip}.mp4", $@"D:\new\{o.Clip}.mp4")).ToList() };
        var import = new StubImport(report);
        var status = offers.ToDictionary(o => o.Clip, o => o.Status);
        return (new ImportViewModel(import, new StubDialogs(), Path.GetTempPath(), id => status.TryGetValue(id.Value, out var s) ? s : null), import);
    }

    [Fact]
    public async Task An_unapplied_offline_offer_is_asked_about_and_nothing_is_linked_by_default()
    {
        var (vm, import) = Make((1, ClipStatus.Offline), (2, ClipStatus.Ok));   // clip 2 was relinked during the import: not asked
        await vm.StartCommand.ExecuteAsync(null);
        Assert.True(vm.HasPending);
        Assert.Contains("1 file ", vm.RelinkText);
        Assert.Empty(import.Applied);                       // default: keep separate
        vm.KeepSeparateCommand.Execute(null);
        Assert.False(vm.HasPending);
        Assert.Empty(import.Applied);
    }

    [Fact]
    public async Task Accepting_links_only_the_pending_offers()
    {
        var (vm, import) = Make((1, ClipStatus.Offline), (3, ClipStatus.Missing), (2, ClipStatus.Ok));
        await vm.StartCommand.ExecuteAsync(null);
        await vm.ApplyRelinksCommand.ExecuteAsync(null);
        Assert.Equal(new long[] { 1, 3 }, import.Applied.Select(o => o.Clip.Value).ToArray());
        Assert.False(vm.HasPending);
        Assert.Contains("2 linked", vm.Summary);
    }

    [Fact]
    public async Task No_offers_means_no_prompt()
    {
        var (vm, _) = Make();
        await vm.StartCommand.ExecuteAsync(null);
        Assert.False(vm.HasPending);
    }
}
