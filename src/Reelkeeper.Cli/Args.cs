namespace Reelkeeper.Cli;

/// <summary>Bad command line (exit 2).</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>Something named on the command line doesn't exist (exit 3).</summary>
public sealed class NotFoundException(string message) : Exception(message);

/// <summary>Parsed command line: positionals, --name value options (repeatable) and --flags.</summary>
public sealed class Args
{
    /// <summary>Options that take no value.</summary>
    public static readonly IReadOnlySet<string> FlagNames = new HashSet<string>
        { "json", "dry-run", "desc", "help", "yes", "no-relink", "quiet", "no-wait", "relink-offline", "default", "clear" };

    public IReadOnlyList<string> Positionals { get; }
    readonly Dictionary<string, List<string>> _options;
    readonly HashSet<string> _flags;

    Args(List<string> pos, Dictionary<string, List<string>> opts, HashSet<string> flags)
    { Positionals = pos; _options = opts; _flags = flags; }

    public static Args Parse(IEnumerable<string> tokens)
    {
        var pos = new List<string>();
        var opts = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = tokens.ToList();
        var onlyPositional = false;
        for (var i = 0; i < list.Count; i++)
        {
            var t = list[i];
            if (onlyPositional || !t.StartsWith("--") || t.Length == 2)
            {
                if (!onlyPositional && t == "--") { onlyPositional = true; continue; }
                pos.Add(t);
                continue;
            }
            var name = t[2..];
            string? inline = null;
            var eq = name.IndexOf('=');
            if (eq >= 0) { inline = name[(eq + 1)..]; name = name[..eq]; }
            if (FlagNames.Contains(name))
            {
                if (inline is not null) throw new UsageException($"--{name} takes no value");
                flags.Add(name);
                continue;
            }
            if (inline is null)
            {
                if (i + 1 >= list.Count) throw new UsageException($"--{name} needs a value");
                inline = list[++i];
            }
            if (!opts.TryGetValue(name, out var l)) opts[name] = l = [];
            l.Add(inline);
        }
        return new Args(pos, opts, flags);
    }

    public bool Flag(string name) => _flags.Contains(name);
    public bool Has(string name) => _flags.Contains(name) || _options.ContainsKey(name);
    public string? Get(string name) => _options.TryGetValue(name, out var l) ? l[^1] : null;
    public IReadOnlyList<string> All(string name) => _options.TryGetValue(name, out var l) ? l : [];

    public string Require(string name) => Get(name) ?? throw new UsageException($"missing --{name}");

    public long? GetLong(string name)
    {
        var v = Get(name);
        if (v is null) return null;
        return long.TryParse(v, out var n) ? n : throw new UsageException($"--{name}: '{v}' is not a number");
    }

    public int? GetInt(string name) => GetLong(name) is { } n ? checked((int)n) : null;

    public IEnumerable<string> OptionNames => _options.Keys;

    public static long ParseId(string text, string what)
        => long.TryParse(text, out var n) && n > 0 ? n : throw new UsageException($"{what}: '{text}' is not an id");
}
