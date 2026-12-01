#:property PublishAot=false
// test-all: run every test project, print CHECK lines and the requirement
// table (SRS section 4).   Owner: Boomhauer.
// .NET 10 file-based app: `dotnet tools/test-all.cs [options]`
// (or tools\test-all.cmd).
//
// PROTOCOL (same as the doco project)
//   CHECK <tool>:<REQ-ID> PASS|FAIL <detail>        one line per check
//   CHECKS-DONE <n>                                 after the last CHECK
// <tool> is one of unit, integ, ui, cli, perf, static (a tagged xUnit test:
// [UnitFact("CAT-F-004")] etc., see tests/README.txt; its display name
// "[integ:CAT-F-004] ..." is what this program reads from the TRX results)
// or manual (a dated entry in tools/records/manual-evidence.txt).
//
// A requirement passes only if EVERY tool docs/TRACE.txt lists for it has a
// passing check and no check for it failed. A listed tool with no check is
// MISSING, which is a FAIL, never skipped. An SRS id absent from TRACE.txt
// is a FAIL, and so is a TRACE.txt id that is not in the SRS.
//
// CREDITING RULES
//  - Only tests that ran and passed count. Skipped / not-run = FAIL.
//  - A test project that did not finish cleanly (no TRX, or a non-zero exit
//    with no failed test: build error, host crash, timeout) voids every
//    result it produced.
//  - A test tagged with an id that is not in the SRS fails the run (typos).
//  - A full run deletes tools/out first; results older than the newest
//    source file are STALE (a failure) unless --allow-stale.
//  - A manual entry counts only if its commit is an ancestor of the commit
//    under test.
//  - --of-record refuses unless the tracked files are clean (use
//    tools\run-of-record.cmd for a clean checkout of a named commit).
//
// OPTIONS
//   --of-record     refuse a dirty tree; print the commit
//   --only TEXT     run only test projects whose name contains TEXT
//   --table         no running: rebuild the table from tools/out/trx
//   --allow-stale   development: accept results older than the sources
//   --no-checks     don't print the CHECK lines (table only)
//   --config NAME   build configuration (default Release)
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

var opt = new Options(args);
var root = FindRoot();
var outDir = Path.Combine(root, "tools", "out");
var trxDir = Path.Combine(outDir, "trx");
var logDir = Path.Combine(outDir, "log");
var (sha, dirty) = GitState(root);
if (opt.SelfTest) return SelfTest();
var validTools = new[] { "unit", "integ", "ui", "cli", "perf", "static", "receipt", "manual" };

if (opt.OfRecord && (dirty || sha == "no-git"))
{
    Console.WriteLine($"REFUSED: a run of record needs a clean checkout of a named commit " +
        $"(commit {sha}, dirty={dirty}). Use tools\\run-of-record.cmd.");
    return 2;
}

var reqs = ParseSrs(Path.Combine(root, "docs", "SRS.txt"));
if (reqs.Count == 0) { Console.WriteLine("SRS parse found no requirements"); return 2; }
var (trace, traceProblems) = ParseTrace(Path.Combine(root, "docs", "TRACE.txt"), validTools);

// ---- run the test projects ------------------------------------------------
var projects = Directory.Exists(Path.Combine(root, "tests"))
    ? Directory.GetFiles(Path.Combine(root, "tests"), "*.Tests.csproj", SearchOption.AllDirectories)
        .Where(p => opt.Only == null || Path.GetFileNameWithoutExtension(p).Contains(opt.Only, StringComparison.OrdinalIgnoreCase))
        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()
    : new List<string>();

