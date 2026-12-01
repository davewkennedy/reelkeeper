using Reelkeeper.Catalog;
using Reelkeeper.Core.Model;
using Reelkeeper.Testing;
using Reelkeeper.TestKit;
using Microsoft.Data.Sqlite;

namespace Reelkeeper.Catalog.Tests;

/// <summary>Create/open/switch, the single writer, backups, version and location refusals.</summary>
public sealed class CatalogSafetyTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "reelkeeper-safe-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly SqliteCatalogFactory factory = new(new FakeClock(new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc)));

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    private string Folder(string name) => Path.Combine(root, name);

    [UnitFact("CAT-F-001")]
    public void CreateOpenAndSwitchBetweenCatalogs()
    {
        using (var family = factory.Create(Folder("family")))
        {
            Assert.True(File.Exists(Path.Combine(Folder("family"), CatalogInfo.DatabaseFileName)));
            Assert.True(Directory.Exists(Path.Combine(Folder("family"), CatalogInfo.PreviewsFolderName)));
            family.AddCollection("Kids", CollectionKind.Manual, null);
        }
        using (var work = factory.Create(Folder("work")))
            Assert.Empty(work.Collections());
        Assert.True(factory.Exists(Folder("family")));
        Assert.True(factory.Exists(Path.Combine(Folder("family"), CatalogInfo.DatabaseFileName)));
        using var reopened = factory.Open(Folder("family"));
        Assert.Equal("Kids", Assert.Single(reopened.Collections()).Name);
        Assert.Throws<IOException>(() => factory.Create(Folder("family")));   // never overwrite
        Assert.Throws<FileNotFoundException>(() => factory.Open(Folder("nothing-here")));
    }

    [UnitFact("NF-N-006")]
    public void SecondOpenIsReadOnlyOrRefused()
    {
        using var writer = factory.Create(Folder("c"));
        Assert.False(writer.Info.ReadOnly);
        Assert.Throws<CatalogLockedException>(() => factory.Open(Folder("c"), readOnlyIfLocked: false));
        using var reader = factory.Open(Folder("c"), readOnlyIfLocked: true);
        Assert.True(reader.Info.ReadOnly);
        Assert.Empty(reader.Collections());                                      // reads work
        Assert.Throws<CatalogReadOnlyException>(() => reader.AddCollection("x", CollectionKind.Manual, null));
        Assert.Throws<CatalogReadOnlyException>(() => reader.Begin());
        writer.Dispose();
        using var next = factory.Open(Folder("c"), readOnlyIfLocked: false);    // the lock is released on close
        Assert.False(next.Info.ReadOnly);
    }

    [UnitFact("NF-N-007")]
    public void BackupOnRequestProducesAnOpenableCopy()
    {
        var backup = Path.Combine(root, "backups", "b.reelkeeper");
        using (var store = factory.Create(Folder("c")))
        {
            store.AddCollection("Before", CollectionKind.Manual, null);
            store.Backup(backup);
            store.AddCollection("After", CollectionKind.Manual, null);
        }
        using var conn = new SqliteConnection($"Data Source={backup};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT group_concat(name) FROM collections";
        Assert.Equal("Before", cmd.ExecuteScalar());
        cmd.CommandText = "PRAGMA integrity_check";
        Assert.Equal("ok", cmd.ExecuteScalar());
    }

    [UnitFact("NF-N-007")]
    public void NewerCatalogIsRefused()
    {
        factory.Create(Folder("c")).Dispose();
        using (var conn = new SqliteConnection($"Data Source={Path.Combine(Folder("c"), CatalogInfo.DatabaseFileName)};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {CatalogSchema.Version + 1}";
            cmd.ExecuteNonQuery();
        }
        var e = Assert.Throws<CatalogTooNewException>(() => factory.Open(Folder("c")));
        Assert.Contains("newer Reelkeeper", e.Message);
    }

    [UnitFact("NF-N-007")]
    public void AnOlderCatalogIsBackedUpThenMigrated()
    {
        // A schema-1 catalog with a clip, built by hand.
        var folder = Folder("old");
        Directory.CreateDirectory(folder);
        var db = Path.Combine(folder, CatalogInfo.DatabaseFileName);
        using (var conn = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = CatalogSchema.V1 + """
                INSERT INTO clips (volume_id, rel_path, path, folder, name, file_size, file_mtime_utc, fingerprint, captured_at,
                  captured_src, duration_ms, width, height, fps, codec, imported_at_utc)
                VALUES ('VOL-E', 'a.mp4', 'E:\a.mp4', 'E:\', 'a.mp4', 1, '2024-01-01T00:00:00.000Z', 'v1:x', '2019-03-12T10:00:00.000',
                  'user', 1000, 1920, 1080, 30, 'h264', '2024-01-01T00:00:00.000Z');
                INSERT INTO items (kind, ref_id, clip_id) VALUES ('clip', 1, 1);
                PRAGMA user_version = 1;
                """;
            cmd.ExecuteNonQuery();
        }
        using var store = factory.Open(folder, readOnlyIfLocked: false);
        Assert.Equal(CatalogSchema.Version, store.Info.SchemaVersion);
        var clip = Assert.Single(store.AllClips());
        Assert.Equal(new DateTime(2019, 3, 12, 10, 0, 0), clip.FileCapturedLocal);              // v2 column filled
        var backup = Assert.Single(Directory.GetFiles(Path.Combine(folder, CatalogInfo.BackupsFolderName)));
        Assert.EndsWith("-before-migration.reelkeeper", backup);
        using var b = new SqliteConnection($"Data Source={backup};Pooling=False");
        b.Open();
        using var v = b.CreateCommand();
        v.CommandText = "PRAGMA user_version";
        Assert.Equal(1L, v.ExecuteScalar());                                                     // the backup is the old one
    }

    [UnitFact("NF-N-008")]
    public void NetworkShareIsRefusedAndSyncedFolderWarned()
    {
        Assert.Throws<CatalogLocationException>(() => factory.Create(@"\\server\share\catalog"));
        Assert.Throws<CatalogLocationException>(() => factory.Open(@"\\server\share\catalog"));
        Assert.Contains("OneDrive", factory.LocationWarning(@"C:\Users\x\OneDrive\Reelkeeper"));
        Assert.Contains("Dropbox", factory.LocationWarning(@"D:\Dropbox\Catalogs"));
        Assert.Null(factory.LocationWarning(@"D:\Videos\Catalog"));
    }

    [UnitFact("NF-N-002")]
    public void AFailedMultiStepChangeLeavesNothingBehind()
    {
        using var store = factory.Create(Folder("c"));
        var outer = store.Begin();
        store.AddCollection("A", CollectionKind.Manual, null);
        using (var inner = store.Begin())
        {
            store.AddCollection("B", CollectionKind.Manual, null);
            // inner disposed without Commit: dooms the whole transaction
        }
        outer.Commit();
        Assert.Empty(store.Collections());
        using (var ok = store.Begin())
        {
            store.AddCollection("C", CollectionKind.Manual, null);
            ok.Commit();
        }
        Assert.Equal("C", Assert.Single(store.Collections()).Name);
    }
}
