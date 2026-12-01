using Reelkeeper.Catalog;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Reelkeeper.Media;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Reelkeeper.Hosting;

/// <summary>Host options (the App and the CLI fill these from their settings / env vars).</summary>
public sealed record ReelkeeperOptions
{
    /// <summary>Make previews in the background (App: yes; CLI: yes, and `import` waits for them unless told not to).</summary>
    public bool Previews { get; init; } = true;
    /// <summary>Preview worker count; null = CPU count / 2 (SDD 4.3).</summary>
    public int? PreviewWorkers { get; init; }
    public TripOptions Trips { get; init; } = new();
    /// <summary>Log sink for media tool problems (null = none).</summary>
    public Action<string>? Log { get; init; }
}

/// <summary>
/// The one wiring (SDD 2): <c>services.AddReelkeeper()</c> registers the ports (file system,
/// clock, catalog factory, media probe, thumbnailer) and every Core service as singletons around
/// ONE CatalogService. Services reach the open catalog through it; Dale's TripService takes the
/// store itself, so it's resolved per use against the current catalog.
/// </summary>
public static class ReelkeeperServices
{
    public static IServiceCollection AddReelkeeper(this IServiceCollection services, ReelkeeperOptions? options = null)
    {
        var o = options ?? new ReelkeeperOptions();
        services.AddSingleton(o);
        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<IFileSystem, WindowsFileSystem>();
        services.AddSingleton<ICatalogFactory, SqliteCatalogFactory>();
        services.AddSingleton<IMediaProbe>(sp => new FfprobeMediaProbe(sp.GetRequiredService<IClock>()));
        services.AddSingleton<IThumbnailer>(_ => new FfmpegThumbnailer());
        services.AddSingleton<ICatalogEvents, CatalogEvents>();
        services.AddSingleton(sp =>
        {
            var thumbs = sp.GetRequiredService<IThumbnailer>();
            Func<CatalogInfo, CatalogPreviews>? previews = o.Previews
                ? info =>
                {
                    var store = new PreviewStore(info.PreviewsFolder);
                    return new CatalogPreviews(store, new PreviewQueue(thumbs, store, o.PreviewWorkers, o.Log));
                }
                : null;
            return new CatalogService(sp.GetRequiredService<ICatalogFactory>(), sp.GetRequiredService<ICatalogEvents>(),
                                      sp.GetRequiredService<IClock>(), previews);
        });
        services.AddSingleton<ICatalogService>(sp => sp.GetRequiredService<CatalogService>());
        services.AddSingleton<IImportService>(sp => new ImportService(
            sp.GetRequiredService<CatalogService>(), sp.GetRequiredService<ICatalogEvents>(), sp.GetRequiredService<IFileSystem>(),
            sp.GetRequiredService<IMediaProbe>(), sp.GetRequiredService<IClock>(), () => sp.GetRequiredService<IXmpService>(),
            () => sp.GetRequiredService<ITripService>()));
        services.AddSingleton<IClipService, ClipService>();
        services.AddSingleton<IOrganizeService, OrganizeService>();
        services.AddSingleton<IMomentService, MomentService>();
        services.AddSingleton<ICollectionService, CollectionService>();
        services.AddSingleton<SearchService>();
        services.AddSingleton<ISearchService>(sp => sp.GetRequiredService<SearchService>());
        services.AddSingleton<INavigationService>(sp => sp.GetRequiredService<SearchService>());
        services.AddSingleton<IExportService, ExportService>();
        // The App may supply its own selection (BrowseContext): TryAdd, so its registration wins in either order.
        // Nothing in Core resolves ISelectionService; only the App's view models use it.
        services.TryAddSingleton<ISelectionService, SelectionService>();
        // Dale's services take the store itself: resolved per use against the catalog open now.
        services.AddTransient<ITripService>(sp => new TripService(sp.GetRequiredService<CatalogService>().Require(), o.Trips));
        services.AddTransient<IXmpService>(sp => new XmpService(sp.GetRequiredService<CatalogService>().Require(),
                                                                  sp.GetRequiredService<IFileSystem>()));
        return services;
    }

    /// <summary>A ready provider (the CLI and tests); the App adds its own registrations first.</summary>
    public static ServiceProvider Build(ReelkeeperOptions? options = null)
        => new ServiceCollection().AddReelkeeper(options).BuildServiceProvider();
}
