#if DEBUG
using Reelkeeper.App.Dev;
#endif
using Reelkeeper.App.Services;
using Reelkeeper.App.Shell.ViewModels;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reelkeeper.App.Startup;

public static class Composition
{
    /// <summary>The Shell's own services and view models (owner: Bobby). Core, Catalog, Media and the Viewer slots are added by the host.</summary>
    public static IServiceCollection AddShell(this IServiceCollection s)
    {
        s.AddSingleton<BrowseState>();
        s.AddSingleton<BrowseContext>();
        s.AddSingleton<IBrowseContext>(p => p.GetRequiredService<BrowseContext>());
        s.AddSingleton<ISelectionService>(p => p.GetRequiredService<BrowseContext>());   // after AddReelkeeper: ours wins
        s.AddSingleton<ICenterModeService, CenterModeService>();
        s.AddSingleton<IDialogService, DialogService>();
        s.AddSingleton<ThumbnailCache>();
        s.TryAddSingleton<IThumbnailSource, PreviewThumbnailSource>();
        s.AddSingleton<Func<ITripService>>(p => () => p.GetRequiredService<ITripService>());
        s.AddSingleton<LeftPanelViewModel>();
        s.AddSingleton<GridViewModel>();
        s.AddSingleton<FilterBarViewModel>();
        s.AddSingleton<StartViewModel>();
        s.AddTransient<FilesCheckViewModel>();
        s.AddSingleton<Func<FilesCheckViewModel>>(p => () => p.GetRequiredService<FilesCheckViewModel>());
        s.AddSingleton<MainWindowViewModel>();
        s.AddTransient<ImportViewModel>(p => new ImportViewModel(p.GetRequiredService<IImportService>(), p.GetRequiredService<IDialogService>(), null, id => p.GetRequiredService<IClipService>().Get(id)?.Status));
        s.AddSingleton<Func<ImportViewModel>>(p => () => p.GetRequiredService<ImportViewModel>());
        return s;
    }

#if DEBUG
    /// <summary>DEV ONLY: fake Core services over generated data, until Bill's Reelkeeper.Core is referenced. Delete then.</summary>
    public static IServiceCollection AddDevFakes(this IServiceCollection s, int clips = 20000, bool catalogOpen = true)
    {
        var fake = new FakeCatalog(clips, catalogOpen);
        s.AddSingleton(fake);
        s.AddSingleton<ISearchService>(fake);
        s.AddSingleton<INavigationService>(fake);
        s.AddSingleton<ITripService>(fake);
        s.AddSingleton<ICollectionService>(fake);
        s.AddSingleton<IImportService>(fake);
        s.AddSingleton<ICatalogService>(fake);
        s.AddSingleton<ICatalogEvents>(fake);
        s.AddSingleton<IOrganizeService>(fake);
        s.AddSingleton<IPreviewStore>(fake);
        s.AddSingleton<IClipService>(fake);
        s.AddSingleton<IThumbnailSource, FakeThumbnailSource>();
        return s;
    }
#endif
}
