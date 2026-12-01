using System.Text;
using Reelkeeper.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Reelkeeper.Cli.Tests;

public class ArgsTests
{
    [Fact]
    public void Options_flags_and_positionals()
    {
        var a = Args.Parse(["rate", "4", "--catalog", "C:\\cat", "--json", "--flag=pick", "7,8"]);
        Assert.Equal(["rate", "4", "7,8"], a.Positionals);
        Assert.Equal("C:\\cat", a.Get("catalog"));
        Assert.True(a.Flag("json"));
        Assert.Equal("pick", a.Get("flag"));
    }

    [Fact]
    public void Missing_option_value_is_a_usage_error()
        => Assert.Throws<UsageException>(() => Args.Parse(["list", "--sort"]));

    [Fact]
    public void Double_dash_ends_options()
        => Assert.Equal(["title", "--odd"], Args.Parse(["title", "--", "--odd"]).Positionals);

    [Fact]
    public void Item_ids_are_positive_numbers()
    {
        Assert.Equal([new ItemId(3), new ItemId(5)], Targets.ParseIds(["3,5", "3"]));
        Assert.Throws<UsageException>(() => Targets.ParseIds(["abc"]));
        Assert.Throws<UsageException>(() => Targets.ParseIds(["0"]));
    }
}

public class TimeTextTests
{
    [Theory]
    [InlineData("92", 92000)]
    [InlineData("1:32", 92000)]
    [InlineData("1:32.5", 92500)]
    [InlineData("00:01:32.500", 92500)]
    [InlineData("1500ms", 1500)]
    [InlineData("92s", 92000)]
    public void Parses_times(string text, long ms)
        => Assert.Equal(ms, (long)TimeText.Parse(text, "t").TotalMilliseconds);

    [Fact]
    public void Bad_time_is_a_usage_error() => Assert.Throws<UsageException>(() => TimeText.Parse("soon", "t"));

    [Theory]
    [InlineData("+1d2h30m", 95400)]
    [InlineData("-90m", -5400)]
    [InlineData("+45s", 45)]
    public void Parses_shifts(string text, long seconds)
        => Assert.Equal(seconds, (long)TimeText.ParseShift(text).TotalSeconds);

    [Theory]
    [InlineData("+5")]
    [InlineData("1x")]
    [InlineData("")]
    public void Bad_shift_is_a_usage_error(string text) => Assert.Throws<UsageException>(() => TimeText.ParseShift(text));
}

public class JsonTests
{
    [Fact]
    public void Ids_are_numbers_and_durations_are_milliseconds()
    {
        var json = Json.Serialize(new { Id = new ItemId(7), Duration = TimeSpan.FromSeconds(62.5), Flag = Flag.Pick });
        Assert.Contains("\"Id\": 7", json);
        Assert.Contains("\"Duration\": 62500", json);
        Assert.Contains("\"Flag\": \"Pick\"", json);
    }

    [Fact]
    public void Capture_time_has_the_agreed_shape()
    {
        var c = CaptureTime.FromLocal(new DateTime(2019, 3, 12, 14, 5, 6), -420, CaptureSource.CreationTime);
        var json = Json.Serialize(new { Captured = c });
        Assert.Contains("\"Local\": \"2019-03-12T14:05:06.000\"", json);
        Assert.Contains("\"OffsetMinutes\": -420", json);
        Assert.Contains("\"Source\": \"CreationTime\"", json);
    }

    [Fact]
    public void Non_ascii_is_not_escaped() => Assert.Contains("café — 日本", Json.Serialize(new { T = "café — 日本" }));
}

