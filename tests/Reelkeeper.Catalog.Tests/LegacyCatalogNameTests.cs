// The project was renamed from Darkroom to Reelkeeper on 2026-12-01, and the
// catalog file from catalog.darkroom to catalog.reelkeeper. A catalog made
// before the rename still opens, in place: its file is never renamed.
using Reelkeeper.Catalog;
using Reelkeeper.Core.Model;
using Reelkeeper.Testing;
using Reelkeeper.TestKit;

namespace Reelkeeper.Catalog.Tests;

public sealed class LegacyCatalogNameTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "reelkeeper-legacy-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly SqliteCatalogFactory factory = new(new FakeClock(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc)));

    public void Dispose()
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { /* best effort */ }
    }

    [UnitFact("CAT-F-001")]
    public void A_catalog_made_before_the_rename_opens_where_it_is()
    {
        using (factory.Create(dir)) { }
        File.Move(Path.Combine(dir, CatalogInfo.DatabaseFileName), Path.Combine(dir, CatalogInfo.LegacyDatabaseFileName));

        Assert.True(factory.Exists(dir));
        using (var store = factory.Open(dir))
            Assert.Equal(Path.Combine(dir, CatalogInfo.LegacyDatabaseFileName), store.Info.DatabasePath, ignoreCase: true);

        Assert.True(File.Exists(Path.Combine(dir, CatalogInfo.LegacyDatabaseFileName)));   // never renamed
        Assert.False(File.Exists(Path.Combine(dir, CatalogInfo.DatabaseFileName)));

        using (var store = factory.Open(Path.Combine(dir, CatalogInfo.LegacyDatabaseFileName)))   // by file, too
            Assert.False(store.Info.ReadOnly);
    }
}
