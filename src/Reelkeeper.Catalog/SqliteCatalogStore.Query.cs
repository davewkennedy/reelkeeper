using System.Globalization;
using System.Text;
using Reelkeeper.Core.Model;
using Microsoft.Data.Sqlite;

namespace Reelkeeper.Catalog;

// Queries: the grid (scope + filter + sort + window), smart rules, and the left panel's trees.
// Items are clips and moments. Trip, date, folder and camera match a moment through its clip;
// keywords, text, rating, flag and label only on the item itself (SDD 4.13). A keyword matches
// its descendants.
public sealed partial class SqliteCatalogStore
{
    private const string ItemFrom =
        " FROM items i JOIN clips c ON c.id = i.clip_id LEFT JOIN moments m ON i.kind = 'moment' AND m.id = i.ref_id ";
    private const string DurationExpr = "(CASE WHEN i.kind = 'moment' THEN m.end_ms - m.start_ms ELSE c.duration_ms END)";
    private const string SummaryCols =
        "i.id, i.kind, i.clip_id, m.id, c.path, c.name, i.title, c.captured_at, c.captured_offset, c.captured_src, " +
        "c.captured_assumed, " + DurationExpr + ", m.start_ms, m.end_ms, c.width, c.height, i.rating, i.flag, i.label, " +
        "c.status, c.duration_ms, c.imported_at_utc";

    /// <summary>Builds a WHERE clause with uniquely named parameters.</summary>
    private sealed class Where
    {
        private readonly List<string> conds = [];
        public List<(string, object?)> Args { get; } = [];
        private int n;
        public string P(object? value)
        {
            var name = $"$w{n++}";
            Args.Add((name, value));
            return name;
        }
        public void Add(string cond) => conds.Add(cond);
        public string Sql => conds.Count == 0 ? "" : " WHERE " + string.Join(" AND ", conds.Select(c => "(" + c + ")"));
    }

    public QueryPage Query(ItemQuery query)
    {
        var w = BuildWhere(query.Scope, query.Filter);
        var total = Convert.ToInt32(Scalar("SELECT COUNT(*)" + ItemFrom + w.Sql, [.. w.Args]));
        var order = OrderBy(query.Sort);
        var offset = Math.Max(0, query.Offset);
        var count = Math.Clamp(query.Count, 0, 10_000);
        var items = Rows("SELECT " + SummaryCols + ItemFrom + w.Sql + order + $" LIMIT {count} OFFSET {offset}", MapSummary, [.. w.Args]);
        return new QueryPage(items, total);
    }

    public IReadOnlyList<ItemId> QueryIds(Scope scope, ItemFilter filter)
    {
        var w = BuildWhere(scope, filter);
        return Rows("SELECT i.id" + ItemFrom + w.Sql + OrderBy(SortOrder.Default), r => new ItemId(r.GetInt64(0)), [.. w.Args]);
    }

    public int CountRule(SmartRule rule)
    {
        var w = new Where();
        w.Add(RuleSql(w, rule));
        return Convert.ToInt32(Scalar("SELECT COUNT(*)" + ItemFrom + w.Sql, [.. w.Args]));
    }

    internal int CountWhere(Scope scope, ItemFilter filter)
    {
        var w = BuildWhere(scope, filter);
        return Convert.ToInt32(Scalar("SELECT COUNT(*)" + ItemFrom + w.Sql, [.. w.Args]));
    }

    private static string OrderBy(SortOrder sort)
    {
        var dir = sort.Descending ? " DESC" : "";
        var primary = sort.Field switch
        {
            SortField.ImportedAt => "c.imported_at_utc" + dir,
            SortField.Name => "c.name COLLATE NOCASE" + dir + ", IFNULL(m.start_ms, -1)" + dir,
            SortField.Duration => DurationExpr + dir,
            SortField.Rating => "i.rating" + dir,
            _ => "c.captured_at" + dir + ", IFNULL(m.start_ms, -1)" + dir,
        };
        return " ORDER BY " + primary + ", c.captured_at, IFNULL(m.start_ms, -1), i.id";
    }

