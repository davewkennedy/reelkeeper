using System.Text.Json;
using Reelkeeper.TestKit;

namespace Reelkeeper.E2e.Tests;

/// <summary>A catalog folder driven through the real reelkeeper.exe.</summary>
public sealed class Cat : IDisposable
{
    public string Folder { get; }
    readonly TestEnv.TempDir _tmp;
    public Cat(string name = "cat")
    {
        _tmp = new TestEnv.TempDir("dr-e2e");
        Folder = _tmp.Combine(name);
    }

    public Cli.Result Run(params string[] args) => Cli.Run(Folder, args);
    public Cli.Result Run(TimeSpan timeout, params string[] args) => Cli.Run(Folder, timeout, args);

    /// <summary>Run with --json and require exit 0; returns the parsed document.</summary>
    public JsonDocument Json(params string[] args)
    {
        var r = Cli.Run(Folder, args.Append("--json").ToArray());
        Assert.True(r.ExitCode == 0, $"reelkeeper {string.Join(' ', args)} exited {r.ExitCode}: {Trim(r.All)}");
        return r.Json();
    }

    public static string Trim(string s) => s.Length <= 300 ? s : s[..300] + "...";

    public void Create()
    {
        var r = Cli.Run(null, "catalog", "create", Folder, "--json");
        Assert.True(r.ExitCode == 0, $"catalog create exited {r.ExitCode}: {Trim(r.All)}");
    }

    /// <summary>Every item id in the catalog, in the default order.</summary>
    public List<long> ItemIds()
    {
        using var d = Json("list", "--count", "5000");
        return d.RootElement.GetProperty("Items").EnumerateArray().Select(i => i.GetProperty("Id").GetInt64()).ToList();
    }

    public int Total()
    {
        // clips only: the shared catalogs also hold moments added by other tests
        using var d = Json("list", "--kind", "clip", "--count", "1");
        return d.RootElement.GetProperty("TotalCount").GetInt32();
    }

    public JsonDocument Show(long id) => Json("show", id.ToString());

    public void Dispose() => _tmp.Dispose();
}

/// <summary>One import of the whole fixture folder (about 50 s), shared by every test class in the collection.</summary>
[CollectionDefinition("full-import")]
public sealed class FullImportCollection : ICollectionFixture<FullImportFixture> { }

/// <summary>The complete fixture folder imported once (about 50 s); shared by the import tests.</summary>
public sealed class FullImportFixture : IDisposable
{
    public Cat Catalog { get; } = new();
    public Cli.Result Import { get; }
    public JsonDocument Report { get; }
    /// <summary>A private snapshot of the fixtures: when the tests are run with plain `dotnet test`, FixturesDir is the
    /// live shared folder, and someone else's test run can add files to it between two imports.</summary>
    public string Folder => _snapshot.Path;
    readonly TestEnv.TempDir _snapshot = new("dr-e2e-fixtures");

    public FullImportFixture()
    {
        Assert.True(Directory.Exists(TestEnv.FixturesDir) && Directory.GetFiles(TestEnv.FixturesDir, "*", SearchOption.AllDirectories).Length > 20,
            $"no fixtures at {TestEnv.FixturesDir}: run tools\\fixtures\\make-fixtures.ps1");
        foreach (var d in Directory.GetDirectories(TestEnv.FixturesDir, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(_snapshot.Path, Path.GetRelativePath(TestEnv.FixturesDir, d)));
        foreach (var f in Directory.GetFiles(TestEnv.FixturesDir, "*", SearchOption.AllDirectories))
            TestEnv.CopyFile(f, Path.Combine(_snapshot.Path, Path.GetRelativePath(TestEnv.FixturesDir, f)));
        Catalog.Create();
        Import = Catalog.Run(TimeSpan.FromMinutes(10), "import", Folder, "--json", "--quiet", "--no-wait");
        Report = JsonDocument.Parse(Import.Stdout.Length > 0 ? Import.Stdout : "{}");
    }

    public void Dispose() { Report.Dispose(); Catalog.Dispose(); _snapshot.Dispose(); }
}

/// <summary>A small WRITABLE video folder (copies of 6 daily fixture clips) imported into its own catalog,
/// for the commands that change records. Each test uses its own clips so order does not matter.</summary>
public sealed class SmallCatalogFixture : IDisposable
{
    public Cat Catalog { get; } = new();
    public string VideoFolder { get; }
    public List<long> Ids { get; }
    readonly TestEnv.TempDir _videos = new("dr-e2e-videos");

    public SmallCatalogFixture()
    {
        VideoFolder = _videos.Path;
        var src = Directory.GetFiles(TestEnv.FixturesDir, "DAY_0*.MOV", SearchOption.AllDirectories).OrderBy(p => p).Take(6).ToList();
        Assert.True(src.Count == 6, $"need 6 DAY_0x.MOV fixtures under {TestEnv.FixturesDir}, found {src.Count}");
        foreach (var f in src) TestEnv.CopyFile(f, Path.Combine(VideoFolder, Path.GetFileName(f)));
        Catalog.Create();
        var r = Catalog.Run(TimeSpan.FromMinutes(3), "import", VideoFolder, "--json", "--quiet", "--no-wait");
        Assert.True(r.ExitCode == 0, $"import of 6 clips exited {r.ExitCode}: {Cat.Trim(r.All)}");
        Ids = Catalog.ItemIds();
        Assert.Equal(6, Ids.Count);
    }

    public void Dispose() { Catalog.Dispose(); _videos.Dispose(); }
}