var roDir = Path.Combine(outDir, "fixtures-ro");
var roRelink = Path.Combine(outDir, "out-relink");   // Dale's relink set: a sibling named out-relink of the fixtures folder
var receiptFile = Path.Combine(outDir, "receipt.txt");
// the receipt covers BOTH read-only trees: the fixtures and Dale's relink set
SortedDictionary<string, string> Receipts()
{
    var all = new SortedDictionary<string, string>(StringComparer.Ordinal);
    foreach (var (k, v) in Receipt(roDir)) all["fixtures/" + k] = v;
    if (Directory.Exists(roRelink)) foreach (var (k, v) in Receipt(roRelink)) all["out-relink/" + k] = v;
    return all;
}
if (!opt.TableOnly)
{
    if (Directory.Exists(roDir)) Unprotect(roDir);       // a deny-write ACL would block the delete
    if (Directory.Exists(roRelink)) Unprotect(roRelink);
    if (opt.Only == null && Directory.Exists(outDir)) Directory.Delete(outDir, recursive: true);
    Directory.CreateDirectory(trxDir);
    Directory.CreateDirectory(logDir);
    Console.WriteLine($"running {projects.Count} test projects ({opt.Config}):");

    // THE RECEIPT (CAT-F-003, SDD 4.13): the integration tests get a READ-ONLY
    // copy of the fixtures (file attribute + deny-write ACL). Its tree is
    // fingerprinted before the first tool and after the last: SHA-256, size,
    // mtime, attributes and the file list must match exactly, over the WHOLE
    // run (integ, cli, ui and perf all touch it).
    var fixturesSrc = Environment.GetEnvironmentVariable("REELKEEPER_FIXTURES_SRC")
        ?? Path.Combine(root, "tools", "fixtures", "out");
    string fixtures = fixturesSrc;
    SortedDictionary<string, string>? receipt0 = null;
    string receiptFail = "";
    if (Directory.Exists(fixturesSrc) && Directory.EnumerateFiles(fixturesSrc, "*", SearchOption.AllDirectories).Any())
    {
        // a set generated by an OLDER generator would test the wrong thing: fail loudly (the run of record
        // generates the set fresh in its own worktree, so it can never trip this)
        var gen = Path.Combine(root, "tools", "fixtures", "make-fixtures.ps1");
        var manifest = Path.Combine(fixturesSrc, "manifest.json");
        if (File.Exists(gen) && File.Exists(manifest) && File.GetLastWriteTimeUtc(gen) > File.GetLastWriteTimeUtc(manifest))
            receiptFail = "the fixtures are older than tools\\fixtures\\make-fixtures.ps1: regenerate them (powershell -File tools\\fixtures\\make-fixtures.ps1). ";
        CopyTree(fixturesSrc, roDir);
        receiptFail += Protect(roDir);
        var relinkSrc = Path.Combine(Path.GetDirectoryName(fixturesSrc.TrimEnd((char)92, (char)47))!, "out-relink");
        if (Directory.Exists(relinkSrc)) { CopyTree(relinkSrc, roRelink); receiptFail += Protect(roRelink); }
        receipt0 = Receipts();
        fixtures = roDir;
        Console.WriteLine($"  fixtures: read-only copy of {receipt0.Count} entries at tools/out/fixtures-ro" +
            (receiptFail.Length > 0 ? $"  PROBLEM: {receiptFail}" : ""));
    }
    else
    {
        receiptFail = $"no fixtures to receipt at {fixturesSrc} (run tools\\fixtures\\make-fixtures.ps1)";
        Console.WriteLine($"  fixtures: {receiptFail}");
    }
    foreach (var proj in projects)
    {
        var name = Path.GetFileNameWithoutExtension(proj);
        var sw = Stopwatch.StartNew();
        var r = Exec("dotnet", new[] { "test", proj, "-c", opt.Config, "--nologo",
                "--logger", $"trx;LogFileName={name}.trx", "--results-directory", trxDir },
            root, TimeSpan.FromMinutes(opt.TimeoutMinutes),
            new() { ["REELKEEPER_ROOT"] = root, ["REELKEEPER_FIXTURES"] = fixtures });
        File.WriteAllText(Path.Combine(logDir, name + ".log"),
            r.Stdout + r.Stderr + $"\nEXIT {r.ExitCode}{(r.TimedOut ? " TIMEOUT" : "")}\n");
        File.WriteAllText(Path.Combine(trxDir, name + ".exit"), r.TimedOut ? "timeout" : r.ExitCode.ToString());
        Console.WriteLine($"  {name,-40} exit {(r.TimedOut ? "TIMEOUT" : r.ExitCode.ToString()),-7} ({sw.Elapsed.TotalSeconds:0} s)");
    }
    // ---- the receipt, second half
    string verdict;
    if (receipt0 == null || receiptFail.Length > 0) verdict = "FAIL " + (receiptFail.Length > 0 ? receiptFail : "no receipt");
    else
    {
        var receipt1 = Receipts();
        var diffs = new List<string>();
        foreach (var k in receipt0.Keys.Except(receipt1.Keys)) diffs.Add($"removed: {k}");
        foreach (var k in receipt1.Keys.Except(receipt0.Keys)) diffs.Add($"added: {k}");
        foreach (var k in receipt0.Keys.Intersect(receipt1.Keys).Where(k => receipt0[k] != receipt1[k]))
            diffs.Add($"changed: {k} ({receipt0[k].Split('|')[0]} -> {receipt1[k].Split('|')[0]} bytes, or mtime/attributes/hash)");
        verdict = diffs.Count == 0
            ? $"PASS {receipt0.Count} entries identical before and after the whole run (SHA-256, size, mtime, attributes, file list)"
            : $"FAIL {diffs.Count} differences: {string.Join("; ", diffs.Take(5))}";
    }
    if (Directory.Exists(roDir)) Unprotect(roDir);
    if (Directory.Exists(roRelink)) Unprotect(roRelink);
    File.WriteAllText(receiptFile, verdict + "\n");
    Console.WriteLine($"  receipt: {verdict}");
}