    private ItemSummary MapSummary(SqliteDataReader r)
    {
        var moment = r.GetString(1) == "moment";
        var clipCaptured = new CaptureTime(ParseLocal(r.GetString(7)), r.IsDBNull(8) ? null : r.GetInt32(8),
                                           ParseSrc(r.GetString(9)), r.GetInt64(10) != 0);
        var start = moment ? FromMs(r.GetInt64(12)) : TimeSpan.Zero;
        var end = moment ? FromMs(r.GetInt64(13)) : (TimeSpan?)null;
        return new ItemSummary
        {
            Id = new ItemId(r.GetInt64(0)),
            Kind = moment ? ItemKind.Moment : ItemKind.Clip,
            ClipId = new ClipId(r.GetInt64(2)),
            MomentId = moment ? new MomentId(r.GetInt64(3)) : null,
            Path = r.GetString(4),
            FileName = r.GetString(5),
            Title = r.IsDBNull(6) ? null : r.GetString(6),
            // A moment's time is its clip's capture time plus where it starts.
            Captured = moment ? clipCaptured with { Local = clipCaptured.Local + start } : clipCaptured,
            Duration = FromMs(r.GetInt64(11)),
            Start = start,
            End = end,
            Width = r.GetInt32(14),
            Height = r.GetInt32(15),
            Rating = r.GetInt32(16),
            Flag = (Flag)r.GetInt32(17),
            Label = (ColorLabel)r.GetInt32(18),
            Status = ParseStatus(r.GetString(19)),
            OutOfRange = moment && r.GetInt64(13) > r.GetInt64(20),
            ImportedAtUtc = ParseUtc(r.GetString(21)),
        };
    }

    // ---------------------------------------------------------------- WHERE

