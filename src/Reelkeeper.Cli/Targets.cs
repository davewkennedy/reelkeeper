using System.Globalization;
using System.Text;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.Cli;

/// <summary>Resolves what a command acts on: item ids, or a selector (--trip, --folder, --collection, --search).</summary>
public static class Targets
{
    public static bool HasSelector(Args a)
        => a.Has("trip") || a.Has("folder") || a.Has("collection") || a.Has("search") || a.Has("date");

    /// <summary>Items from positionals[from..] or from selectors; never both. Checks that every id exists, so a bad
    /// id changes nothing.</summary>
    public static IReadOnlyList<ItemId> Items(Ctx ctx, int from, bool needConfirm = true)
    {
        var ids = ParseIds(ctx.Rest.Skip(from));
        var selector = HasSelector(ctx.Args);
        if (ids.Count > 0 && selector) throw new UsageException("give item ids OR a selector, not both");
        if (ids.Count == 0 && !selector)
            throw new UsageException("no items: give item ids or --trip/--folder/--collection/--search/--date");
        IReadOnlyList<ItemId> items;
        if (selector)
        {
            var (scope, filter) = Selector(ctx.Args);
            items = ctx.Svc<ISearchService>().Ids(scope, filter);
            if (items.Count == 0) throw new NotFoundException("the selector matched no items");
        }
        else
        {
            var found = ctx.Store.GetItems(ids);
            var have = found.Select(i => i.Id).ToHashSet();
            var missing = ids.Where(i => !have.Contains(i)).ToList();
            if (missing.Count > 0) throw new NotFoundException("item id(s) " + string.Join(", ", missing));
            items = ids;
        }
        if (needConfirm && items.Count > Limits.ConfirmThreshold && !ctx.Args.Flag("yes"))
            throw new UsageException($"{items.Count} items: more than {Limits.ConfirmThreshold}, add --yes to confirm");
        return items;
    }

    public static List<ItemId> ParseIds(IEnumerable<string> tokens)
        => tokens.SelectMany(t => t.Split(',', StringSplitOptions.RemoveEmptyEntries))
                 .Select(t => new ItemId(Args.ParseId(t, "item id"))).Distinct().ToList();

    public static (Scope, ItemFilter) Selector(Args a)
    {
        Scope? scope = null;
        void Set(Scope s)
        {
            if (scope is not null) throw new UsageException("use only one of --trip, --folder, --collection, --date");
            scope = s;
        }
        if (a.GetLong("trip") is { } t) Set(new Scope.Trip(new TripId(t)));
        if (a.Get("folder") is { } f) Set(new Scope.Folder(f));
        if (a.GetLong("collection") is { } c) Set(new Scope.Collection(new CollectionId(c)));
        if (a.Get("date") is { } d) Set(Filters.ParseDateScope(d));
        return (scope ?? Scope.Everything, Filters.Build(a));
    }

    /// <summary>Clip ids for items that must all be clips (a moment id is refused, so removing a moment can never
    /// remove its clip).</summary>
    public static IReadOnlyList<ClipId> ClipItemsOnly(Ctx ctx, IReadOnlyCollection<ItemId> items, string verb)
    {
        var records = ctx.Store.GetItems(items);
        var moment = records.FirstOrDefault(r => r.Kind == ItemKind.Moment);
        if (moment is not null)
            throw new UsageException($"{verb}: item {moment.Id} is a moment; give clip item ids only");
        return records.Select(r => r.ClipId).Distinct().ToList();
    }

    /// <summary>Clip ids for the items (a moment counts as its clip), de-duplicated.</summary>
    public static IReadOnlyList<ClipId> ClipsOf(Ctx ctx, IReadOnlyCollection<ItemId> items)
        => ctx.Store.GetItems(items).Select(i => i.ClipId).Distinct().ToList();
}