// ---- read the results -----------------------------------------------------
var newestSource = NewestSource(root);
var results = new Dictionary<(string Tool, string Id), List<Res>>();
var projStates = new List<ProjState>();
var tagRx = new Regex(@"^\[(unit|integ|ui|cli|perf|static):([A-Z]+-[FN]-\d{3}(?:,[A-Z]+-[FN]-\d{3})*)\]");
XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

foreach (var proj in projects)
{
    var name = Path.GetFileNameWithoutExtension(proj);
    var trx = Path.Combine(trxDir, name + ".trx");
    var exitFile = Path.Combine(trxDir, name + ".exit");
    var st = new ProjState(name);
    projStates.Add(st);
    st.ExitText = File.Exists(exitFile) ? File.ReadAllText(exitFile).Trim() : "not run";
    if (!File.Exists(trx)) { st.Problem = "no TRX results (not run, or the build/host failed)"; continue; }
    st.When = File.GetLastWriteTime(trx);
    st.Stale = st.When < newestSource && !opt.AllowStale;
    var doc = XDocument.Load(trx);
    var counters = doc.Descendants(ns + "Counters").FirstOrDefault();
    int Num(string a) => counters != null && int.TryParse((string?)counters.Attribute(a), out var v) ? v : 0;
    st.Total = Num("total"); st.Failed = Num("failed"); st.Passed = Num("passed");
    var exitOk = st.ExitText == "0" || (st.ExitText != "timeout" && st.Failed > 0);
    if (!exitOk) st.Problem = $"did not finish cleanly (exit {st.ExitText}, {st.Failed} failed tests)";
    foreach (var u in doc.Descendants(ns + "UnitTestResult"))
    {
        var tn = (string?)u.Attribute("testName") ?? "";
        var m = tagRx.Match(tn);
        if (!m.Success) continue;
        var outcome = (string?)u.Attribute("outcome") ?? "Unknown";
        var msg = u.Descendants(ns + "Message").FirstOrDefault()?.Value.Trim().Split('\n')[0] ?? "";
        foreach (var id in m.Groups[2].Value.Split(','))
        {
            var key = (m.Groups[1].Value, id);
            if (!results.TryGetValue(key, out var list)) results[key] = list = new();
            // a project that did not finish cleanly voids everything it printed
            list.Add(new Res(name, tn, st.Problem != null ? "Voided" : outcome, msg));
        }
    }
}