    private Where BuildWhere(Scope scope, ItemFilter f)
    {
        var w = new Where();
        switch (scope)
        {
            case Scope.Folder s: w.Add(FolderCond(w, s.Path, s.IncludeSubfolders)); break;
            case Scope.Trip s: w.Add($"c.id IN (SELECT clip_id FROM trip_clips WHERE trip_id = {w.P(s.Id.Value)})"); break;
            case Scope.Date s:
                {
                    var (from, to) = DateSpan(s.Year, s.Month, s.Day);
                    w.Add($"c.captured_at >= {w.P(from)} AND c.captured_at < {w.P(to)}");
                    break;
                }
            case Scope.Collection s:
                {
                    var col = GetCollection(s.Id) ?? throw new KeyNotFoundException($"collection {s.Id}");
                    // An invalid stored rule matches nothing (its summary carries the reason); never a crash.
                    w.Add(col.Kind == CollectionKind.Smart
                        ? col.Rule is null ? "0" : SafeRuleSql(w, col.Rule)
                        : $"i.id IN (SELECT item_id FROM collection_items WHERE collection_id = {w.P(s.Id.Value)})");
                    break;
                }
        }
        if (!string.IsNullOrWhiteSpace(f.Text)) w.Add(TextCond(w, f.Text));
        if (f.MinRating is { } min) w.Add($"i.rating >= {w.P(min)}");
        if (f.Flags is { Count: > 0 } flags) w.Add($"i.flag IN ({string.Join(",", flags.Select(x => w.P((int)x)))})");
        if (f.Labels is { Count: > 0 } labels) w.Add($"i.label IN ({string.Join(",", labels.Select(x => w.P((int)x)))})");
        if (f.Keywords is { Count: > 0 } kws)
            foreach (var k in kws) w.Add(KeywordCond(w, k.Value));
        if (f.From is { } fromDay) w.Add($"c.captured_at >= {w.P(Day(fromDay))}");
        if (f.To is { } toDay) w.Add($"c.captured_at < {w.P(Day(toDay.AddDays(1)))}");
        if (!string.IsNullOrWhiteSpace(f.Camera)) w.Add(CameraLike(w, f.Camera));
        if (f.Trip is { } trip) w.Add($"c.id IN (SELECT clip_id FROM trip_clips WHERE trip_id = {w.P(trip.Value)})");
        if (!string.IsNullOrWhiteSpace(f.Folder)) w.Add(FolderCond(w, f.Folder, true));
        if (f.Kinds is { Count: > 0 } kinds) w.Add($"i.kind IN ({string.Join(",", kinds.Select(k => w.P(k == ItemKind.Clip ? "clip" : "moment")))})");
        if (f.Statuses is { Count: > 0 } st) w.Add($"c.status IN ({string.Join(",", st.Select(s => w.P(StatusText(s))))})");
        return w;
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static (string From, string To) DateSpan(int year, int? month, int? day)
    {
        var start = new DateOnly(year, month ?? 1, day ?? 1);
        var end = day is not null ? start.AddDays(1) : month is not null ? start.AddMonths(1) : start.AddYears(1);
        return (Day(start), Day(end));
    }

    private static string LikeEscape(string s) => s.Replace("^", "^^").Replace("%", "^%").Replace("_", "^_");

    private static string FolderCond(Where w, string folder, bool sub)
    {
        var f = folder.TrimEnd('\\', '/');
        if (f.EndsWith(':')) f += "\\";   // a drive root "E:" -> "E:\"
        var exact = $"c.folder = {w.P(f)} COLLATE NOCASE";
        if (!sub) return exact;
        var prefix = f.EndsWith('\\') ? f : f + "\\";
        return $"{exact} OR c.folder LIKE {w.P(LikeEscape(prefix) + "%")} ESCAPE '^'";
    }

    private static string CameraLike(Where w, string camera)
        => $"(IFNULL(c.camera_make, '') || ' ' || IFNULL(c.camera_model, '')) LIKE {w.P("%" + LikeEscape(camera.Trim()) + "%")} ESCAPE '^'";

    private static string KeywordCond(Where w, long keyword)
        => $"EXISTS (SELECT 1 FROM item_keywords ik WHERE ik.item_id = i.id AND ik.keyword_id IN " +
           $"(WITH RECURSIVE kt(id) AS (SELECT {w.P(keyword)} UNION SELECT k.id FROM keywords k JOIN kt ON k.parent_id = kt.id) SELECT id FROM kt))";

    /// <summary>Free text: every word must match (prefix match), via FTS5. Quotes and operators are neutralized.</summary>
    private static string TextCond(Where w, string text)
    {
        var words = text.Split((char[])[' ', '\t', '\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(t => new string(t.Where(ch => char.IsLetterOrDigit(ch) || ch == '-' || ch == '\'').ToArray()).Replace("'", ""))
                        .Where(t => t.Length > 0)
                        .Select(t => "\"" + t + "\"*")
                        .ToArray();
        if (words.Length == 0) return "1";
        return $"i.id IN (SELECT rowid FROM search_fts WHERE search_fts MATCH {w.P(string.Join(" AND ", words))})";
    }

    // ---------------------------------------------------------------- smart rules (COL-F-003/004)

    private string RuleSql(Where w, SmartRule rule) => rule switch
    {
        RuleGroup g when g.Rules.Count == 0 => g.Match == RuleMatch.All ? "1" : "0",
        RuleGroup g => string.Join(g.Match == RuleMatch.All ? " AND " : " OR ", g.Rules.Select(r => "(" + RuleSql(w, r) + ")")),
        RuleCondition c => ConditionSql(w, c),
        _ => throw new ArgumentException("unknown rule node"),
    };

