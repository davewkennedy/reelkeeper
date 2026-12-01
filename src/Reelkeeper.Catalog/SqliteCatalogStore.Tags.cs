using System.Text;
using System.Text.Json;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Catalog;

// Keywords, trips, collections and the search index.
public sealed partial class SqliteCatalogStore
{
    // ---------------------------------------------------------------- keywords

    public KeywordId GetOrCreateKeyword(KeywordId? parent, string name)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("a keyword needs a name", nameof(name));
        if (name.Contains(Keyword.PathSeparator, StringComparison.Ordinal) || name.Contains('|'))
            throw new ArgumentException("a keyword name can't contain '>' or '|'", nameof(name));
        return Write(() =>
        {
            var existing = Scalar("SELECT id FROM keywords WHERE IFNULL(parent_id, 0) = $p AND name = $n COLLATE NOCASE",
                                  ("$p", parent?.Value ?? 0), ("$n", name));
            if (existing is not null) return new KeywordId(Convert.ToInt64(existing));
            if (parent is { } p && GetKeyword(p) is null) throw new KeyNotFoundException($"keyword {p}");
            return new KeywordId(Insert("INSERT INTO keywords (parent_id, name) VALUES ($p, $n)", ("$p", parent?.Value), ("$n", name)));
        });
    }

    public Keyword? GetKeyword(KeywordId id)
        => Rows("SELECT id, parent_id, name FROM keywords WHERE id = $id", MapKeyword, ("$id", id.Value)).FirstOrDefault();

    public IReadOnlyList<Keyword> AllKeywords()
        => Rows("SELECT id, parent_id, name FROM keywords ORDER BY name COLLATE NOCASE, id", MapKeyword);

    private static Keyword MapKeyword(Microsoft.Data.Sqlite.SqliteDataReader r)
        => new(new KeywordId(r.GetInt64(0)), r.IsDBNull(1) ? null : new KeywordId(r.GetInt64(1)), r.GetString(2));

    public void RenameKeyword(KeywordId id, string name) => Write(() =>
    {
        var k = GetKeyword(id) ?? throw new KeyNotFoundException($"keyword {id}");
        name = name.Trim();
        if (name.Length == 0 || name.Contains(Keyword.PathSeparator, StringComparison.Ordinal) || name.Contains('|'))
            throw new ArgumentException("invalid keyword name", nameof(name));
        if (Scalar("SELECT id FROM keywords WHERE IFNULL(parent_id, 0) = $p AND name = $n COLLATE NOCASE AND id <> $id",
                   ("$p", k.ParentId?.Value ?? 0), ("$n", name), ("$id", id.Value)) is not null)
            throw new ArgumentException($"a sibling keyword \"{name}\" already exists", nameof(name));
        Exec("UPDATE keywords SET name = $n WHERE id = $id", ("$n", name), ("$id", id.Value));
        RefreshSearch(ItemsWithKeywordTree(id));
    });

    public void DeleteKeyword(KeywordId id) => Write(() =>
    {
        var affected = ItemsWithKeywordTree(id);
        Exec("DELETE FROM keywords WHERE id = $id", ("$id", id.Value));   // cascades descendants and assignments
        RefreshSearch(affected);
    });

    public void AddKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword, KeywordSource source)
    {
        if (GetKeyword(keyword) is null) throw new KeyNotFoundException($"keyword {keyword}");
        var now = NowUtc();
        ForChunks(items.Select(i => i.Value), (sql, args) =>
        {
            Exec($"INSERT OR IGNORE INTO item_keywords (item_id, keyword_id, source, assigned_at_utc) " +
                 $"SELECT id, $k, $s, $t FROM items WHERE id IN ({sql})",
                 [.. args, ("$k", keyword.Value), ("$s", source.ToString()), ("$t", now)]);
            // Re-assigning refreshes "recently used".
            Exec($"UPDATE item_keywords SET assigned_at_utc = $t WHERE keyword_id = $k AND source = $s AND item_id IN ({sql})",
                 [.. args, ("$k", keyword.Value), ("$s", source.ToString()), ("$t", now)]);
            RefreshSearch(args.Select(a => (long)a.Item2!));
        });
    }

    public void RemoveKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword, KeywordSource? source)
        => ForChunks(items.Select(i => i.Value), (sql, args) =>
        {
            if (source is { } s)
                Exec($"DELETE FROM item_keywords WHERE keyword_id = $k AND source = $s AND item_id IN ({sql})",
                     [.. args, ("$k", keyword.Value), ("$s", s.ToString())]);
            else
                Exec($"DELETE FROM item_keywords WHERE keyword_id = $k AND item_id IN ({sql})", [.. args, ("$k", keyword.Value)]);
            RefreshSearch(args.Select(a => (long)a.Item2!));
        });

    public IReadOnlyDictionary<KeywordId, int> KeywordCounts(IReadOnlyCollection<ItemId> items)
    {
        var counts = new Dictionary<KeywordId, int>();
        foreach (var chunk in items.Select(i => i.Value).Distinct().Chunk(500))
        {
            var (sql, args) = InList(chunk);
            foreach (var (k, n) in Rows($"SELECT keyword_id, COUNT(DISTINCT item_id) FROM item_keywords WHERE item_id IN ({sql}) GROUP BY keyword_id",
                                        r => (new KeywordId(r.GetInt64(0)), r.GetInt32(1)), args))
                counts[k] = counts.GetValueOrDefault(k) + n;
        }
        return counts;
    }

    public IReadOnlyList<KeywordId> RecentKeywords(int count)
        => Rows("SELECT keyword_id FROM item_keywords WHERE source = 'user' GROUP BY keyword_id " +
                "ORDER BY MAX(assigned_at_utc) DESC, keyword_id DESC LIMIT $n",
                r => new KeywordId(r.GetInt64(0)), ("$n", count));

    /// <summary>The keyword and its descendants (recursive), as SQL usable in IN (...).</summary>
    internal const string KeywordTreeSql =
        "WITH RECURSIVE kt(id) AS (SELECT $kw UNION SELECT k.id FROM keywords k JOIN kt ON k.parent_id = kt.id) SELECT id FROM kt";

    private List<long> ItemsWithKeywordTree(KeywordId id)
        => Rows($"SELECT DISTINCT item_id FROM item_keywords WHERE keyword_id IN ({KeywordTreeSql})", r => r.GetInt64(0), ("$kw", id.Value));

    /// <summary>"Places > California > Borrego" for a keyword id (cached per call site).</summary>
    private string KeywordPath(long id, Dictionary<long, (long? Parent, string Name)> all)
    {
        var parts = new List<string>();
        for (long? cur = id; cur is { } c && all.TryGetValue(c, out var k); cur = k.Parent) parts.Add(k.Name);
        parts.Reverse();
        return string.Join(" > ", parts);
    }

    private Dictionary<long, (long? Parent, string Name)> KeywordTable()
        => Rows("SELECT id, parent_id, name FROM keywords", r => (r.GetInt64(0), r.IsDBNull(1) ? (long?)null : r.GetInt64(1), r.GetString(2)))
           .ToDictionary(x => x.Item1, x => (x.Item2, x.Item3));

    // ---------------------------------------------------------------- search index (FIND-F-001/003)

    /// <summary>Rebuilds the search rows of these items: title, caption, keyword paths; clips also their file name
    /// (a moment matches on its own text only, SDD 4.13).</summary>
    private void RefreshSearch(IEnumerable<long> itemIds)
    {
        var ids = itemIds.Distinct().ToArray();
        if (ids.Length == 0) return;
        var table = KeywordTable();
        foreach (var chunk in ids.Chunk(500))
        {
            var (sql, args) = InList(chunk);
            var rows = Rows($"SELECT i.id, i.kind, i.title, i.caption, c.name FROM items i JOIN clips c ON c.id = i.clip_id WHERE i.id IN ({sql})",
                            r => (Id: r.GetInt64(0), Clip: r.GetString(1) == "clip", Title: r.IsDBNull(2) ? null : r.GetString(2),
                                  Caption: r.IsDBNull(3) ? null : r.GetString(3), Name: r.GetString(4)), args);
            var kws = Rows($"SELECT DISTINCT item_id, keyword_id FROM item_keywords WHERE item_id IN ({sql})",
                           r => (r.GetInt64(0), r.GetInt64(1)), args).ToLookup(x => x.Item1, x => x.Item2);
            Exec($"DELETE FROM search_fts WHERE rowid IN ({sql})", args);
            foreach (var row in rows)
            {
                var body = new StringBuilder();
                if (row.Clip) body.Append(row.Name).Append(' ').Append(Path.GetFileNameWithoutExtension(row.Name).Replace('_', ' ')).Append('\n');
                if (row.Title is not null) body.Append(row.Title).Append('\n');
                if (row.Caption is not null) body.Append(row.Caption).Append('\n');
                foreach (var k in kws[row.Id]) body.Append(KeywordPath(k, table)).Append('\n');
                Exec("INSERT INTO search_fts (rowid, body) VALUES ($id, $b)", ("$id", row.Id), ("$b", body.ToString()));
            }
        }
    }

    // ---------------------------------------------------------------- trips

    public TripId AddTrip(string name, TripStatus status, IReadOnlyCollection<ClipId> clips) => Write(() =>
    {
        var id = new TripId(Insert("INSERT INTO trips (name, status, start_at, end_at) VALUES ($n, $s, '', '')",
                                   ("$n", name), ("$s", status.ToString())));
        SetTripClips(id, clips);
        return id;
    });

    public Trip? GetTrip(TripId id)
    {
        var t = Rows("SELECT id, name, status, start_at, end_at FROM trips WHERE id = $id",
                     r => (Id: r.GetInt64(0), Name: r.GetString(1), Status: Enum.Parse<TripStatus>(r.GetString(2)),
                           Start: r.GetString(3), End: r.GetString(4)), ("$id", id.Value)).FirstOrDefault();
        if (t.Name is null) return null;
        return new Trip
        {
            Id = new TripId(t.Id), Name = t.Name, Status = t.Status,
            StartLocal = t.Start.Length > 0 ? ParseLocal(t.Start) : default,
            EndLocal = t.End.Length > 0 ? ParseLocal(t.End) : default,
            Clips = Rows("SELECT tc.clip_id FROM trip_clips tc JOIN clips c ON c.id = tc.clip_id WHERE tc.trip_id = $id " +
                         "ORDER BY c.captured_at, c.id", r => new ClipId(r.GetInt64(0)), ("$id", id.Value)),
        };
    }

    public IReadOnlyList<TripSummary> Trips(TripStatus? status = null)
        => Rows("SELECT t.id, t.name, t.status, t.start_at, t.end_at, (SELECT COUNT(*) FROM trip_clips tc WHERE tc.trip_id = t.id) " +
                "FROM trips t WHERE $s IS NULL OR t.status = $s ORDER BY t.start_at DESC, t.id DESC",
                r => new TripSummary(new TripId(r.GetInt64(0)), r.GetString(1), Enum.Parse<TripStatus>(r.GetString(2)),
                                     r.GetString(3).Length > 0 ? ParseLocal(r.GetString(3)) : default,
                                     r.GetString(4).Length > 0 ? ParseLocal(r.GetString(4)) : default, r.GetInt32(5)),
                ("$s", status?.ToString()));

    public void UpdateTrip(TripId id, string name, TripStatus status) => Write(() =>
    {
        if (Exec("UPDATE trips SET name = $n, status = $s WHERE id = $id", ("$n", name), ("$s", status.ToString()), ("$id", id.Value)) == 0)
            throw new KeyNotFoundException($"trip {id}");
    });

    public void SetTripClips(TripId id, IReadOnlyCollection<ClipId> clips) => Write(() =>
    {
        if (Scalar("SELECT id FROM trips WHERE id = $id", ("$id", id.Value)) is null) throw new KeyNotFoundException($"trip {id}");
        // A clip is in at most one non-dismissed trip (SDD 4.11): taking a clip removes it from any other live trip.
        var status = (string)Scalar("SELECT status FROM trips WHERE id = $id", ("$id", id.Value))!;
        Exec("DELETE FROM trip_clips WHERE trip_id = $id", ("$id", id.Value));
        foreach (var chunk in clips.Select(c => c.Value).Distinct().Chunk(500))
        {
            var (sql, args) = InList(chunk);
            if (status != nameof(TripStatus.Dismissed))
                Exec($"DELETE FROM trip_clips WHERE clip_id IN ({sql}) AND trip_id IN (SELECT id FROM trips WHERE status <> 'Dismissed')", args);
            Exec($"INSERT INTO trip_clips (trip_id, clip_id) SELECT $t, id FROM clips WHERE id IN ({sql})", [.. args, ("$t", id.Value)]);
        }
        Exec("UPDATE trips SET start_at = IFNULL((SELECT MIN(c.captured_at) FROM trip_clips tc JOIN clips c ON c.id = tc.clip_id WHERE tc.trip_id = $id), ''), " +
             "end_at = IFNULL((SELECT MAX(c.captured_at) FROM trip_clips tc JOIN clips c ON c.id = tc.clip_id WHERE tc.trip_id = $id), '') WHERE id = $id",
             ("$id", id.Value));
        Exec("DELETE FROM trips WHERE id <> $id AND status <> 'Dismissed' AND id NOT IN (SELECT trip_id FROM trip_clips)", ("$id", id.Value));
    });

    public void DeleteTrip(TripId id) => Write(() =>
    {
        // Trip-sourced keyword copies go with the trip (SDD 4.13).
        Exec("DELETE FROM item_keywords WHERE source = $s", ("$s", KeywordSource.FromTrip(id).ToString()));
        Exec("DELETE FROM trips WHERE id = $id", ("$id", id.Value));
    });

    public void RetagKeywordSource(TripId from, TripId to) => Write(() =>
    {
        var f = KeywordSource.FromTrip(from).ToString();
        // Rows already present under the target source would collide on the key: keep those, drop the duplicates.
        Exec("UPDATE OR IGNORE item_keywords SET source = $t WHERE source = $f", ("$t", KeywordSource.FromTrip(to).ToString()), ("$f", f));
        Exec("DELETE FROM item_keywords WHERE source = $f", ("$f", f));
    });

    public TripId? TripOfClip(ClipId clip)
        => Scalar("SELECT tc.trip_id FROM trip_clips tc JOIN trips t ON t.id = tc.trip_id WHERE tc.clip_id = $c AND t.status <> 'Dismissed' LIMIT 1",
                  ("$c", clip.Value)) is { } v ? new TripId(Convert.ToInt64(v)) : null;

    // ---------------------------------------------------------------- collections

    internal static string SerializeRule(SmartRule rule) => Core.Services.SmartRuleJson.Serialize(rule);

    /// <summary>A stored rule, validated; (null, reason) when it can't be used (Peggy: never crash the catalog).</summary>
    internal static (SmartRule? Rule, string? Error) ReadRule(string? json)
    {
        if (json is null) return (null, "the smart collection has no rule");
        try { return (Core.Services.SmartRuleJson.Parse(json), null); }
        catch (ArgumentException e) { return (null, "invalid rule: " + e.Message); }
    }

    public CollectionId AddCollection(string name, CollectionKind kind, SmartRule? rule)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("a collection needs a name", nameof(name));
        if (kind == CollectionKind.Smart && rule is null) throw new ArgumentException("a smart collection needs a rule", nameof(rule));
        return Write(() => new CollectionId(Insert("INSERT INTO collections (name, kind, rule_json) VALUES ($n, $k, $r)",
            ("$n", name.Trim()), ("$k", kind == CollectionKind.Smart ? "smart" : "manual"),
            ("$r", kind == CollectionKind.Smart ? SerializeRule(rule!) : null))));
    }

    public Collection? GetCollection(CollectionId id)
        => Rows("SELECT id, name, kind, rule_json FROM collections WHERE id = $id",
                r =>
                {
                    var smart = r.GetString(2) == "smart";
                    var (rule, error) = smart ? ReadRule(r.IsDBNull(3) ? null : r.GetString(3)) : (null, null);
                    return new Collection
                    {
                        Id = new CollectionId(r.GetInt64(0)), Name = r.GetString(1),
                        Kind = smart ? CollectionKind.Smart : CollectionKind.Manual, Rule = rule, RuleError = error,
                    };
                }, ("$id", id.Value)).FirstOrDefault();

    public IReadOnlyList<CollectionSummary> Collections()
    {
        var list = Rows("SELECT id, name, kind, rule_json FROM collections ORDER BY name COLLATE NOCASE, id",
                        r => (Id: new CollectionId(r.GetInt64(0)), Name: r.GetString(1), Smart: r.GetString(2) == "smart",
                              Rule: r.IsDBNull(3) ? null : r.GetString(3)));
        return list.Select(c =>
        {
            if (!c.Smart)
                return new CollectionSummary(c.Id, c.Name, CollectionKind.Manual,
                    Convert.ToInt32(Scalar("SELECT COUNT(*) FROM collection_items WHERE collection_id = $c", ("$c", c.Id.Value))));
            var (rule, error) = ReadRule(c.Rule);
            return rule is null
                ? new CollectionSummary(c.Id, c.Name, CollectionKind.Smart, 0, error)
                : new CollectionSummary(c.Id, c.Name, CollectionKind.Smart, CountWhere(new Scope.Collection(c.Id), ItemFilter.None));
        }).ToList();
    }

    public void UpdateCollection(CollectionId id, string name, SmartRule? rule) => Write(() =>
    {
        var c = GetCollection(id) ?? throw new KeyNotFoundException($"collection {id}");
        if (c.Kind == CollectionKind.Smart && rule is null) throw new ArgumentException("a smart collection needs a rule");
        Exec("UPDATE collections SET name = $n, rule_json = $r WHERE id = $id", ("$n", name.Trim()),
             ("$r", c.Kind == CollectionKind.Smart ? SerializeRule(rule!) : null), ("$id", id.Value));
    });

    public void DeleteCollection(CollectionId id) => Write(() =>
    {
        if (Exec("DELETE FROM collections WHERE id = $id", ("$id", id.Value)) == 0) throw new KeyNotFoundException($"collection {id}");
    });

    public void AddToCollection(CollectionId id, IReadOnlyCollection<ItemId> items)
    {
        var c = GetCollection(id) ?? throw new KeyNotFoundException($"collection {id}");
        if (c.Kind == CollectionKind.Smart) throw new InvalidOperationException("items can't be added to a smart collection");
        ForChunks(items.Select(i => i.Value), (sql, args) =>
            Exec($"INSERT OR IGNORE INTO collection_items (collection_id, item_id) SELECT $c, id FROM items WHERE id IN ({sql})",
                 [.. args, ("$c", id.Value)]));
    }

    public void RemoveFromCollection(CollectionId id, IReadOnlyCollection<ItemId> items)
        => ForChunks(items.Select(i => i.Value), (sql, args) =>
            Exec($"DELETE FROM collection_items WHERE collection_id = $c AND item_id IN ({sql})", [.. args, ("$c", id.Value)]));
}