// ---- the receipt result ---------------------------------------------------
if (File.Exists(receiptFile))
{
    var rl = File.ReadAllText(receiptFile).Trim();
    results[("receipt", "CAT-F-003")] = new() { new Res("receipt", rl, rl.StartsWith("PASS") ? "Passed" : "Failed", rl) };
}

// ---- manual evidence ------------------------------------------------------
// tools/records/manual-evidence.txt, one entry per line:
//   ID | YYYY-MM-DD | commit | by | PASS or FAIL | note        (# comments)
// The latest entry (by date, then file order) for an id decides; it counts
// only if its commit is an ancestor of (or equal to) the commit under test.
var manualProblems = new List<string>();
var manualFile = Path.Combine(root, "tools", "records", "manual-evidence.txt");
if (File.Exists(manualFile))
{
    var entries = new List<(string Id, string Date, string Commit, string By, string Result, string Note, int Line)>();
    var lineNo = 0;
    foreach (var raw in File.ReadAllLines(manualFile))
    {
        lineNo++;
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith('#')) continue;
        var p = line.Split('|').Select(x => x.Trim()).ToArray();
        if (p.Length < 5 || !Regex.IsMatch(p[0], @"^[A-Z]+-[FN]-\d{3}$") ||
            !Regex.IsMatch(p[1], @"^\d{4}-\d\d-\d\d$") || !(p[4] == "PASS" || p[4] == "FAIL"))
        { manualProblems.Add($"manual-evidence.txt line {lineNo}: not 'ID | date | commit | by | PASS/FAIL | note'"); continue; }
        entries.Add((p[0], p[1], p[2], p[3], p[4], p.Length > 5 ? p[5] : "", lineNo));
    }
    foreach (var g in entries.GroupBy(e => e.Id))
    {
        var latest = g.OrderBy(e => e.Date, StringComparer.Ordinal).ThenBy(e => e.Line).Last();
        var inHistory = latest.Commit.Length >= 7 &&
            Exec("git", new[] { "merge-base", "--is-ancestor", latest.Commit, "HEAD" }, root,
                TimeSpan.FromSeconds(20), null).ExitCode == 0;
        var ok = latest.Result == "PASS" && inHistory;
        var key = ("manual", g.Key);
        results[key] = new() { new Res("manual-evidence.txt",
            $"{latest.Date} by {latest.By} at {latest.Commit}",
            ok ? "Passed" : "Failed",
            latest.Result != "PASS" ? "latest entry is FAIL" : "its commit is not in this history") };
    }
}

// ---- consistency of SRS, TRACE and the tags -------------------------------
var srsIds = reqs.Select(r => r.Id).ToHashSet();
var problems = new List<string>(traceProblems);
problems.AddRange(manualProblems);
foreach (var r in reqs.Where(r => !trace.ContainsKey(r.Id)))
    problems.Add($"{r.Id} is in the SRS but not in docs/TRACE.txt (FAIL)");
foreach (var id in trace.Keys.Where(id => !srsIds.Contains(id)))
    problems.Add($"{id} is in docs/TRACE.txt but not in the SRS (FAIL)");
var unknown = results.Keys.Where(k => !srsIds.Contains(k.Id)).OrderBy(k => k.Id).ToList();
foreach (var k in unknown) problems.Add($"a check names an id that is not in the SRS: {k.Tool}:{k.Id}");

