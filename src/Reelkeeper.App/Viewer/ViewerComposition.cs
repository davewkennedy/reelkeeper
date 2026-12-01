// DI for the viewer's shell slots (Bobby's IShellSlot contract): the host
// calls services.AddViewer() after AddShell() and the Core services.
// Owner: John Redcorn.
using Reelkeeper.App.Services;
using Reelkeeper.App.Viewer.Player;
using Reelkeeper.App.Viewer.ViewModels;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.App.Viewer;

/// <summary>A slot whose view model is created on first use: CenterModeService takes every IShellSlot, and the
/// filmstrip and timeline take ICenterModeService, so eager creation would be a DI cycle.</summary>
public sealed class ViewerSlot(ShellSlot slot, Func<object> create) : IShellSlot
{
    readonly Lazy<object> _vm = new(create);
    public ShellSlot Slot => slot;
    public object ViewModel => _vm.Value;
}

public static class ViewerComposition
{
    /// <param name="player">Tests pass a FakePlayer; the app gets LibVlcPlayer (created on first use).</param>
    public static IServiceCollection AddViewer(this IServiceCollection s, Func<IPlayer>? player = null)
    {
        s.AddSingleton<IPlayer>(_ => player?.Invoke() ?? new LibVlcPlayer());
        s.AddSingleton(_ => new FfmpegFrameGrabber());   // disposed with the container: deletes its temp frames
        s.AddSingleton<IItemReader>(p => new OrganizeItemReader(p.GetRequiredService<IOrganizeService>()));
        s.AddSingleton(p => new EditTargets(p.GetRequiredService<IBrowseContext>()));
        s.AddSingleton(p =>
        {
            var vm = new ViewerViewModel(p.GetRequiredService<IPlayer>(), p.GetRequiredService<IClipService>(),
                p.GetRequiredService<IMomentService>(), p.GetRequiredService<IBrowseContext>());
            // The exact paused frame (MOM-F-001) goes with the real player; FakePlayer tests set their own.
            if (vm.Player is LibVlcPlayer) vm.Frames = p.GetRequiredService<FfmpegFrameGrabber>();
            var dialogs = p.GetService<IDialogService>();
            if (dialogs is not null) vm.Confirm = q => dialogs.ConfirmAsync("Delete moment", q, "Delete");
            return vm;
        });
        s.AddSingleton(p => new MetadataPanelViewModel(p.GetRequiredService<EditTargets>(), p.GetRequiredService<IItemReader>(),
            p.GetRequiredService<IOrganizeService>(), p.GetRequiredService<IClipService>(), p.GetRequiredService<IMomentService>(),
            p.GetService<IDialogService>(), p.GetService<ICatalogEvents>()));
        s.AddSingleton(p => new KeywordPanelViewModel(p.GetRequiredService<EditTargets>(), p.GetRequiredService<IItemReader>(),
            p.GetRequiredService<IOrganizeService>(), p.GetService<IDialogService>(), p.GetService<ICatalogEvents>()));
        s.AddSingleton<RightPanelViewModel>();
        s.AddSingleton(p => new FilmstripViewModel(p.GetRequiredService<IBrowseContext>(), p.GetService<ICenterModeService>(),
            p.GetService<ThumbnailCache>()));
        s.AddSingleton(p => new DateTimelineViewModel(p.GetRequiredService<INavigationService>(), p.GetService<BrowseState>(),
            p.GetService<ICenterModeService>(), p.GetService<ICatalogEvents>()));

        s.AddSingleton<IShellSlot>(p => new ViewerSlot(ShellSlot.Viewer, () => p.GetRequiredService<ViewerViewModel>()));
        s.AddSingleton<IShellSlot>(p => new ViewerSlot(ShellSlot.RightPanel, () => p.GetRequiredService<RightPanelViewModel>()));
        s.AddSingleton<IShellSlot>(p => new ViewerSlot(ShellSlot.Filmstrip, () => p.GetRequiredService<FilmstripViewModel>()));
        s.AddSingleton<IShellSlot>(p => new ViewerSlot(ShellSlot.Timeline, () => p.GetRequiredService<DateTimelineViewModel>()));
        return s;
    }
}
