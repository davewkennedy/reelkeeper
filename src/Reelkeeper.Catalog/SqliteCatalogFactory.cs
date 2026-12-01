using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Microsoft.Data.Sqlite;

namespace Reelkeeper.Catalog;

/// <summary>
/// Creates and opens SQLite catalogs (CAT-F-001, SDD 4.1, 4.13):
/// - single writer: catalog.lock held with FileShare.None for the store's lifetime; if another
///   process holds it, open read-only (or throw CatalogLockedException);
/// - a newer user_version is refused; an older one is backed up, then migrated;
/// - network shares are refused; synced folders get a warning.
/// </summary>
public sealed class SqliteCatalogFactory(IClock clock) : ICatalogFactory
{
    public ICatalogStore Create(string folder)
    {
        folder = Path.GetFullPath(folder);
        RefuseNetwork(folder);
        var db = Path.Combine(folder, CatalogInfo.DatabaseFileName);
        if (File.Exists(db)) throw new IOException($"A catalog already exists in {folder}");
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, CatalogInfo.PreviewsFolderName));
        return Open(folder, readOnlyIfLocked: false, create: true);
    }

    public ICatalogStore Open(string folderOrFile, bool readOnlyIfLocked = true) => Open(folderOrFile, readOnlyIfLocked, create: false);

    public bool Exists(string folderOrFile) => File.Exists(DatabasePath(folderOrFile));

    public string? LocationWarning(string folder)
    {
        var p = Path.GetFullPath(folder);
        foreach (var marker in new[] { "OneDrive", "Dropbox", "Google Drive", "GoogleDrive", "iCloudDrive", "iCloud Drive" })
            if (p.Split(Path.DirectorySeparatorChar).Any(s => s.StartsWith(marker, StringComparison.OrdinalIgnoreCase)))
                return $"This folder is synced by {marker}. Syncing a catalog while it's open can damage it; a local folder is safer.";
        return null;
    }

    private ICatalogStore Open(string folderOrFile, bool readOnlyIfLocked, bool create)
    {
        var dbPath = DatabasePath(folderOrFile);
        var folder = Path.GetDirectoryName(dbPath)!;
        RefuseNetwork(folder);
        if (!create && !File.Exists(dbPath)) throw new FileNotFoundException($"No catalog in {folder}", dbPath);

        FileStream? lockFile = null;
        try
        {
            lockFile = new FileStream(Path.Combine(folder, CatalogInfo.LockFileName), FileMode.OpenOrCreate,
                                      FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
        }
        catch (IOException)
        {
            if (!readOnlyIfLocked) throw new CatalogLockedException(folder);
        }
        var readOnly = lockFile is null;
        try
        {
            var cs = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
                Pooling = false,   // the file must be released when the store is disposed
                ForeignKeys = true,
            }.ToString();
            var conn = new SqliteConnection(cs);
            conn.Open();
            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = readOnly
                    ? "PRAGMA busy_timeout = 5000;"
                    : "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA busy_timeout = 5000;";
                pragma.ExecuteNonQuery();
            }
            var version = UserVersion(conn);
            if (version > CatalogSchema.Version)
            {
                conn.Dispose();
                throw new CatalogTooNewException(version, CatalogSchema.Version);
            }
            if (version < CatalogSchema.Version)
            {
                if (readOnly)
                {
                    conn.Dispose();
                    throw new CatalogLockedException(folder);   // can't migrate without the lock
                }
                if (version > 0) BackupBeforeMigration(conn, folder);
                Migrate(conn, version);
            }
            var info = new CatalogInfo(folder, dbPath, Path.Combine(folder, CatalogInfo.PreviewsFolderName),
                                       CatalogSchema.Version, readOnly);
            return new SqliteCatalogStore(conn, info, lockFile, clock);
        }
        catch
        {
            lockFile?.Dispose();
            throw;
        }
    }

    private static string DatabasePath(string folderOrFile)
    {
        var p = Path.GetFullPath(folderOrFile);
        if (p.EndsWith(".reelkeeper", StringComparison.OrdinalIgnoreCase) || p.EndsWith(CatalogInfo.LegacyExtension, StringComparison.OrdinalIgnoreCase))
            return p;
        var current = Path.Combine(p, CatalogInfo.DatabaseFileName);
        var legacy = Path.Combine(p, CatalogInfo.LegacyDatabaseFileName);
        return !File.Exists(current) && File.Exists(legacy) ? legacy : current;   // a catalog made before the rename
    }

    private static void RefuseNetwork(string folder)
    {
        if (folder.StartsWith(@"\\", StringComparison.Ordinal))
            throw new CatalogLocationException("Catalogs can't live on a network share; choose a local folder.");
        var root = Path.GetPathRoot(folder);
        if (!string.IsNullOrEmpty(root))
        {
            try
            {
                if (new DriveInfo(root).DriveType == DriveType.Network)
                    throw new CatalogLocationException("Catalogs can't live on a network drive; choose a local folder.");
            }
            catch (ArgumentException) { /* not a drive root (e.g. a relative or odd path): let Open fail normally */ }
        }
    }

    internal static int UserVersion(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private void BackupBeforeMigration(SqliteConnection conn, string folder)
    {
        var dir = Path.Combine(folder, CatalogInfo.BackupsFolderName);
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, $"{clock.UtcNow:yyyyMMdd-HHmmss}-before-migration.reelkeeper");
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dest, Pooling = false }.ToString());
        target.Open();
        conn.BackupDatabase(target);
    }

    private static void Migrate(SqliteConnection conn, int from)
    {
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        if (from < 1)
        {
            cmd.CommandText = CatalogSchema.V1;
            cmd.ExecuteNonQuery();
        }
        if (from < 2)
        {
            cmd.CommandText = CatalogSchema.V2;
            cmd.ExecuteNonQuery();
#if REELKEEPER_TEST_HOOKS
            TestHooks.AfterWriteStatement();   // a kill here: the migration must roll back, the backup must exist
#endif
        }
        cmd.CommandText = $"PRAGMA user_version = {CatalogSchema.Version};";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }
}