// ---- CHECK lines ----------------------------------------------------------
string StatusOf(List<Res> l) => l.All(x => x.Outcome == "Passed") ? "PASS" : "FAIL";
string DetailOf(List<Res> l)
{
    var bad = l.Where(x => x.Outcome != "Passed").ToList();
    if (bad.Count == 0) return l[0].Project is "manual-evidence.txt" or "receipt" ? (l[0].Project == "receipt" ? "" : "manual entry ") + l[0].Test : $"{l.Count} test{(l.Count == 1 ? "" : "s")}";
    var first = bad[0];
    return $"{bad.Count} of {l.Count} not passed: {first.Test} -> {first.Outcome}" +
        (first.Message.Length > 0 ? $" ({Trunc(first.Message, 120)})" : "");
}
var checks = results.OrderBy(k => Array.IndexOf(validTools, k.Key.Tool)).ThenBy(k => k.Key.Id, StringComparer.Ordinal).ToList();
Console.WriteLine();
if (!opt.NoChecks)
    foreach (var (key, list) in checks)
        Console.WriteLine($"CHECK {key.Tool}:{key.Id} {StatusOf(list)} {DetailOf(list)}");
Console.WriteLine($"CHECKS-DONE {checks.Count}");

// ---- the table ------------------------------------------------------------
Console.WriteLine();
Console.WriteLine($"COMMIT {sha}  {(dirty ? "DIRTY: uncommitted changes in tracked files" : "clean checkout")}");
Console.WriteLine($"TREE   {root}");
Console.WriteLine($"MACHINE {Environment.MachineName}, {Environment.ProcessorCount} logical CPUs, " +
    $"{GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1L << 30)} GB RAM, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
Console.WriteLine("TEST PROJECTS");
foreach (var p in projStates)
    Console.WriteLine($"  {p.Name,-38} {(p.Problem != null ? "NOT CLEAN: " + p.Problem : $"{p.Passed} passed, {p.Failed} failed of {p.Total}")}" +
        $"{(p.Stale ? "  STALE (sources changed since)" : "")}");
if (projStates.Count == 0) Console.WriteLine("  (no test projects found under tests/)");
Console.WriteLine();
Console.WriteLine("REQUIREMENT TABLE  (PASS needs a passing check from EVERY tool docs/TRACE.txt lists)");
Console.WriteLine(new string('-', 100));
int pass = 0, missingChecks = 0;
var failLines = new List<string>();
var byPrio = new Dictionary<string, (int Pass, int Total)>();
bool Stale(List<Res> l) => l.Any(x => projStates.FirstOrDefault(p => p.Name == x.Project)?.Stale == true);
foreach (var r in reqs)
{
    var cells = new List<string>();
    var ok = trace.ContainsKey(r.Id);
    var required = trace.GetValueOrDefault(r.Id) ?? new List<string>();
    if (!ok) cells.Add("NOT-IN-TRACE");
    foreach (var tool in required)
    {
        if (!results.TryGetValue((tool, r.Id), out var list)) { cells.Add($"{tool}:MISSING"); ok = false; missingChecks++; continue; }
        var s = Stale(list) ? "STALE" : StatusOf(list);
        cells.Add($"{tool}:{s}");
        if (s != "PASS") { ok = false; if (s == "FAIL") failLines.Add($"  {r.Id} {tool}: {DetailOf(list)}"); }
    }
    foreach (var tool in validTools.Where(t => !required.Contains(t) && results.ContainsKey((t, r.Id))))
    {   // a check TRACE.txt did not ask for: shown, and a failure still counts
        var list = results[(tool, r.Id)];
        var s = StatusOf(list);
        cells.Add($"{tool}:{s}(extra)");
        if (s != "PASS") { ok = false; failLines.Add($"  {r.Id} {tool}: {DetailOf(list)}"); }
    }
    if (ok) pass++;
    var (pp, pt) = byPrio.GetValueOrDefault(r.Priority);
    byPrio[r.Priority] = (pp + (ok ? 1 : 0), pt + 1);
    Console.WriteLine($"{r.Id,-10} {(ok ? "PASS" : "FAIL"),-5} {r.Priority,-6} {string.Join(' ', cells)}");
}
Console.WriteLine(new string('-', 100));
foreach (var l in failLines.Take(40)) Console.WriteLine(l);
foreach (var p in problems) Console.WriteLine($"  PROBLEM: {p}");
foreach (var p in projStates.Where(p => p.Problem != null))
    Console.WriteLine($"  test project {p.Name}: {p.Problem}");
Console.WriteLine($"{pass} of {reqs.Count} requirements pass, {reqs.Count - pass} fail ({missingChecks} required checks missing); " +
    string.Join(", ", byPrio.OrderBy(k => k.Key).Select(k => $"{k.Key}: {k.Value.Pass}/{k.Value.Total}")));
var clean = pass == reqs.Count && problems.Count == 0 && projStates.All(p => p.Problem == null && !p.Stale);
Console.WriteLine(clean ? "RESULT: ALL PASS" : "RESULT: NOT ALL PASS");
return clean ? 0 : 1;

// ===========================================================================
static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "...";

// --selftest: prove the receipt machinery is not vacuous (a tamper IS seen, the
// ACL DOES refuse writes, cleanup works). Exit 0 = all good.
static int SelfTest()
{
    var bad = 0;
    void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) bad++; }
    var dir = Path.Combine(Path.GetTempPath(), "reelkeeper-selftest-" + Guid.NewGuid().ToString("N")[..8]);
    try
    {
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "a.mp4"), "video a");
        File.WriteAllText(Path.Combine(dir, "sub", "b.mp4"), "video b");
        Check(Protect(dir) == "", "Protect applies the read-only attribute and the deny-write ACL");
        var r0 = Receipt(dir);
        Check(r0.Count == 3, $"receipt lists 2 files and 1 folder ({r0.Count} entries)");
        Check(Receipt(dir).SequenceEqual(r0), "an unchanged tree gives an identical receipt");
        bool Refused(Action a) { try { a(); return false; } catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return true; } }
        Check(Refused(() => File.AppendAllText(Path.Combine(dir, "a.mp4"), "x")), "an append is refused");
        Check(Refused(() => File.WriteAllText(Path.Combine(dir, "new.mp4"), "x")), "a new file is refused");
        Check(Refused(() => File.Delete(Path.Combine(dir, "a.mp4"))), "a delete is refused");
        Check(Refused(() => File.Move(Path.Combine(dir, "a.mp4"), Path.Combine(dir, "c.mp4"))), "a rename is refused");
        Check(Refused(() => File.SetLastWriteTimeUtc(Path.Combine(dir, "a.mp4"), DateTime.UtcNow)), "an mtime change is refused");
        Check(Receipt(dir).SequenceEqual(r0), "after the refused attempts the receipt is still identical");
        Unprotect(dir);
        File.AppendAllText(Path.Combine(dir, "a.mp4"), "x");
        var r1 = Receipt(dir);
        Check(!r1.SequenceEqual(r0) && r1.Keys.SequenceEqual(r0.Keys), "a one-byte change IS seen by the receipt (same file list)");
        File.WriteAllText(Path.Combine(dir, "new.mp4"), "x");
        Check(Receipt(dir).Keys.Count == 4, "an added file IS seen");
        File.Delete(Path.Combine(dir, "new.mp4"));
        File.SetLastWriteTimeUtc(Path.Combine(dir, "sub", "b.mp4"), new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Check(Receipt(dir)["sub/b.mp4"] != r0["sub/b.mp4"], "an mtime-only change IS seen");
    }
    finally
    {
        try { Unprotect(dir); Directory.Delete(dir, true); } catch { }
    }
    Console.WriteLine(bad == 0 ? "SELFTEST PASS" : $"SELFTEST FAIL ({bad})");
    return bad == 0 ? 0 : 1;
}