public class ExitCodeTests
{
    static async Task<(int code, string stdout, string stderr)> Run(params string[] argv)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var services = new ServiceCollection().BuildServiceProvider();
        var code = await CliApp.RunAsync(argv, o, e, services, _ => null, CancellationToken.None);
        return (code, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task No_command_is_usage()
    {
        var (code, _, err) = await Run();
        Assert.Equal(Exit.Usage, code);
        Assert.Contains("Commands:", err);
    }

    [Fact]
    public async Task Help_exits_zero_and_lists_every_command()
    {
        var (code, outp, _) = await Run("--help");
        Assert.Equal(Exit.Ok, code);
        foreach (var c in Commands.All) Assert.Contains(c.Name, outp);
    }

    [Fact]
    public async Task Unknown_command_is_usage() => Assert.Equal(Exit.Usage, (await Run("frobnicate")).code);

    [Fact]
    public async Task Catalog_command_without_a_catalog_is_usage()
    {
        var (code, _, err) = await Run("list");
        Assert.Equal(Exit.Usage, code);
        Assert.Contains("REELKEEPER_CATALOG", err);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Blank_catalog_variable_or_option_counts_as_unset(string blank)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var services = new ServiceCollection().BuildServiceProvider();
        var viaEnv = await CliApp.RunAsync(["list"], o, e, services, n => n == "REELKEEPER_CATALOG" ? blank : null,
                                           CancellationToken.None);
        Assert.Equal(Exit.Usage, viaEnv);
        Assert.Contains("no catalog", e.ToString());
        var e2 = new StringWriter();
        var viaOption = await CliApp.RunAsync(["list", "--catalog", blank], o, e2, services, _ => null, CancellationToken.None);
        Assert.Equal(Exit.Usage, viaOption);
        Assert.Contains("no catalog", e2.ToString());
    }

    [Fact]
    public async Task Command_help_names_its_usage()
    {
        var (code, outp, _) = await Run("keyword", "add", "--help");
        Assert.Equal(Exit.Ok, code);
        Assert.Contains("Places>California>Borrego", outp);
    }

    [Fact]
    public void Every_sdd_command_exists()
    {
        string[] required =
        [
            "catalog create", "catalog info", "import", "list", "search", "rate", "flag", "label", "title", "caption",
            "keyword add", "keyword remove", "keyword list", "keyword rename", "moment add", "moment edit", "moment delete",
            "trips propose", "trips list", "trips accept", "trips rename", "trips merge", "trips split", "trips dismiss",
            "trips create", "collection create", "collection add", "collection remove", "collection smart", "date fix",
            "date shift", "poster set", "locate", "export", "xmp write", "xmp read", "suggest", "dates", "timeline",
            "remove", "missing check", "backup",
        ];
        var have = Commands.All.Select(c => c.Name).ToHashSet();
        var missing = required.Where(r => !have.Contains(r)).ToList();
        Assert.True(missing.Count == 0, "missing commands: " + string.Join(", ", missing));
    }
}

public class UnexpectedErrorTests
{
    sealed class ThrowingCatalogService(Exception toThrow) : Reelkeeper.Core.Services.ICatalogService
    {
        public Reelkeeper.Core.Abstractions.ICatalogStore? Current => null;
        public CatalogInfo? Info => null;
        public Reelkeeper.Core.Abstractions.IPreviewStore? Previews => null;
        public Reelkeeper.Core.Abstractions.IPreviewQueue? PreviewQueue => null;
        public string? Create(string folder) => throw toThrow;
        public CatalogInfo Open(string folderOrFile, bool readOnlyIfLocked = true) => throw toThrow;
        public void Close() { }
        public IReadOnlyList<string> Recent => [];
        public string Backup() => throw toThrow;
        public event Action<CatalogInfo?>? CurrentChanged { add { } remove { } }
    }

    static async Task<(int code, string err)> Run(Exception thrown)
    {
        var services = new ServiceCollection()
            .AddSingleton<Reelkeeper.Core.Services.ICatalogService>(new ThrowingCatalogService(thrown))
            .BuildServiceProvider();
        var err = new StringWriter();
        var code = await CliApp.RunAsync(["catalog", "create", "X"], new StringWriter(), err, services, _ => null, CancellationToken.None);
        return (code, err.ToString());
    }

    [Fact]
    public async Task An_unexpected_exception_is_one_clean_line_and_exit_1()
    {
        var (code, err) = await Run(new NullReferenceException("Object reference not set"));
        Assert.Equal(Exit.Failed, code);
        Assert.Contains("unexpected error (NullReferenceException)", err);
        Assert.DoesNotContain(" at ", err);          // no stack trace
        Assert.Single(err.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task Bad_json_is_a_usage_error()
        => Assert.Equal(Exit.Usage, (await Run(new System.Text.Json.JsonException("bad"))).code);

    [Theory]
    [InlineData(typeof(KeyNotFoundException), Exit.NotFound)]
    [InlineData(typeof(CatalogLockedException), Exit.Locked)]
    [InlineData(typeof(ArgumentException), Exit.Usage)]
    [InlineData(typeof(IOException), Exit.Usage)]
    public async Task Known_exceptions_keep_their_exit_codes(Type type, int expected)
    {
        Exception ex = type == typeof(CatalogLockedException) ? new CatalogLockedException("catalog-folder")
                                                              : (Exception)Activator.CreateInstance(type, "x")!;
        Assert.Equal(expected, (await Run(ex)).code);
    }
}
