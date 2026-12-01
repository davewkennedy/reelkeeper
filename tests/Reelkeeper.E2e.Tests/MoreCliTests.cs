using System.Diagnostics;
using System.Text.RegularExpressions;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

public class MomentAndProgressTests(SmallCatalogFixture fx) : IClassFixture<SmallCatalogFixture>
{
    Cat C => fx.Catalog;

    [CliFact("MOM-F-002")]
    public void AMomentHasItsOwnRatingFlagLabelTitleCaptionAndKeywords()
    {
        var clip = fx.Ids[0].ToString();
        using var m = C.Json("moment", "add", clip, "--start", "0.2", "--end", "0.7");
        var mi = m.RootElement.GetProperty("Moment").GetProperty("ItemId").GetInt64();
        var id = mi.ToString();
        C.Json("rate", "2", id).Dispose();
        C.Json("flag", "reject", id).Dispose();
        C.Json("label", "blue", id).Dispose();
        C.Json("title", "The good part", id).Dispose();
        C.Json("caption", "Just before the splash", id).Dispose();
        C.Json("keyword", "add", "Moments>Splash", id).Dispose();
        using var d = C.Show(mi);
        var item = d.RootElement.GetProperty("Item");
        Assert.Equal(2, item.GetProperty("Rating").GetInt32());
        Assert.Equal("Reject", item.GetProperty("Flag").GetString());
        Assert.Equal("Blue", item.GetProperty("Label").GetString());
        Assert.Equal("The good part", item.GetProperty("Title").GetString());
        Assert.Equal("Just before the splash", item.GetProperty("Caption").GetString());
        Assert.NotEmpty(d.RootElement.GetProperty("KeywordPaths").EnumerateArray());
        // the clip it belongs to is untouched: a moment's records are its own
        using var c = C.Show(fx.Ids[0]);
        Assert.Equal(0, c.RootElement.GetProperty("Item").GetProperty("Rating").GetInt32());
        Assert.Empty(c.RootElement.GetProperty("KeywordPaths").EnumerateArray());
    }

    [CliFact("MOM-F-005")]
    public void AMomentCanBeEditedAndDeletedWithItsRecords()
    {
        var clip = fx.Ids[1].ToString();
        using var m = C.Json("moment", "add", clip, "--start", "0.1", "--end", "0.4");
        var mi = m.RootElement.GetProperty("Moment").GetProperty("ItemId").GetInt64();
        C.Json("title", "Before edit", mi.ToString()).Dispose();
        C.Json("moment", "edit", mi.ToString(), "--start", "0.3", "--end", "0.9").Dispose();
        using (var d = C.Show(mi))
        {
            var mo = d.RootElement.GetProperty("Moment");
            Assert.Equal(300, mo.GetProperty("Start").GetInt64());
            Assert.Equal(900, mo.GetProperty("End").GetInt64());
            Assert.Equal("Before edit", d.RootElement.GetProperty("Item").GetProperty("Title").GetString());   // editing the span keeps its records
        }
        C.Json("moment", "delete", mi.ToString()).Dispose();
        Assert.DoesNotContain(mi, C.ItemIds());
        Assert.NotEqual(0, C.Run("show", mi.ToString()).ExitCode);            // gone, with its records
        Assert.Contains(fx.Ids[1], C.ItemIds());                              // the clip stays
        // a moment must lie inside the clip and have a positive length
        Assert.NotEqual(0, C.Run("moment", "add", clip, "--start", "0.5", "--end", "0.4").ExitCode);
    }

    [CliFact("CAT-F-007")]
    public void ImportShowsProgressOnStderrAndKeepsStdoutForTheResult()
    {
        using var videos = new TestEnv.TempDir("dr-progress");
        foreach (var f in Directory.GetFiles(TestEnv.FixturesDir, "DAY_0*.MOV", SearchOption.AllDirectories).Take(8))
            TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        using var cat = new Cat();
        cat.Create();
        var r = cat.Run(TimeSpan.FromMinutes(2), "import", videos.Path, "--no-wait");     // no --quiet, no --json
        Assert.True(r.ExitCode == 0, $"import exited {r.ExitCode}: {Cat.Trim(r.All)}");
        Assert.Matches(@"\d+/\d+ files", r.Stderr);                                          // progress goes to stderr
        Assert.Contains("added 8", r.Stdout);                                                // the result goes to stdout
        Assert.DoesNotMatch(@"\d+/\d+ files", r.Stdout);
        // --json: stdout is JSON and nothing else (progress stays on stderr)
        using var cat2 = new Cat();
        cat2.Create();
        var j = cat2.Run(TimeSpan.FromMinutes(2), "import", videos.Path, "--no-wait", "--json");
        using var doc = j.Json();                                                           // parses: JSON only
        Assert.Equal(8, doc.RootElement.GetProperty("Report").GetProperty("Added").GetInt32());
        Assert.False(j.Stdout.StartsWith('﻿'), "stdout starts with a BOM");
    }

