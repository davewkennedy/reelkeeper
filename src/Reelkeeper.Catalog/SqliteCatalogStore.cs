using System.Globalization;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Microsoft.Data.Sqlite;

namespace Reelkeeper.Catalog;

/// <summary>
/// ICatalogStore over one SQLite connection (SDD 4.1). Every public method is atomic; Begin()
/// opens a transaction that every call joins until Commit, and nested Begin() calls join the
/// outer one (a nested scope disposed without Commit dooms the whole transaction). Not
/// thread-safe: the services serialize access.
/// </summary>
public sealed partial class SqliteCatalogStore : ICatalogStore
{
    private readonly SqliteConnection conn;
    private readonly FileStream? lockFile;
    private readonly IClock clock;
    private SqliteTransaction? tx;
    private int depth;
    private bool doomed;

    internal SqliteCatalogStore(SqliteConnection conn, CatalogInfo info, FileStream? lockFile, IClock clock)
    {
        this.conn = conn;
        this.lockFile = lockFile;
        this.clock = clock;
        Info = info;
    }

    public CatalogInfo Info { get; }

    private bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        tx?.Dispose();
        tx = null;
        if (!Info.ReadOnly)
        {
            try { Exec("PRAGMA wal_checkpoint(TRUNCATE);"); } catch (SqliteException) { /* best effort */ }
        }
        conn.Dispose();
        lockFile?.Dispose();
    }

    // ---------------------------------------------------------------- transactions

    public IStoreTransaction Begin()
    {
        WriteGuard();
        if (depth++ == 0)
        {
            tx = conn.BeginTransaction(deferred: false);
            doomed = false;
        }
        return new TxScope(this);
    }

    private sealed class TxScope(SqliteCatalogStore store) : IStoreTransaction
    {
        private bool done;
        public void Commit()
        {
            if (done) throw new InvalidOperationException("already committed");
            done = true;
            store.End(commit: true);
        }
        public void Dispose()
        {
            if (done) return;
            done = true;
            store.End(commit: false);
        }
    }

    private void End(bool commit)
    {
        if (!commit) doomed = true;
        if (--depth > 0) return;
        var t = tx!;
        tx = null;
        try
        {
            if (doomed) t.Rollback(); else t.Commit();
        }
        finally
        {
            t.Dispose();
        }
    }

    /// <summary>Runs a write atomically: joins the open transaction or makes its own.</summary>
    private T Write<T>(Func<T> body)
    {
        using var scope = Begin();
        var result = body();
        scope.Commit();
        return result;
    }

    private void Write(Action body) => Write(() => { body(); return 0; });

    private void WriteGuard()
    {
        if (Info.ReadOnly) throw new CatalogReadOnlyException();
    }

    public void Backup(string destinationPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destinationPath))!);
        using var target = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destinationPath, Pooling = false }.ToString());
        target.Open();
        conn.BackupDatabase(target);
    }

    // ---------------------------------------------------------------- SQL helpers

    private SqliteCommand Cmd(string sql, params (string Name, object? Value)[] args)
    {
        var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    private int Exec(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        var n = cmd.ExecuteNonQuery();
#if REELKEEPER_TEST_HOOKS
        if (tx is not null) TestHooks.AfterWriteStatement();
#endif
        return n;
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    private long Insert(string sql, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql + " RETURNING id;", args);
        var id = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
#if REELKEEPER_TEST_HOOKS
        if (tx is not null) TestHooks.AfterWriteStatement();
#endif
        return id;
    }

    private List<T> Rows<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        using var cmd = Cmd(sql, args);
        using var r = cmd.ExecuteReader();
        var list = new List<T>();
        while (r.Read()) list.Add(map(r));
        return list;
    }

    /// <summary>A parameter list "$p0,$p1,..." for IN (...) over ids.</summary>
    private static (string Sql, (string, object?)[] Args) InList(IEnumerable<long> ids, string prefix = "p")
    {
        var a = ids.Distinct().Select((v, i) => ($"${prefix}{i}", (object?)v)).ToArray();
        return (a.Length == 0 ? "NULL" : string.Join(",", a.Select(x => x.Item1)), a);
    }

    /// <summary>Runs a statement for each id chunk (SQLite's parameter limit), atomically.</summary>
    private void ForChunks(IEnumerable<long> ids, Action<string, (string, object?)[]> run)
    {
        var all = ids.Distinct().ToArray();
        Write(() =>
        {
            foreach (var chunk in all.Chunk(500))
            {
                var (sql, args) = InList(chunk);
                run(sql, args);
            }
        });
    }

    // ---------------------------------------------------------------- value formats

    internal const string LocalFormat = "yyyy-MM-ddTHH:mm:ss.fff";
    internal const string UtcFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";

    internal static string Local(DateTime t) => t.ToString(LocalFormat, CultureInfo.InvariantCulture);
    internal static string Utc(DateTime t) => DateTime.SpecifyKind(t.Kind == DateTimeKind.Local ? t.ToUniversalTime() : t, DateTimeKind.Utc)
                                               .ToString(UtcFormat, CultureInfo.InvariantCulture);
    internal static DateTime ParseLocal(string s) => DateTime.SpecifyKind(
        DateTime.ParseExact(s, LocalFormat, CultureInfo.InvariantCulture), DateTimeKind.Unspecified);
    internal static DateTime ParseUtc(string s) => DateTime.ParseExact(s, UtcFormat, CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    internal static string Src(CaptureSource s) => s switch
    {
        CaptureSource.QuickTimeCreationDate => "quicktime_creationdate",
        CaptureSource.CreationTime => "creation_time",
        CaptureSource.FileName => "filename",
        CaptureSource.FileMtime => "file_mtime",
        _ => "user",
    };

    internal static CaptureSource ParseSrc(string s) => s switch
    {
        "quicktime_creationdate" => CaptureSource.QuickTimeCreationDate,
        "creation_time" => CaptureSource.CreationTime,
        "filename" => CaptureSource.FileName,
        "file_mtime" => CaptureSource.FileMtime,
        _ => CaptureSource.User,
    };

    internal static string StatusText(ClipStatus s) => s.ToString().ToLowerInvariant();
    internal static ClipStatus ParseStatus(string s) => Enum.Parse<ClipStatus>(s, ignoreCase: true);

    private string NowUtc() => Utc(clock.UtcNow);

    private static long Ms(TimeSpan t) => (long)Math.Round(t.TotalMilliseconds);
    private static TimeSpan FromMs(long ms) => TimeSpan.FromMilliseconds(ms);
}