/// <summary>The filter flags shared by list, search and selectors.</summary>
public static class Filters
{
    public static ItemFilter Build(Args a)
    {
        if (a.GetLong("min-rating") is < 0 or > 5) throw new UsageException("--min-rating is 0-5");
        return new ItemFilter
        {
            Text = a.Get("search") ?? a.Get("text"),
            MinRating = a.GetInt("min-rating"),
            Flags = a.Has("flag") ? a.All("flag").SelectMany(Split).Select(s => Parse<Flag>(s, "flag")).ToHashSet() : null,
            Labels = a.Has("label") ? a.All("label").SelectMany(Split).Select(s => Parse<ColorLabel>(s, "label")).ToHashSet() : null,
            From = a.Get("from") is { } fr ? ParseDay(fr, "from") : null,
            To = a.Get("to") is { } to ? ParseDay(to, "to") : null,
            Camera = a.Get("camera"),
            Kinds = a.Has("kind") ? a.All("kind").SelectMany(Split).Select(s => Parse<ItemKind>(s, "kind")).ToHashSet() : null,
            Statuses = a.Has("status") ? a.All("status").SelectMany(Split).Select(s => Parse<ClipStatus>(s, "status")).ToHashSet() : null,
        };
    }

    public static IEnumerable<string> Split(string s)
        => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static T Parse<T>(string s, string what) where T : struct, Enum
        => Enum.TryParse<T>(s, ignoreCase: true, out var v) && Enum.IsDefined(v) ? v
           : throw new UsageException($"--{what}: '{s}' is not one of "
                                      + string.Join(", ", Enum.GetNames<T>().Select(n => n.ToLowerInvariant())));

    public static DateOnly ParseDay(string s, string what)
        => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d
           : throw new UsageException($"--{what}: '{s}' is not a date (yyyy-MM-dd)");

    public static Scope ParseDateScope(string s)
    {
        var p = s.Split('-');
        try
        {
            return p.Length switch
            {
                1 => new Scope.Date(int.Parse(p[0], CultureInfo.InvariantCulture)),
                2 => new Scope.Date(int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture)),
                3 => new Scope.Date(int.Parse(p[0], CultureInfo.InvariantCulture), int.Parse(p[1], CultureInfo.InvariantCulture),
                                    int.Parse(p[2], CultureInfo.InvariantCulture)),
                _ => throw new FormatException(),
            };
        }
        catch (FormatException) { throw new UsageException($"--date: '{s}' is not yyyy, yyyy-MM or yyyy-MM-dd"); }
    }
}

/// <summary>Times typed on the command line: 92, 1:32, 1:32.5, 00:01:32.500, 1500ms, 92s.</summary>
public static class TimeText
{
    public static TimeSpan Parse(string s, string what)
    {
        var t = s.Trim();
        var inv = CultureInfo.InvariantCulture;
        try
        {
            if (t.EndsWith("ms", StringComparison.OrdinalIgnoreCase))
                return TimeSpan.FromMilliseconds(double.Parse(t[..^2], inv));
            if (t.EndsWith('s')) t = t[..^1];
            if (!t.Contains(':')) return TimeSpan.FromSeconds(double.Parse(t, inv));
            var parts = t.Split(':');
            if (parts.Length > 3) throw new FormatException();
            double secs = 0;
            foreach (var p in parts) secs = secs * 60 + double.Parse(p, inv);
            return TimeSpan.FromSeconds(secs);
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            throw new UsageException($"{what}: '{s}' is not a time (try 92, 1:32.5 or 1500ms)");
        }
    }

    /// <summary>A signed shift like +1d2h30m, -90m, +1h15m30s.</summary>
    public static TimeSpan ParseShift(string s)
    {
        var t = s.Trim();
        var sign = 1;
        if (t.StartsWith('-')) { sign = -1; t = t[1..]; }
        else if (t.StartsWith('+')) t = t[1..];
        if (t.Length == 0) throw new UsageException("--by: empty shift");
        var total = TimeSpan.Zero;
        var num = new StringBuilder();
        foreach (var ch in t)
        {
            if (char.IsDigit(ch)) { num.Append(ch); continue; }
            if (num.Length == 0) throw new UsageException($"--by: '{s}' is not a shift (try +1d2h30m)");
            var n = double.Parse(num.ToString(), CultureInfo.InvariantCulture);
            num.Clear();
            total += ch switch
            {
                'd' => TimeSpan.FromDays(n),
                'h' => TimeSpan.FromHours(n),
                'm' => TimeSpan.FromMinutes(n),
                's' => TimeSpan.FromSeconds(n),
                _ => throw new UsageException($"--by: unit '{ch}' in '{s}' (use d, h, m, s)"),
            };
        }
        if (num.Length > 0) throw new UsageException($"--by: '{s}' ends without a unit (d, h, m, s)");
        return sign * total;
    }

    public static string Format(TimeSpan t)
        => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
