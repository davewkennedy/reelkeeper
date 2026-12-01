#if REELKEEPER_TEST_HOOKS
using Microsoft.Data.Sqlite;

namespace Reelkeeper.Catalog;

/// <summary>
/// Crash-test hooks for NF-N-002 (Boomhauer's kill tests). COMPILED ONLY into a build made with
/// <c>-p:ReelkeeperTestHooks=true</c> (defines REELKEEPER_TEST_HOOKS); never in Debug or Release by
/// default, never in the installer (Peggy; a static check fails if the symbol reaches a Release build).
///
/// Even in a hooks build nothing happens unless BOTH are set:
///   REELKEEPER_TEST_HOOKS=1
///   REELKEEPER_CRASH_AFTER=&lt;n&gt;   kill the process (Environment.FailFast: no cleanup, no rollback) right after
///                              the n-th SQL statement executed inside a write transaction or a migration.
/// </summary>
public static class TestHooks
{
    private static readonly int crashAfter = Read();
    private static int executed;

    private static int Read()
        => Environment.GetEnvironmentVariable("REELKEEPER_TEST_HOOKS") == "1" &&
           int.TryParse(Environment.GetEnvironmentVariable("REELKEEPER_CRASH_AFTER"), out var n) && n > 0 ? n : 0;

    /// <summary>Called after each statement that runs inside a write transaction or migration.</summary>
    internal static void AfterWriteStatement()
    {
        if (crashAfter == 0) return;
        if (Interlocked.Increment(ref executed) >= crashAfter)
            Environment.FailFast($"REELKEEPER_CRASH_AFTER={crashAfter}: simulated crash inside a transaction (test hook)");
    }

    /// <summary>Creates a schema-1 catalog (for migration crash tests): catalog.reelkeeper with user_version 1.</summary>
    public static void CreateV1Catalog(string folder)
    {
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, Core.Model.CatalogInfo.PreviewsFolderName));
        var db = Path.Combine(folder, Core.Model.CatalogInfo.DatabaseFileName);
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = CatalogSchema.V1 + "\nPRAGMA user_version = 1;";
        cmd.ExecuteNonQuery();
    }
}
#endif
