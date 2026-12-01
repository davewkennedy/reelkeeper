using System.Diagnostics;
using Reelkeeper.Catalog;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Testing;
using Reelkeeper.TestKit;
using Xunit.Abstractions;

namespace Reelkeeper.Perf.Tests;

/// <summary>BRW-F-006: with 20,000 clips, opening the catalog takes under 3 s, a scroll
/// step lays out and renders in under 33 ms (CPU side, headless), and applying a filter
/// takes under 300 ms. Measured on this PC; each figure is the MEDIAN of five runs and
/// the thresholds are the SRS's. The catalog is synthetic (no video files): 20,000
/// clips over 6 years, 3 cameras, 40 folders, with ratings, flags, labels and titles.</summary>
public sealed class LargeCatalogFixture : IDisposable
{
    public const int Clips = 20_000;
    public string Folder { get; }
    public long BuildMs { get; }
    public FakeClock Clock { get; } = new(new DateTime(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc));

    public LargeCatalogFixture()
    {
        Folder = Path.Combine(Path.GetTempPath(), "reelkeeper-perf-" + Guid.NewGuid().ToString("N")[..10]);
        BuildMs = Reelkeeper.TestKit.Core.SyntheticCatalog.Build(Folder, Clips).BuildMs;
    }

    public void Dispose()
    {
        try { Directory.Delete(Folder, recursive: true); } catch (IOException) { }
    }
}

public class LargeCatalogTests(LargeCatalogFixture fx, ITestOutputHelper output) : IClassFixture<LargeCatalogFixture>
{
    static long MedianMs(int runs, Action a)
    {
        a();      // warm-up: JIT and the first file read are not what a user waits for twice
        var t = new List<long>();
        for (int i = 0; i < runs; i++) { var sw = Stopwatch.StartNew(); a(); t.Add(sw.ElapsedMilliseconds); }
        t.Sort();
        return t[t.Count / 2];
    }

    [Fact]
    public void TheFixtureHasTwentyThousandClips()
    {
        using var s = new SqliteCatalogFactory(fx.Clock).Open(fx.Folder, readOnlyIfLocked: true);
        output.WriteLine($"built {LargeCatalogFixture.Clips} clips in {fx.BuildMs} ms");
        Assert.Equal(LargeCatalogFixture.Clips, s.Query(new ItemQuery { Count = 1 }).TotalCount);
    }

    [PerfFact("BRW-F-006")]
    public void OpeningThe20kCatalogAndShowingTheFirstPageTakesUnder3Seconds()
    {
        var ms = MedianMs(5, () =>
        {
            using var s = new SqliteCatalogFactory(fx.Clock).Open(fx.Folder, readOnlyIfLocked: true);
            var page = s.Query(new ItemQuery { Count = 200 });
            Assert.Equal(200, page.Items.Count);
        });
        output.WriteLine($"open + first page of {LargeCatalogFixture.Clips}: median {ms} ms (limit 3000)");
        Assert.True(ms < 3000, $"opening a {LargeCatalogFixture.Clips}-clip catalog took {ms} ms (limit 3000)");
    }

    public static IEnumerable<object[]> Filters() => new[]
    {
        new object[] { "text", new ItemFilter { Text = "beach" } },
        new object[] { "rating", new ItemFilter { MinRating = 4 } },
        new object[] { "flag", new ItemFilter { Flags = new HashSet<Flag> { Flag.Pick } } },
        new object[] { "label", new ItemFilter { Labels = new HashSet<ColorLabel> { ColorLabel.Green } } },
        new object[] { "dates", new ItemFilter { From = new DateOnly(2022, 6, 1), To = new DateOnly(2022, 8, 31) } },
        new object[] { "camera", new ItemFilter { Camera = "GoPro" } },
        new object[] { "folder", new ItemFilter { Folder = @"E:\Videos\2023" } },
        new object[] { "combined", new ItemFilter { Text = "beach", MinRating = 4, From = new DateOnly(2020, 1, 1), To = new DateOnly(2025, 12, 31), Camera = "Apple" } },
    };

    [PerfTheory("BRW-F-006")]
    [MemberData(nameof(Filters))]
    public void ApplyingAFilterTakesUnder300Milliseconds(string name, ItemFilter filter)
    {
        using var s = new SqliteCatalogFactory(fx.Clock).Open(fx.Folder, readOnlyIfLocked: true);
        QueryPage page = null!;
        var ms = MedianMs(5, () => page = s.Query(new ItemQuery { Filter = filter, Count = 200 }));
        output.WriteLine($"filter {name}: {page.TotalCount} matches, first page of {page.Items.Count}: median {ms} ms (limit 300)");
        Assert.True(page.TotalCount > 0, $"filter '{name}' matched nothing: the measurement would be vacuous");
        Assert.True(ms < 300, $"filter '{name}' took {ms} ms (limit 300)");
    }

    [PerfTheory("BRW-F-006")]
    [InlineData(SortField.CapturedAt)]
    [InlineData(SortField.ImportedAt)]
    [InlineData(SortField.Name)]
    [InlineData(SortField.Duration)]
    [InlineData(SortField.Rating)]
    public void SortingAWholeCatalogPageTakesUnder300Milliseconds(SortField field)
    {
        using var s = new SqliteCatalogFactory(fx.Clock).Open(fx.Folder, readOnlyIfLocked: true);
        var ms = MedianMs(5, () => s.Query(new ItemQuery { Sort = new SortOrder(field, Descending: true), Count = 200 }));
        output.WriteLine($"sort by {field}: median {ms} ms (limit 300)");
        Assert.True(ms < 300, $"sorting by {field} took {ms} ms (limit 300)");
    }
}