    private string ConditionSql(Where w, RuleCondition c)
    {
        string V() => c.Value ?? throw new ArgumentException($"{c.Field} {c.Op} needs a value");
        string V2() => c.Value2 ?? throw new ArgumentException($"{c.Field} Between needs Value2");
        long L(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v
                            : throw new ArgumentException($"{c.Field}: \"{s}\" is not a number");
        double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v
                              : throw new ArgumentException($"{c.Field}: \"{s}\" is not a number");
        T E<T>(string s) where T : struct, Enum => Enum.TryParse<T>(s, true, out var v) ? v
                              : throw new ArgumentException($"{c.Field}: \"{s}\" is not a {typeof(T).Name}");
        string Bad() => throw new ArgumentException($"{c.Op} doesn't apply to {c.Field}");

        string Num(string expr, Func<string, object> parse) => c.Op switch
        {
            RuleOp.Equals => $"{expr} = {w.P(parse(V()))}",
            RuleOp.NotEquals => $"{expr} <> {w.P(parse(V()))}",
            RuleOp.AtLeast => $"{expr} >= {w.P(parse(V()))}",
            RuleOp.AtMost => $"{expr} <= {w.P(parse(V()))}",
            RuleOp.Between => $"{expr} BETWEEN {w.P(parse(V()))} AND {w.P(parse(V2()))}",
            _ => Bad(),
        };

        switch (c.Field)
        {
            case RuleField.Rating: return Num("i.rating", s => L(s));
            case RuleField.Flag:
                return c.Op switch
                {
                    RuleOp.Equals => $"i.flag = {w.P((int)E<Flag>(V()))}",
                    RuleOp.NotEquals => $"i.flag <> {w.P((int)E<Flag>(V()))}",
                    _ => Bad(),
                };
            case RuleField.Label:
                return c.Op switch
                {
                    RuleOp.Equals => $"i.label = {w.P((int)E<ColorLabel>(V()))}",
                    RuleOp.NotEquals => $"i.label <> {w.P((int)E<ColorLabel>(V()))}",
                    RuleOp.IsSet => "i.label <> 0",
                    RuleOp.IsNotSet => "i.label = 0",
                    _ => Bad(),
                };
            case RuleField.Keyword:
                return c.Op switch
                {
                    RuleOp.Equals or RuleOp.Contains => KeywordCond(w, L(V())),
                    RuleOp.NotEquals => "NOT " + KeywordCond(w, L(V())),
                    RuleOp.IsSet => "EXISTS (SELECT 1 FROM item_keywords ik WHERE ik.item_id = i.id)",
                    RuleOp.IsNotSet => "NOT EXISTS (SELECT 1 FROM item_keywords ik WHERE ik.item_id = i.id)",
                    _ => Bad(),
                };
            case RuleField.CapturedDate:
                {
                    DateOnly Dt(string s) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                        ? d : throw new ArgumentException($"CapturedDate: \"{s}\" is not yyyy-MM-dd");
                    return c.Op switch
                    {
                        RuleOp.Equals => $"c.captured_at >= {w.P(Day(Dt(V())))} AND c.captured_at < {w.P(Day(Dt(V()).AddDays(1)))}",
                        RuleOp.AtLeast => $"c.captured_at >= {w.P(Day(Dt(V())))}",
                        RuleOp.AtMost => $"c.captured_at < {w.P(Day(Dt(V()).AddDays(1)))}",
                        RuleOp.Between => $"c.captured_at >= {w.P(Day(Dt(V())))} AND c.captured_at < {w.P(Day(Dt(V2()).AddDays(1)))}",
                        _ => Bad(),
                    };
                }
            case RuleField.Trip:
                return c.Op switch
                {
                    RuleOp.Equals => $"c.id IN (SELECT clip_id FROM trip_clips WHERE trip_id = {w.P(L(V()))})",
                    RuleOp.NotEquals => $"c.id NOT IN (SELECT clip_id FROM trip_clips WHERE trip_id = {w.P(L(V()))})",
                    RuleOp.IsSet => "c.id IN (SELECT tc.clip_id FROM trip_clips tc JOIN trips t ON t.id = tc.trip_id WHERE t.status <> 'Dismissed')",
                    RuleOp.IsNotSet => "c.id NOT IN (SELECT tc.clip_id FROM trip_clips tc JOIN trips t ON t.id = tc.trip_id WHERE t.status <> 'Dismissed')",
                    _ => Bad(),
                };
            case RuleField.Folder:
                return c.Op switch
                {
                    RuleOp.Equals => FolderCond(w, V(), true),
                    RuleOp.NotEquals => "NOT (" + FolderCond(w, V(), true) + ")",
                    RuleOp.Contains => $"c.folder LIKE {w.P("%" + LikeEscape(V()) + "%")} ESCAPE '^'",
                    _ => Bad(),
                };
            case RuleField.Duration: return Num(DurationExpr, s => (long)Math.Round(D(s) * 1000));
            case RuleField.Camera:
                return c.Op switch
                {
                    RuleOp.Equals or RuleOp.Contains => CameraLike(w, V()),
                    RuleOp.NotEquals => "NOT " + CameraLike(w, V()),
                    RuleOp.IsSet => "c.camera_make IS NOT NULL OR c.camera_model IS NOT NULL",
                    RuleOp.IsNotSet => "c.camera_make IS NULL AND c.camera_model IS NULL",
                    _ => Bad(),
                };
            case RuleField.Text:
                return c.Op switch
                {
                    RuleOp.Contains or RuleOp.Equals => TextCond(w, V()),
                    RuleOp.NotEquals => "NOT " + TextCond(w, V()),
                    _ => Bad(),
                };
            case RuleField.Kind:
                {
                    var k = E<ItemKind>(V()) == ItemKind.Clip ? "clip" : "moment";
                    return c.Op switch
                    {
                        RuleOp.Equals => $"i.kind = {w.P(k)}",
                        RuleOp.NotEquals => $"i.kind <> {w.P(k)}",
                        _ => Bad(),
                    };
                }
            default: return Bad();
        }
    }

    private string SafeRuleSql(Where w, SmartRule rule)
    {
        try { return RuleSql(w, rule); }
        catch (ArgumentException) { return "0"; }
    }

    /// <summary>Validates a rule by compiling it (throws ArgumentException with the reason).</summary>
    internal void ValidateRule(SmartRule rule) => RuleSql(new Where(), rule);

    // ---------------------------------------------------------------- trees (COL-F-001, DATE-F-001/002)

    public FolderNode FolderTree()
    {
        var counts = Rows("SELECT folder, COUNT(*) FROM clips GROUP BY folder COLLATE NOCASE",
                          r => (Folder: r.GetString(0), Count: r.GetInt32(1)));
        var root = new MutableNode("", "All folders");
        foreach (var (folder, count) in counts)
        {
            var node = root;
            node.Count += count;
            var parts = folder.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            var path = new StringBuilder();
            for (var i = 0; i < parts.Length; i++)
            {
                path.Append(parts[i]);
                if (i == 0 && parts[i].EndsWith(':')) path.Append('\\');
                var key = path.ToString();
                if (!node.Children.TryGetValue(key, out var child))
                    node.Children[key] = child = new MutableNode(key, i == 0 && parts[i].EndsWith(':') ? parts[i] + "\\" : parts[i]);
                child.Count += count;
                node = child;
                if (!key.EndsWith('\\')) path.Append('\\');
            }
        }
        return root.Freeze();
    }

    private sealed class MutableNode(string path, string name)
    {
        public string Path { get; } = path;
        public string Name { get; } = name;
        public int Count { get; set; }
        public SortedDictionary<string, MutableNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);
        public FolderNode Freeze() => new(Path.TrimEnd('\\') is var p && p.EndsWith(':') ? p + "\\" : Path.TrimEnd('\\'), Name, Count,
                                           Children.Values.Select(c => c.Freeze()).ToList());
    }

    public IReadOnlyList<DateNode> DateTree()
    {
        var days = Rows("SELECT substr(captured_at, 1, 10), COUNT(*) FROM clips GROUP BY 1 ORDER BY 1",
                        r => (Day: DateOnly.ParseExact(r.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), Count: r.GetInt32(1)));
        return days.GroupBy(d => d.Day.Year).Select(y => new DateNode(y.Key, null, null, y.Sum(d => d.Count),
                   y.GroupBy(d => d.Day.Month).Select(m => new DateNode(y.Key, m.Key, null, m.Sum(d => d.Count),
                       m.Select(d => new DateNode(y.Key, m.Key, d.Day.Day, d.Count, [])).ToList())).ToList()))
                   .ToList();
    }

    public IReadOnlyList<DayCount> Timeline()
        => Rows("SELECT substr(captured_at, 1, 10), COUNT(*) FROM clips GROUP BY 1 ORDER BY 1",
                r => new DayCount(DateOnly.ParseExact(r.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture), r.GetInt32(1)));
}
