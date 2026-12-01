using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.Cli;

public static class CollectionCmds
{
    static CollectionId ColArg(Ctx c, int index)
        => new(Args.ParseId(c.Arg(index, "<collection-id>"), "collection id"));

    public static Task<int> List(Ctx c)
    {
        c.NoExtra(0);
        var list = c.Svc<ICollectionService>().List();
        return Task.FromResult(c.Emit(list, w =>
        {
            foreach (var x in list) w.WriteLine($"{x.Id.Value,5} {x.Kind,-6} {x.ItemCount,6} items  {x.Name}");
        }));
    }

    public static Task<int> Create(Ctx c)
    {
        var name = c.Arg(0, "<name>");
        c.NoExtra(1);
        var id = c.Svc<ICollectionService>().Create(name);
        return Task.FromResult(c.Emit(new { Collection = id }, w => w.WriteLine($"collection {id} created")));
    }

    /// <summary>Any bad rule (malformed JSON, wrong shape, failed validation) is a usage error, never a crash.</summary>
    static SmartRule ParseRule(ICollectionService svc, string json)
    {
        try { return svc.ParseRule(json) ?? throw new UsageException("bad smart-collection rule: empty"); }
        catch (Exception e) when (e is System.Text.Json.JsonException or NullReferenceException or FormatException
                                      or InvalidCastException or ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UsageException("bad smart-collection rule: " + e.Message.Split('\n')[0].Trim());
        }
    }

    /// <summary>--rule is a file path if one exists, else inline JSON.</summary>
    public static Task<int> Smart(Ctx c)
    {
        var name = c.Arg(0, "<name>");
        c.NoExtra(1);
        var rule = c.Args.Require("rule");
        var json = File.Exists(rule) ? File.ReadAllText(rule) : rule;
        var svc = c.Svc<ICollectionService>();
        var parsed = ParseRule(svc, json);
        var id = svc.CreateSmart(name, parsed);
        return Task.FromResult(c.Emit(new { Collection = id }, w => w.WriteLine($"smart collection {id} created")));
    }

    public static Task<int> Show(Ctx c)
    {
        var id = ColArg(c, 0);
        c.NoExtra(1);
        var svc = c.Svc<ICollectionService>();
        var col = svc.Get(id) ?? throw new NotFoundException("collection " + id);
        var rule = col.Rule is null ? null : svc.FormatRule(col.Rule);
        return Task.FromResult(c.Emit(new { Collection = col, RuleText = rule }, w =>
        {
            w.WriteLine($"collection {col.Id}  {col.Kind}  {col.Name}");
            if (rule is not null) w.WriteLine(rule);
        }));
    }

    public static Task<int> SetRule(Ctx c)
    {
        var id = ColArg(c, 0);
        c.NoExtra(1);
        var rule = c.Args.Require("rule");
        var svc = c.Svc<ICollectionService>();
        var parsed = ParseRule(svc, File.Exists(rule) ? File.ReadAllText(rule) : rule);
        svc.SetRule(id, parsed);
        return Task.FromResult(c.Emit(new { Collection = id }, w => w.WriteLine($"rule of collection {id} changed")));
    }

    /// <summary>The smart-collection editor's live count, from the command line: saves nothing.</summary>
    public static Task<int> Count(Ctx c)
    {
        c.NoExtra(0);
        var rule = c.Args.Require("rule");
        var parsed = ParseRule(c.Svc<ICollectionService>(), File.Exists(rule) ? File.ReadAllText(rule) : rule);
        int n;
        try { n = c.Svc<ISearchService>().CountMatches(parsed); }
        catch (Exception e) when (e is NullReferenceException or InvalidCastException or KeyNotFoundException or FormatException)
        {
            throw new UsageException("bad smart-collection rule: " + e.Message.Split('\n')[0].Trim());
        }
        return Task.FromResult(c.Emit(new { Matches = n }, w => w.WriteLine($"{n} item(s) match")));
    }

    public static Task<int> Add(Ctx c)
    {
        var id = ColArg(c, 0);
        var items = Targets.Items(c, 1);
        c.Svc<ICollectionService>().Add(id, items);
        return Task.FromResult(c.Emit(new { Collection = id, Added = items.Count },
            w => w.WriteLine($"added {items.Count} item(s) to collection {id}")));
    }

    public static Task<int> Remove(Ctx c)
    {
        var id = ColArg(c, 0);
        var items = Targets.Items(c, 1);
        c.Svc<ICollectionService>().Remove(id, items);
        return Task.FromResult(c.Emit(new { Collection = id, Removed = items.Count },
            w => w.WriteLine($"removed {items.Count} item(s) from collection {id}")));
    }

    public static Task<int> Rename(Ctx c)
    {
        var id = ColArg(c, 0);
        var name = c.Arg(1, "<name>");
        c.NoExtra(2);
        c.Svc<ICollectionService>().Rename(id, name);
        return Task.FromResult(c.Emit(new { Collection = id, Name = name }, w => w.WriteLine($"collection {id} renamed")));
    }

    public static Task<int> Delete(Ctx c)
    {
        var id = ColArg(c, 0);
        c.NoExtra(1);
        c.Svc<ICollectionService>().Delete(id);
        return Task.FromResult(c.Emit(new { Deleted = id }, w => w.WriteLine($"collection {id} deleted (its items are untouched)")));
    }

    static int XmpResult(Ctx c, string verb, XmpReport r)
    {
        var code = r.Errors.Count > 0 ? Exit.Partial : Exit.Ok;
        c.Emit(new { Done = r.Done, Errors = r.Errors, ExitCode = code }, w =>
        {
            w.WriteLine($"{verb} {r.Done} sidecar(s), {r.Errors.Count} error(s)");
            foreach (var e in r.Errors) w.WriteLine($"  error {e.Path}: {e.Reason}");
        });
        return code;
    }

    public static async Task<int> XmpWrite(Ctx c)
    {
        var clips = Targets.ClipsOf(c, Targets.Items(c, 0));
        return XmpResult(c, "wrote", await c.Svc<IXmpService>().WriteAsync(clips, c.Cancel));
    }

    public static async Task<int> XmpRead(Ctx c)
    {
        var clips = Targets.ClipsOf(c, Targets.Items(c, 0));
        return XmpResult(c, "read", await c.Svc<IXmpService>().ReadAsync(clips, c.Cancel));
    }
}
