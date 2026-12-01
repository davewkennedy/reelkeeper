using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace Reelkeeper.TestKit;

/// <summary>The checking tools of SRS section 4. The check name test-all
/// prints is the tool plus the requirement id, e.g. integ:CAT-F-004.
/// (The seventh tool, manual, is an entry in
/// tools/records/manual-evidence.txt, not a test.)</summary>
public enum Tool
{
    /// <summary>xUnit on Core/Catalog: temp SQLite catalog, fakes.</summary>
    Unit,
    /// <summary>xUnit on the real FFmpeg and the read-only fixture copy.</summary>
    Integ,
    /// <summary>Avalonia.Headless flows (see Reelkeeper.UiTestKit).</summary>
    Ui,
    /// <summary>End-to-end runs of Reelkeeper.Cli.</summary>
    Cli,
    /// <summary>Measurements: synthetic 20k catalog, 1,000 fixture clips.</summary>
    Perf,
    /// <summary>Scans of the source and assemblies.</summary>
    Static,
}

public static class Req
{
    /// <summary>The word used in check names (unit, integ, ui, cli, perf, static).</summary>
    public static string Word(Tool t) => t.ToString().ToLowerInvariant();

    static readonly Regex IdList = new(
        @"^[A-Z]+-[FN]-\d{3}(,[A-Z]+-[FN]-\d{3})*$", RegexOptions.Compiled);

    /// <summary>"CAT-F-004" or "CAT-F-004,CAT-F-005" (no spaces).</summary>
    public static string Validate(string ids)
    {
        if (!IdList.IsMatch(ids))
            throw new ArgumentException(
                $"'{ids}' is not a requirement id list (e.g. CAT-F-004 or " +
                "CAT-F-004,CAT-F-005)");
        return ids;
    }

    /// <summary>The display name every tagged test gets, which is how
    /// test-all finds the requirement in the TRX results:
    /// "[integ:CAT-F-004] Reimport adds only new files".</summary>
    public static string DisplayName(Tool t, string ids, string member) =>
        $"[{Word(t)}:{Validate(ids)}] {Humanize(member)}";

    /// <summary>ReimportAddsOnlyNewFiles -> "Reimport adds only new files";
    /// Snake_case_names -> "Snake case names"; acronyms (XMP, GPS) stay.</summary>
    public static string Humanize(string member)
    {
        var s = member.Replace('_', ' ');
        s = Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])", " ");
        s = Regex.Replace(s, "(?<=[A-Z])(?=[A-Z][a-z])", " ");
        s = Regex.Replace(s, "(?<=[A-Za-z])(?=[0-9])", " ");        // Under3Seconds -> Under 3 Seconds    // ACliCommand -> A Cli Command
        var words = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < words.Length; i++)
        {
            var w = words[i];
            var acronym = w.Length > 1 && w.All(char.IsUpper);
            words[i] = acronym ? w
                : i == 0 ? char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()
                : w.ToLowerInvariant();
        }
        return string.Join(' ', words);
    }
}

/// <summary>A [Fact] that verifies one or more requirements through the
/// given tool. Every test that counts toward a requirement MUST use one of
/// these; an untagged test still runs but proves nothing in the table.
/// <code>[ReqFact("CAT-F-004", Tool.Integ)] public void ReimportAddsOnlyNewFiles() ...</code>
/// or the shortcuts [UnitFact], [IntegFact], [CliFact], [PerfFact],
/// [StaticFact]: <code>[IntegFact("CAT-F-004")]</code>
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public class ReqFactAttribute : FactAttribute
{
    public ReqFactAttribute(string ids, Tool tool = Tool.Unit,
        [CallerMemberName] string member = "")
    {
        DisplayName = Req.DisplayName(tool, ids, member);
    }
}

/// <summary>A [Theory] that verifies one or more requirements.</summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public class ReqTheoryAttribute : TheoryAttribute
{
    public ReqTheoryAttribute(string ids, Tool tool = Tool.Unit,
        [CallerMemberName] string member = "")
    {
        DisplayName = Req.DisplayName(tool, ids, member);
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class UnitFactAttribute(string ids, [CallerMemberName] string member = "")
    : ReqFactAttribute(ids, Tool.Unit, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class IntegFactAttribute(string ids, [CallerMemberName] string member = "")
    : ReqFactAttribute(ids, Tool.Integ, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class CliFactAttribute(string ids, [CallerMemberName] string member = "")
    : ReqFactAttribute(ids, Tool.Cli, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class PerfFactAttribute(string ids, [CallerMemberName] string member = "")
    : ReqFactAttribute(ids, Tool.Perf, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class StaticFactAttribute(string ids, [CallerMemberName] string member = "")
    : ReqFactAttribute(ids, Tool.Static, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class UnitTheoryAttribute(string ids, [CallerMemberName] string member = "")
    : ReqTheoryAttribute(ids, Tool.Unit, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class IntegTheoryAttribute(string ids, [CallerMemberName] string member = "")
    : ReqTheoryAttribute(ids, Tool.Integ, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class CliTheoryAttribute(string ids, [CallerMemberName] string member = "")
    : ReqTheoryAttribute(ids, Tool.Cli, member);

[AttributeUsage(AttributeTargets.Method)]
public sealed class PerfTheoryAttribute(string ids, [CallerMemberName] string member = "")
    : ReqTheoryAttribute(ids, Tool.Perf, member);