static void CopyTree(string from, string to)
{
    Directory.CreateDirectory(to);
    foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, d)));
    foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        File.Copy(f, Path.Combine(to, Path.GetRelativePath(from, f)), overwrite: true);
}

static string Sha256Of(string path)
{
    using var s = File.OpenRead(path);
    return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s));
}

// path -> "size|mtime ticks|attributes|sha256" (files), "dir|attributes" (folders)
static SortedDictionary<string, string> Receipt(string dir)
{
    var d = new SortedDictionary<string, string>(StringComparer.Ordinal);
    foreach (var f in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories))
    {
        var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
        if (Directory.Exists(f)) d[rel + "/"] = "dir|" + (int)File.GetAttributes(f);
        else
        {
            var fi = new FileInfo(f);
            d[rel] = $"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}|{(int)fi.Attributes}|{Sha256Of(f)}";
        }
    }
    return d;
}

static string Account() => $"{Environment.UserDomainName}\\{Environment.UserName}";

// Read-only attribute on every file + a deny-write/delete ACL for this user,
// then PROVE it: a write to the first file must fail. Returns "" or a problem.
static string Protect(string dir)
{
    foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        File.SetAttributes(f, File.GetAttributes(f) | FileAttributes.ReadOnly);
    // Specific rights, found by experiment: the W shorthand includes
    // SYNCHRONIZE and a deny of D (DELETE) blocks even listing the folder;
    // (WD,AD,WEA,WA,DC) lists and reads fine, and refuses writes, appends,
    // attribute/mtime changes, deletes and renames.
    var r = Exec("icacls", new[] { dir, "/deny", $"{Account()}:(OI)(CI)(WD,AD,WEA,WA,DC)", "/T", "/C", "/Q" },
        dir, TimeSpan.FromMinutes(2), null);
    if (r.ExitCode != 0) return $"icacls deny failed (exit {r.ExitCode}): {Trunc(r.Stdout + r.Stderr, 150)}";
    var first = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).FirstOrDefault();
    if (first == null) return "";
    try
    {
        using var fs = new FileStream(first, FileMode.Append, FileAccess.Write);
        fs.WriteByte(0);
        return "the read-only copy accepted a write: the deny-write ACL is not effective";
    }
    catch (UnauthorizedAccessException) { return ""; }
    catch (IOException) { return ""; }
}