    [CliFact("CAT-F-007")]
    public void ADryRunReportsWithoutChangingTheCatalog()
    {
        using var videos = new TestEnv.TempDir("dr-dry");
        foreach (var f in Directory.GetFiles(TestEnv.FixturesDir, "DAY_0*.MOV", SearchOption.AllDirectories).Take(3))
            TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        using var cat = new Cat();
        cat.Create();
        using var d = cat.Json("import", videos.Path, "--dry-run");
        Assert.True(d.RootElement.GetProperty("DryRun").GetBoolean());
        Assert.Equal(0, cat.Total());
    }
}

/// <summary>ARCH-N-001 (cli half): every command that cli-coverage.txt maps a Core operation to is a real command
/// the tool lists in its own help. (The static half checks every Core operation has a row.)</summary>
public class CommandCoverageTests
{
    [CliFact("ARCH-N-001")]
    public void EveryMappedCommandIsListedByTheToolsOwnHelp()
    {
        var map = File.ReadAllLines(Path.Combine(TestEnv.RepoRoot, "src", "Reelkeeper.Cli", "cli-coverage.txt"))
            .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#'))
            .Select(l => Regex.Match(l, @"^\S+:\s*reelkeeper\s+(.+)$")).Where(m => m.Success).Select(m => m.Groups[1].Value.Trim())
            .Distinct().ToList();
        Assert.True(map.Count >= 40, $"only {map.Count} mapped commands read from cli-coverage.txt");
        var help = Cli.Run(null, "--help");
        Assert.Equal(0, help.ExitCode);
        var text = help.All;
        var missing = map.Where(c => !Regex.IsMatch(text, @"(^|\s)" + Regex.Escape(c) + @"(\s|$)", RegexOptions.Multiline)).ToList();
        Assert.True(missing.Count == 0, $"commands mapped in cli-coverage.txt but not in `reelkeeper --help`: {string.Join(", ", missing)}");
        // and each one is accepted by the parser (a wrong name is a usage error 2, a real one never is: it fails for a
        // different reason, such as a missing argument or catalog)
        var unknown = new List<string>();
        foreach (var c in map)
        {
            var r = Cli.Run(null, c.Split(' ').Concat(new[] { "--help" }).ToArray());
            if (r.All.Contains("unknown command", StringComparison.OrdinalIgnoreCase)) unknown.Add(c);
        }
        Assert.True(unknown.Count == 0, $"unknown commands: {string.Join(", ", unknown)}");
    }
}

/// <summary>NF-N-001 (runtime half for the command line): the real reelkeeper.exe runs its main flows under the
/// network watcher and opens no non-loopback TCP/UDP endpoint.</summary>
public class CliNetworkTests
{
    [IntegFact("NF-N-001")]
    public void TheCommandLineOpensNoNetworkEndpointsAcrossItsMainFlows()
    {
        using var videos = new TestEnv.TempDir("dr-net");
        foreach (var f in Directory.GetFiles(TestEnv.FixturesDir, "DAY_0*.MOV", SearchOption.AllDirectories).Take(10))
            TestEnv.CopyFile(f, videos.Combine(Path.GetFileName(f)));
        using var cat = new Cat();
        cat.Create();
        var flows = new[]
        {
            new[] { "import", videos.Path },
            new[] { "trips", "propose" }, new[] { "list", "--count", "50" }, new[] { "search", "day" },
            new[] { "rate", "3", "1,2,3" }, new[] { "keyword", "add", "A>B", "1,2" }, new[] { "date", "shift", "1,2", "--by", "+1h" },
            new[] { "xmp", "write", "1,2", "--yes" }, new[] { "export", videos.Combine("e.json") }, new[] { "backup" },
            new[] { "dates" }, new[] { "folders" }, new[] { "missing", "check" },
        };
        var seen = new List<NetWatcher.Endpoint>();
        var polls = 0;
        foreach (var args in flows)
        {
            using var p = Cli.Start(cat.Folder, args);
            using var w = new NetWatcher(p, intervalMs: 10);
            Assert.True(p.WaitForExit(120_000), $"reelkeeper {string.Join(' ', args)} did not finish");
            w.Stop();
            polls += w.Polls;
            Assert.True(w.NonLoopback.Count == 0,
                $"reelkeeper {string.Join(' ', args)} opened network endpoints: {string.Join("; ", w.NonLoopback.Take(4))}");
            seen.AddRange(w.Loopback);
        }
        Assert.True(polls > 50, $"the watcher polled only {polls} times: it was not really watching");
    }
}
