// AddReelkeeper() resolves every service (owner: Dale). SDD 2; ARCH-N-001/002.
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Services;
using Reelkeeper.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.Hosting.Tests;

public class WiringTests
{
    static readonly Type[] Always =
    [
        typeof(IClock), typeof(IFileSystem), typeof(ICatalogFactory), typeof(IMediaProbe), typeof(IThumbnailer),
        typeof(ICatalogEvents), typeof(ICatalogService), typeof(IImportService), typeof(IClipService),
        typeof(IOrganizeService), typeof(IMomentService), typeof(ICollectionService), typeof(ISearchService),
        typeof(INavigationService), typeof(IExportService), typeof(ISelectionService),
    ];

    [UnitFact("ARCH-N-001,ARCH-N-002")]
    public void BuildResolvesEveryServiceInterface()
    {
        using var sp = ReelkeeperServices.Build(new ReelkeeperOptions { Previews = false });
        var missing = Always.Where(t => sp.GetService(t) == null).Select(t => t.Name).ToList();
        Assert.True(missing.Count == 0, "not registered: " + string.Join(", ", missing));
        // every Core service interface is covered by this list (a new one must be wired and added here)
        var coreServices = typeof(ICatalogService).Assembly.GetTypes()
            .Where(t => t.IsInterface && t.Namespace == "Reelkeeper.Core.Services" && t.Name.EndsWith("Service"))
            .Select(t => t.Name).ToHashSet();
        coreServices.ExceptWith(Always.Select(t => t.Name));
        coreServices.ExceptWith([nameof(ITripService), nameof(IXmpService)]);   // per-catalog, below
        Assert.True(coreServices.Count == 0, "Core service interfaces not checked: " + string.Join(", ", coreServices));
    }

    [UnitFact("ARCH-N-001")]
    public void TripAndXmpResolveAgainstTheOpenCatalogAndPreviewsComeWithIt()
    {
        using var tmp = new TestEnv.TempDir();
        using var sp = ReelkeeperServices.Build(new ReelkeeperOptions { PreviewWorkers = 1 });
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<ITripService>());   // no catalog yet
        var cat = sp.GetRequiredService<ICatalogService>();
        cat.Create(tmp.Combine("cat"));
        try
        {
            Assert.NotNull(sp.GetRequiredService<ITripService>());
            Assert.NotNull(sp.GetRequiredService<IXmpService>());
            Assert.Equal(0, sp.GetRequiredService<ITripService>().Propose().Proposed);
            Assert.NotNull(cat.Previews);
            Assert.NotNull(cat.PreviewQueue);
            Assert.Same(sp.GetRequiredService<ICatalogService>(), cat);   // one CatalogService
        }
        finally { cat.Close(); }
    }
}
