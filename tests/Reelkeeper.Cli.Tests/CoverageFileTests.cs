namespace Reelkeeper.Cli.Tests;

/// <summary>The CLI side of ARCH-N-001: cli-coverage.txt only names real commands, every command is reached
/// from it, and the file is well formed. (Boomhauer's static check compares it with the Core interfaces.)</summary>
public class CoverageFileTests
{
    record Line(string Key, string Target, string? Reason);

    static string FindFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var p = Path.Combine(dir.FullName, "src", "Reelkeeper.Cli", "cli-coverage.txt");
            if (File.Exists(p)) return p;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("src/Reelkeeper.Cli/cli-coverage.txt");
    }

    static List<Line> Load()
    {
        var lines = new List<Line>();
        foreach (var raw in File.ReadAllLines(FindFile()))
        {
            var t = raw.Trim();
            if (t.Length == 0 || t.StartsWith('#')) continue;
            var colon = t.IndexOf(": ", StringComparison.Ordinal);
            Assert.True(colon > 0, "bad line: " + t);
            var key = t[..colon];
            var rest = t[(colon + 2)..].Trim();
            if (rest.StartsWith("internal", StringComparison.Ordinal))
            {
                var reason = rest["internal".Length..].Trim();
                lines.Add(new Line(key, "internal", reason));
            }
            else
            {
                Assert.StartsWith("reelkeeper ", rest);
                lines.Add(new Line(key, rest["reelkeeper ".Length..].Trim(), null));
            }
        }
        return lines;
    }

    [Fact]
    public void Every_target_is_a_real_command()
    {
        var names = Commands.All.Select(c => c.Name).ToHashSet();
        var bad = Load().Where(l => l.Target != "internal" && !names.Contains(l.Target)).Select(l => $"{l.Key} -> {l.Target}");
        Assert.Empty(bad);
    }

    [Fact]
    public void Every_command_is_reached_from_some_method()
    {
        var reached = Load().Select(l => l.Target).ToHashSet();
        // "search" is the same query as "list" with text; it has no method of its own.
        var unreached = Commands.All.Select(c => c.Name).Where(n => !reached.Contains(n) && n != "search").ToList();
        Assert.Empty(unreached);
    }

    [Fact]
    public void Keys_are_unique_and_well_formed()
    {
        var lines = Load();
        Assert.Empty(lines.GroupBy(l => l.Key).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.All(lines, l => Assert.Matches(@"^I[A-Z][A-Za-z]+\.[A-Z][A-Za-z]+$", l.Key));
    }

    [Fact]
    public void Internal_lines_give_a_reason_and_stay_few()
    {
        var lines = Load();
        var internals = lines.Where(l => l.Target == "internal").ToList();
        Assert.All(internals, l => Assert.False(string.IsNullOrWhiteSpace(l.Reason), l.Key + " needs a reason"));
        Assert.True(internals.Count * 10 <= lines.Count, $"{internals.Count} of {lines.Count} are internal (limit 10%)");
    }
}
