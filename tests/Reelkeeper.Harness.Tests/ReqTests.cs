using Reelkeeper.TestKit;
using Xunit;

namespace Reelkeeper.Harness.Tests;

public class ReqTests
{
    [Theory]
    [InlineData("CAT-F-004", true)]
    [InlineData("CAT-F-004,CAT-F-005", true)]
    [InlineData("NF-N-001", true)]
    [InlineData("cat-f-004", false)]
    [InlineData("CAT-F-4", false)]
    [InlineData("CAT-F-004, CAT-F-005", false)]
    [InlineData("", false)]
    [InlineData("CAT-X-004", false)]
    public void IdListValidation(string ids, bool valid)
    {
        if (valid) Assert.Equal(ids, Req.Validate(ids));
        else Assert.Throws<ArgumentException>(() => Req.Validate(ids));
    }

    [Theory]
    [InlineData("ReimportAddsOnlyNewFiles", "Reimport adds only new files")]
    [InlineData("Snake_case_name", "Snake case name")]
    [InlineData("A", "A")]
    [InlineData("MapsToACliCommand", "Maps to a cli command")]
    [InlineData("ReadsXMPSidecar", "Reads XMP sidecar")]
    public void Humanize(string member, string expected) =>
        Assert.Equal(expected, Req.Humanize(member));

    [Fact]
    public void DisplayNameIsWhatTestAllParses()
    {
        Assert.Equal("[integ:CAT-F-004] Reimport adds only new files",
            Req.DisplayName(Tool.Integ, "CAT-F-004", "ReimportAddsOnlyNewFiles"));
        Assert.Equal("[ui:BRW-F-002,BRW-F-003] Skim",
            Req.DisplayName(Tool.Ui, "BRW-F-002,BRW-F-003", "Skim"));
        foreach (var (t, w) in new[] { (Tool.Unit, "unit"), (Tool.Integ, "integ"), (Tool.Ui, "ui"),
            (Tool.Cli, "cli"), (Tool.Perf, "perf"), (Tool.Static, "static") })
            Assert.StartsWith($"[{w}:", Req.DisplayName(t, "BRW-F-006", "X"));
    }

    [Fact]
    public void AttributeFillsInTheMemberNameAndPrefix()
    {
        // Built directly: a real [ReqFact] method in a test class would run
        // as a test and falsely credit its requirement.
        Assert.Equal("[unit:XMP-F-002] Export keeps moments",
            new ReqFactAttribute("XMP-F-002", Tool.Unit, "ExportKeepsMoments").DisplayName);
        Assert.Equal("[integ:XMP-F-001] Writes sidecar",
            new IntegFactAttribute("XMP-F-001", "WritesSidecar").DisplayName);
        Assert.Equal("[cli:COL-F-003,COL-F-004] Smart rules",
            new CliTheoryAttribute("COL-F-003,COL-F-004", "SmartRules").DisplayName);
    }

    [Fact]
    public void TempDirIsCreatedAndRemoved()
    {
        string path;
        using (var t = new TestEnv.TempDir())
        {
            path = t.Path;
            Assert.True(Directory.Exists(path));
            File.WriteAllText(t.Combine("a.txt"), "x");
        }
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void RepoRootHoldsTheSrs() =>
        Assert.True(File.Exists(Path.Combine(TestEnv.RepoRoot, "docs", "SRS.txt")));

    [Fact]
    public void RunCapturesOutputAndExitCode()
    {
        var r = TestEnv.Run("dotnet", new[] { "--version" });
        Assert.Equal(0, r.ExitCode);
        Assert.False(r.TimedOut);
        Assert.Matches(@"^\d+\.\d+\.\d+", r.Stdout.Trim());
    }
}
