using System.Globalization;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.Cli;

public static class OrganizeCmds
{
    static Task<int> Done(Ctx c, string what, int count)
        => Task.FromResult(c.Emit(new { Changed = count, What = what }, w => w.WriteLine($"{what}: {count} item(s)")));

    public static Task<int> Rate(Ctx c)
    {
        var text = c.Arg(0, "<0-5>");
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var r) || r > ItemRecord.MaxRating)
            throw new UsageException($"rating '{text}' is not 0-5");
        var items = Targets.Items(c, 1);
        c.Svc<IOrganizeService>().SetRating(items, r);
        return Done(c, $"rating {r}", items.Count);
    }

    public static Task<int> Flag(Ctx c)
    {
        var f = Filters.Parse<Flag>(c.Arg(0, "<pick|reject|none>"), "flag");
        var items = Targets.Items(c, 1);
        c.Svc<IOrganizeService>().SetFlag(items, f);
        return Done(c, $"flag {f}", items.Count);
    }

    public static Task<int> Label(Ctx c)
    {
        var l = Filters.Parse<ColorLabel>(c.Arg(0, "<color|none>"), "label");
        var items = Targets.Items(c, 1);
        c.Svc<IOrganizeService>().SetLabel(items, l);
        return Done(c, $"label {l}", items.Count);
    }

    static Task<int> Text(Ctx c, string what, Action<IOrganizeService, IReadOnlyCollection<ItemId>, string?> set)
    {
        string? text = null;
        var from = 0;
        if (!c.Args.Flag("clear")) { text = c.Arg(0, $"<{what} text>"); from = 1; }
        var items = Targets.Items(c, from);
        set(c.Svc<IOrganizeService>(), items, text);
        return Done(c, c.Args.Flag("clear") ? $"{what} cleared" : $"{what} set", items.Count);
    }

    public static Task<int> Title(Ctx c) => Text(c, "title", (s, i, t) => s.SetTitle(i, t));
    public static Task<int> Caption(Ctx c) => Text(c, "caption", (s, i, t) => s.SetCaption(i, t));

    static string Path(Ctx c, int index) => c.Arg(index, "<keyword path>");

    public static Task<int> KeywordAdd(Ctx c)
    {
        var path = Path(c, 0);
        if (c.Args.GetLong("trip") is { } trip)
        {
            if (c.Rest.Count > 1) throw new UsageException("give item ids OR --trip, not both");
            var kw = c.Svc<ITripService>().AddKeyword(new TripId(trip), path);
            return Task.FromResult(c.Emit(new { Keyword = kw, Trip = trip },
                w => w.WriteLine($"keyword '{path}' copied to every clip of trip {trip}")));
        }
        var items = Targets.Items(c, 1);
        var id = c.Svc<IOrganizeService>().AddKeyword(items, path);
        return Task.FromResult(c.Emit(new { Keyword = id, Changed = items.Count },
            w => w.WriteLine($"keyword '{path}': {items.Count} item(s)")));
    }

    public static Task<int> KeywordRemove(Ctx c)
    {
        var path = Path(c, 0);
        var svc = c.Svc<IOrganizeService>();
        var kw = svc.FindKeyword(path) ?? throw new NotFoundException("keyword " + path);
        if (c.Args.GetLong("trip") is { } trip)
        {
            if (c.Rest.Count > 1) throw new UsageException("give item ids OR --trip, not both");
            c.Svc<ITripService>().RemoveKeyword(new TripId(trip), kw);
            return Task.FromResult(c.Emit(new { Keyword = kw, Trip = trip },
                w => w.WriteLine($"trip {trip}'s copies of '{path}' removed")));
        }
        var items = Targets.Items(c, 1);
        svc.RemoveKeyword(items, kw);
        return Task.FromResult(c.Emit(new { Keyword = kw, Changed = items.Count },
            w => w.WriteLine($"keyword '{path}' removed from {items.Count} item(s)")));
    }

    public static Task<int> KeywordList(Ctx c)
    {
        c.NoExtra(0);
        if (c.Args.Has("item"))    // the keywords on these items, with "n of m" counts
        {
            var ids = Targets.ParseIds(c.Args.All("item"));
            var have = c.Store.GetItems(ids).Select(i => i.Id).ToHashSet();
            var missing = ids.Where(i => !have.Contains(i)).ToList();
            if (missing.Count > 0) throw new NotFoundException("item id(s) " + string.Join(", ", missing));
            var of = c.Svc<IOrganizeService>().KeywordsOf(ids);
            return Task.FromResult(c.Emit(new { Items = ids.Count, Keywords = of }, w =>
            {
                foreach (var k in of) w.WriteLine($"{k.FullPath}  ({k.ItemCount} of {ids.Count})");
            }));
        }
        var tree = c.Svc<IOrganizeService>().KeywordTree();
        return Task.FromResult(c.Emit(tree, w => { foreach (var n in tree) Print(w, n, 0); }));
    }

    static void Print(TextWriter w, KeywordNode n, int depth)
    {
        w.WriteLine($"{new string(' ', depth * 2)}{n.Name}  ({n.Count})  #{n.Id}");
        foreach (var ch in n.Children) Print(w, ch, depth + 1);
    }

    public static Task<int> KeywordRename(Ctx c)
    {
        var path = Path(c, 0);
        var name = c.Arg(1, "<new-name>");
        c.NoExtra(2);
        var svc = c.Svc<IOrganizeService>();
        var kw = svc.FindKeyword(path) ?? throw new NotFoundException("keyword " + path);
        svc.RenameKeyword(kw, name);
        return Task.FromResult(c.Emit(new { Keyword = kw, Name = name }, w => w.WriteLine($"renamed '{path}' to '{name}'")));
    }

    public static Task<int> KeywordDelete(Ctx c)
    {
        var path = Path(c, 0);
        c.NoExtra(1);
        var svc = c.Svc<IOrganizeService>();
        var kw = svc.FindKeyword(path) ?? throw new NotFoundException("keyword " + path);
        svc.DeleteKeyword(kw);
        return Task.FromResult(c.Emit(new { Deleted = kw }, w => w.WriteLine($"deleted keyword '{path}' and its children")));
    }

    public static Task<int> Suggest(Ctx c)
    {
        var items = Targets.Items(c, 0, needConfirm: false);
        var list = c.Svc<IOrganizeService>().Suggest(items, c.Args.GetInt("count") ?? 10);
        return Task.FromResult(c.Emit(list, w => { foreach (var k in list) w.WriteLine($"{k.FullPath}  ({k.ItemCount})"); }));
    }
}