static void Unprotect(string dir)
{
    Exec("icacls", new[] { dir, "/remove:d", Account(), "/T", "/C", "/Q" }, dir, TimeSpan.FromMinutes(2), null);
    foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        try { File.SetAttributes(f, File.GetAttributes(f) & ~FileAttributes.ReadOnly); } catch { }
}

static string FindRoot()
{
    if (AppContext.GetData("EntryPointFilePath") is string ep)
    {
        var d = Path.GetDirectoryName(ep);
        if (d != null && File.Exists(Path.Combine(d, "..", "docs", "SRS.txt")))
            return Path.GetFullPath(Path.Combine(d, ".."));
    }
    for (var d = new DirectoryInfo(Directory.GetCurrentDirectory()); d != null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "docs", "SRS.txt"))) return d.FullName;
    throw new InvalidOperationException("repo root (docs/SRS.txt) not found");
}

static List<Req> ParseSrs(string path)
{
    // | CAT-F-001 | requirement | rationale | source | Must | Test |
    var rx = new Regex(@"^\|\s*([A-Z]+-[FN]-\d{3})\s*\|(.*)\|\s*$");
    var list = new List<Req>();
    foreach (var line in File.ReadAllLines(path))
    {
        var m = rx.Match(line);
        if (!m.Success) continue;
        var cols = m.Groups[2].Value.Split('|').Select(c => c.Trim()).ToArray();
        if (cols.Length < 5) continue;
        list.Add(new Req(m.Groups[1].Value, cols[0], cols[^2], cols[^1]));
    }
    return list;
}

