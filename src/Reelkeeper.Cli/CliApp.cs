using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.Cli;

/// <summary>Exit codes (SDD 4.12/4.13).</summary>
public static class Exit
{
    public const int Ok = 0, Failed = 1, Usage = 2, NotFound = 3, Partial = 4, Locked = 5, Cancelled = 130;
}

/// <summary>One command: what it needs and how it runs.</summary>
public sealed record Command(string Name, string Usage, string Summary, bool NeedsCatalog, bool Writes,
                             Func<Ctx, Task<int>> Run);

/// <summary>What a command handler gets: arguments, output, services, the open catalog.</summary>
public sealed class Ctx
{
    public required Args Args { get; init; }
    public required IServiceProvider Services { get; init; }
    public required TextWriter Out { get; init; }
    public required TextWriter Err { get; init; }
    public required Func<string, string?> Env { get; init; }
    public CancellationToken Cancel { get; init; }
    public bool Json => Args.Flag("json");

    /// <summary>Positionals after the command name.</summary>
    public IReadOnlyList<string> Rest { get; init; } = [];

    public T Svc<T>() where T : notnull => Services.GetRequiredService<T>();

    public ICatalogStore Store => Svc<ICatalogService>().Current
        ?? throw new UsageException("no catalog is open");

    /// <summary>--catalog, else REELKEEPER_CATALOG; a blank or whitespace-only value counts as not given.</summary>
    public string CatalogPath()
    {
        foreach (var v in new[] { Args.Get("catalog"), Env("REELKEEPER_CATALOG") })
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        throw new UsageException("no catalog: pass --catalog <folder> or set REELKEEPER_CATALOG");
    }

    /// <summary>Prints the result: the JSON document with --json, else the human text.</summary>
    public int Emit(object data, Action<TextWriter>? human = null)
    {
        if (Json || human is null) Out.WriteLine(Reelkeeper.Cli.Json.Serialize(data));
        else human(Out);
        return Exit.Ok;
    }

    /// <summary>Human text to stderr (progress, notes), so stdout stays clean for --json.</summary>
    public void Note(string text) => Err.WriteLine(text);

    public string Arg(int index, string what)
        => index < Rest.Count ? Rest[index] : throw new UsageException($"missing {what}");

    public void NoExtra(int used)
    {
        if (Rest.Count > used) throw new UsageException($"unexpected argument '{Rest[used]}'");
    }
}

public static class CliApp
{
    public static async Task<int> RunAsync(string[] argv, TextWriter stdout, TextWriter stderr,
                                           IServiceProvider services, Func<string, string?> env,
                                           CancellationToken cancel)
    {
        try
        {
            var args = Args.Parse(argv);
            var pos = args.Positionals;
            if (pos.Count == 0)
            {
                Help.Print(args.Flag("help") ? stdout : stderr);
                return args.Flag("help") ? Exit.Ok : Exit.Usage;
            }
            var (cmd, used) = Commands.Find(pos);
            if (cmd is null)
                throw new UsageException($"unknown command '{string.Join(' ', pos.Take(2))}' (try: reelkeeper --help)");
            if (args.Flag("help")) { Help.PrintCommand(stdout, cmd); return Exit.Ok; }

            var ctx = new Ctx
            {
                Args = args, Services = services, Out = stdout, Err = stderr, Env = env, Cancel = cancel,
                Rest = pos.Skip(used).ToList(),
            };
            if (cmd.NeedsCatalog)
            {
                var path = ctx.CatalogPath();
                services.GetRequiredService<ICatalogService>().Open(path, readOnlyIfLocked: !cmd.Writes);
            }
            return await cmd.Run(ctx);
        }
        catch (UsageException e) { stderr.WriteLine("reelkeeper: " + e.Message); return Exit.Usage; }
        catch (NotFoundException e) { stderr.WriteLine("reelkeeper: not found: " + e.Message); return Exit.NotFound; }
        catch (KeyNotFoundException e) { stderr.WriteLine("reelkeeper: not found: " + e.Message); return Exit.NotFound; }
        catch (FileNotFoundException e) { stderr.WriteLine("reelkeeper: not found: " + e.Message); return Exit.NotFound; }
        catch (DirectoryNotFoundException e) { stderr.WriteLine("reelkeeper: not found: " + e.Message); return Exit.NotFound; }
        catch (CatalogLockedException e) { stderr.WriteLine("reelkeeper: catalog locked: " + e.Message); return Exit.Locked; }
        catch (CatalogReadOnlyException e) { stderr.WriteLine("reelkeeper: catalog locked: " + e.Message); return Exit.Locked; }
        catch (CatalogTooNewException e) { stderr.WriteLine("reelkeeper: " + e.Message); return Exit.Usage; }
        catch (CatalogLocationException e) { stderr.WriteLine("reelkeeper: " + e.Message); return Exit.Usage; }
        catch (ArgumentException e) { stderr.WriteLine("reelkeeper: " + e.Message); return Exit.Usage; }
        catch (InvalidOperationException e) { stderr.WriteLine("reelkeeper: " + e.Message); return Exit.Usage; }
        catch (IOException e) { stderr.WriteLine("reelkeeper: " + e.Message); return Exit.Usage; }
        catch (OperationCanceledException) { stderr.WriteLine("reelkeeper: cancelled"); return Exit.Cancelled; }
        catch (System.Text.Json.JsonException e) { stderr.WriteLine("reelkeeper: bad JSON: " + e.Message.Split((char)10)[0].Trim()); return Exit.Usage; }
        // Anything unexpected: one clean line, never a stack trace (the details are for --verbose).
        catch (Exception e)
        {
            stderr.WriteLine($"reelkeeper: unexpected error ({e.GetType().Name}): {e.Message.Split((char)10)[0].Trim()}");
            if (Environment.GetEnvironmentVariable("REELKEEPER_VERBOSE") == "1") stderr.WriteLine(e.ToString());
            return Exit.Failed;
        }
    }
}