static (Dictionary<string, List<string>> Map, List<string> Problems) ParseTrace(string path, string[] valid)
{
    var map = new Dictionary<string, List<string>>();
    var problems = new List<string>();
    if (!File.Exists(path)) { problems.Add("docs/TRACE.txt does not exist: every requirement is FAIL"); return (map, problems); }
    var n = 0;
    foreach (var raw in File.ReadAllLines(path))
    {
        n++;
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith('#')) continue;
        var m = Regex.Match(line, @"^([A-Z]+-[FN]-\d{3}):\s*(.+)$");
        if (!m.Success) { problems.Add($"TRACE.txt line {n}: not 'ID: tool, tool'"); continue; }
        var tools = m.Groups[2].Value.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
        foreach (var t in tools.Where(t => !valid.Contains(t))) problems.Add($"TRACE.txt line {n}: unknown tool '{t}'");
        if (map.ContainsKey(m.Groups[1].Value)) problems.Add($"TRACE.txt line {n}: {m.Groups[1].Value} listed twice");
        map[m.Groups[1].Value] = tools.Where(valid.Contains).Distinct().ToList();
        if (tools.Count == 0) problems.Add($"TRACE.txt line {n}: no tool listed for {m.Groups[1].Value}");
    }
    return (map, problems);
}

static (string Sha, bool Dirty) GitState(string root)
{
    var h = Exec("git", new[] { "rev-parse", "HEAD" }, root, TimeSpan.FromSeconds(15), null);
    var d = Exec("git", new[] { "status", "--porcelain", "--untracked-files=no" }, root, TimeSpan.FromSeconds(30), null);
    return (h.ExitCode == 0 ? h.Stdout.Trim() : "no-git", d.ExitCode != 0 || d.Stdout.Trim().Length > 0);
}

static DateTime NewestSource(string root)
{
    var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", "out", "node_modules" };
    DateTime best = DateTime.MinValue;
    void Walk(string dir)
    {
        foreach (var f in Directory.GetFiles(dir))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is ".cs" or ".csproj" or ".props" or ".axaml" or ".json" or ".txt" or ".sln" or ".slnx")
                best = new[] { best, File.GetLastWriteTime(f) }.Max();
        }
        foreach (var d in Directory.GetDirectories(dir))
            if (!skip.Contains(Path.GetFileName(d))) Walk(d);
    }
    Walk(root);
    return best;
}

static ExecResult Exec(string exe, IEnumerable<string> args, string cwd, TimeSpan timeout, Dictionary<string, string>? env)
{
    var psi = new ProcessStartInfo(exe)
    {
        WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true,
        RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
    };
    foreach (var a in args) psi.ArgumentList.Add(a);
    if (env != null) foreach (var (k, v) in env) psi.Environment[k] = v;
    try
    {
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var so = new StringBuilder(); var se = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (so) so.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (se) se.AppendLine(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        var timedOut = !p.WaitForExit(timeout);
        if (timedOut) { try { p.Kill(entireProcessTree: true); } catch { } }
        p.WaitForExit();
        return new ExecResult(timedOut ? -1 : p.ExitCode, so.ToString(), se.ToString(), timedOut);
    }
    catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
    {
        return new ExecResult(-2, "", ex.Message, false);
    }
}

record Req(string Id, string Text, string Priority, string Verification);
record Res(string Project, string Test, string Outcome, string Message);
record ExecResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

class ProjState(string name)
{
    public string Name = name;
    public string ExitText = "";
    public string? Problem;
    public bool Stale;
    public DateTime When;
    public int Total, Passed, Failed;
}

class Options
{
    public bool OfRecord, TableOnly, AllowStale, NoChecks, SelfTest;
    public string? Only;
    public string Config = "Release";
    public int TimeoutMinutes = int.TryParse(Environment.GetEnvironmentVariable("REELKEEPER_TEST_TIMEOUT_MIN"), out var t) ? t : 30;
    public Options(string[] a)
    {
        for (int i = 0; i < a.Length; i++)
            switch (a[i])
            {
                case "--of-record": OfRecord = true; break;
                case "--table": TableOnly = true; break;
                case "--allow-stale": AllowStale = true; break;
                case "--no-checks": NoChecks = true; break;
                case "--selftest": SelfTest = true; break;
                case "--only": Only = a[++i]; break;
                case "--config": Config = a[++i]; break;
            }
    }
}
