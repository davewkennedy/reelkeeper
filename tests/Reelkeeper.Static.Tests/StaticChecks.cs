using System.Text.RegularExpressions;
using System.Xml.Linq;
using Reelkeeper.TestKit;
using Xunit;

namespace Reelkeeper.Static.Tests;

/// <summary>Scans of the product source and built assemblies.
/// Every scan first proves its own detector on known-bad and known-good
/// samples, so a clean result can never be a broken regex.</summary>
public class StaticChecks(Xunit.Abstractions.ITestOutputHelper output)
{
    // ======================================================================
    // CAT-F-003: video files are never written, moved, renamed or deleted.
    // The only write into a user folder is an XMP sidecar on request; previews
    // and temp files live in the catalog folder. So write-capable file APIs
    // are allowed ONLY in the files listed here, each with its reason.
    // ======================================================================
    static readonly (Regex Path, string Why)[] WriteAllowed =
    {
        (new(@"^src/Reelkeeper\.Catalog/"), "the catalog folder: catalog.reelkeeper, catalog.lock, backups/, previews/"),
        (new(@"^src/Reelkeeper\.Media/(FfmpegThumbnailer|PreviewQueue|Preview\w*)\.cs$"), "previews and temp files in the catalog folder"),
        (new(@"^src/Reelkeeper\.\w+/(Xmp|Sidecar)\w*\.cs$"), "the XMP sidecar writer (explicit user request, temp file + rename)"),
    };

    // The ONE sanctioned write path outside those folders (SDD 4.13): IFileSystem.WriteSidecar. It must refuse
    // everything but .xmp and .json and replace atomically (temp file + rename). Write APIs are allowed only
    // INSIDE that method, and the method must still carry its extension guard.
    static readonly (Regex Path, string Method, string[] GuardLiterals, string Why)[] SanctionedWriters =
    {
        (new(@"^src/Reelkeeper\.Hosting/WindowsFileSystem\.cs$"), "WriteSidecar", new[] { ".xmp", ".json", "Refused" },
            "WriteSidecar: .xmp/.json only, atomic temp file + rename; never a video path"),
        // The viewer's frame grabber deletes only pictures it made itself, in %TEMP%\reelkeeper-frames-<pid>.
        // Only these three methods may delete; any other delete in the file stays red (Peggy).
        (new(@"^src/Reelkeeper\.App/Viewer/Player/FrameGrabber\.cs$"), "TryDelete", new[] { "File.Delete" },
            "TryDelete: removes one frame file the grabber made"),
        (new(@"^src/Reelkeeper\.App/Viewer/Player/FrameGrabber\.cs$"), "Dispose", new[] { "recursive: false", "TryDelete", "IsReparsePoint" },
            "Dispose: its own frames, then its own folder only if empty (non-recursive)"),
        (new(@"^src/Reelkeeper\.App/Viewer/Player/FrameGrabber\.cs$"), "RemoveStaleFolders",
            new[] { "FramesDir", "FrameFile", "ProcessAlive", "Environment.ProcessId", "recursive: false", "EnumerateDirectories(dir).Any()", "IsReparsePoint" },
            "RemoveStaleFolders: only another, dead process's reelkeeper-frames-<pid> folder holding nothing but f<n>.bmp files, no subfolders, non-recursive"),
    };

    static readonly Regex[] WritePatterns =
    {
        new(@"\bFile\s*\.\s*(Delete|Move|Replace|Copy|Create|CreateText|OpenWrite|AppendAll\w*|WriteAll\w*|SetLastWriteTime\w*|SetCreationTime\w*|SetLastAccessTime\w*|SetAttributes|SetUnixFileMode|Encrypt|Decrypt|SetAccessControl)\b"),
        new(@"\bDirectory\s*\.\s*(Delete|Move)\b"),
        new(@"\.\s*(MoveTo|CopyTo)\s*\("),
        new(@"\.\s*Delete\s*\(\s*\)"),
        new(@"\bFileMode\s*\.\s*(Create|CreateNew|Append|Truncate|OpenOrCreate)\b"),
        new(@"\bFileAccess\s*\.\s*(Write|ReadWrite)\b"),
        new(@"\bnew\s+FileInfo\s*\([^)]*\)\s*\.\s*(Delete|MoveTo|CopyTo|Replace|Attributes\s*=)"),
        new(@"\bFileSystem\s*\.\s*(Delete|Move|Write|Copy)\w*\s*\("),
    };

    [Theory]
    [InlineData("File.Delete(p);", true)]
    [InlineData("System.IO.File.Move(a, b);", true)]
    [InlineData("File.WriteAllText(p, x);", true)]
    [InlineData("File.SetLastWriteTimeUtc(p, t);", true)]
    [InlineData("new FileStream(p, FileMode.Create);", true)]
    [InlineData("File.Open(p, FileMode.Open, FileAccess.ReadWrite);", true)]
    [InlineData("fi.MoveTo(dest);", true)]
    [InlineData("Directory.Delete(d, true);", true)]
    [InlineData("var t = name.Replace(\"a\", \"b\");", false)]
    [InlineData("using var s = File.OpenRead(p);", false)]
    [InlineData("File.ReadAllText(p);", false)]
    [InlineData("new FileStream(p, FileMode.Open, FileAccess.Read);", false)]
    [InlineData("File.Exists(p); Directory.EnumerateFiles(d);", false)]
    public void WriteDetectorSelfCheck(string code, bool shouldHit) =>
        Assert.Equal(shouldHit, WritePatterns.Any(r => r.IsMatch(code)));

    [Fact]
    public void CommentsAndStringsAreIgnoredByTheScanner()
    {
        Assert.DoesNotContain("File.Delete", Source.Strip("// File.Delete(x)\nvar a = 1; /* File.Move() */", false));
        Assert.DoesNotContain("File.Delete", Source.Strip("var s = \"File.Delete(x)\";", false));
        Assert.Contains("File.Delete", Source.Strip("var s = \"File.Delete(x)\";", true));
        Assert.Contains("File.Delete", Source.Strip("File.Delete(x); // done", false));
        Assert.DoesNotContain("File.Delete", Source.Strip("var s = @\"File.Delete(\"\"x\"\")\";", false));
        Assert.Equal(2, Source.Strip("a\n// b\nc", false).Count(c => c == '\n'));   // line numbers kept
    }

    [Fact]
    public void TheSanctionedWriterExceptionIsNarrow()
    {
        // two methods in one file: a write in WriteSidecar is allowed, the same write in Other is not
        const string code = "class F {\n  void WriteSidecar(string p) {\n    if (x) { throw new E(\"}\"); }\n    File.WriteAllText(p, t);\n  }\n  void Other(string p) {\n    File.Delete(p);\n  }\n}\n";
        var blank = Source.Strip(code, false);
        var r = Source.MethodRange(blank, "WriteSidecar");
        Assert.NotNull(r);
        Assert.Equal((2, 5), (r!.Value.From, r.Value.To));       // the brace inside the string did not end it early
        var hits = Source.Find(new[] { new Source.File("x", "x.cs", blank) }, WritePatterns);
        Assert.Equal(new[] { 4, 7 }, hits.Select(h => h.Line).Distinct().Order().ToArray());
        var left = hits.Where(h => !(h.Line >= r.Value.From && h.Line <= r.Value.To)).Select(h => h.Line).Distinct().ToArray();
        Assert.Equal(new[] { 7 }, left);                          // the Delete in Other stays red
        Assert.Null(Source.MethodRange(blank, "Missing"));
    }

    [StaticFact("CAT-F-003")]
    public void NoWriteApisOutsideTheAllowedFiles()
    {
        var files = Source.Cs();
        Assert.True(files.Count >= 20, $"only {files.Count} source files scanned: wrong root?");
        var hits = Source.Find(files, WritePatterns, rel => WriteAllowed.Any(a => a.Path.IsMatch(rel)));
        // sanctioned writers: hits inside the named method are fine, provided its guard is intact
        var withStrings = Source.Cs(strings: true).ToDictionary(f => f.Rel);
        foreach (var w in SanctionedWriters)
        {
            var file = files.FirstOrDefault(f => w.Path.IsMatch(f.Rel));
            Assert.True(file != null, $"the sanctioned writer file for {w.Method} was not found: the allowlist is stale");
            var range = Source.MethodRange(file!.Code, w.Method);
            Assert.True(range != null, $"{file.Rel}: method {w.Method} not found: the allowlist is stale");
            var body = withStrings[file.Rel].Code[range!.Value.StartIndex..(range.Value.EndIndex + 1)];
            foreach (var lit in w.GuardLiterals)
                Assert.True(body.Contains(lit), $"{file.Rel}: {w.Method} lost its guard (no \"{lit}\" in its body): {w.Why}");
            hits.RemoveAll(h => h.Rel == file.Rel && h.Line >= range.Value.From && h.Line <= range.Value.To);
        }
        // a hit in a sanctioned FILE but outside its method stays in `hits`, and so stays red
        Assert.True(hits.Count == 0,
            "write-capable file APIs outside the allowed files (a video file must never be written, moved, " +
            "renamed or deleted; allowlist in StaticChecks.cs with a reason):\n  " + Source.Describe(hits));
    }

    // ======================================================================
    // NF-N-001: nothing is sent over the network. (The runtime half, which
    // watches the process's TCP/UDP endpoints, is an integ test.)
    // ======================================================================
    static readonly Regex[] NetworkPatterns =
    {
        new(@"\b(HttpClient|HttpMessageHandler|SocketsHttpHandler|HttpClientHandler|WebClient|WebRequest|HttpWebRequest|HttpListener|TcpClient|TcpListener|UdpClient|NetworkStream|ClientWebSocket|WebSocket|SmtpClient|Ping)\b"),
        new(@"\bnew\s+Socket\s*\(|\bSocket\s*\.\s*\w+\s*\("),
        new(@"\bDns\s*\.\s*\w+\s*\("),
        new(@"\busing\s+System\.Net\s*\.\s*(Http|Sockets|WebSockets|Mail|NetworkInformation)\b"),
        new(@"\b(UpdateManager|GithubSource|SimpleWebSource|HttpDownloader)\b"),   // Velopack's network paths
        new(@"\bNetworkInterface\b"),
    };

    [Theory]
    [InlineData("using var c = new HttpClient();", true)]
    [InlineData("var s = new Socket(a, b, c);", true)]
    [InlineData("var ip = await Dns.GetHostEntryAsync(h);", true)]
    [InlineData("using System.Net.Http;", true)]
    [InlineData("new UpdateManager(src);", true)]
    [InlineData("var path = Path.Combine(a, b);", false)]
    [InlineData("var x = new HttpMethod();", false)]
    public void NetworkDetectorSelfCheck(string code, bool shouldHit) =>
        Assert.Equal(shouldHit, NetworkPatterns.Any(r => r.IsMatch(code)));

    [StaticFact("NF-N-001")]
    public void NoNetworkApisInTheSource()
    {
        var files = Source.Cs();
        Assert.True(files.Count >= 20, "too few files scanned");
        // Network APIs only. A URL string is an identifier (an XML namespace such as http://ns.adobe.com/xap/1.0/
        // is never fetched), so URL strings are not scanned; the API and assembly-reference scans are the guard.
        var hits = Source.Find(files, NetworkPatterns);
        Assert.True(hits.Count == 0, "network APIs in the product source:\n  " + Source.Describe(hits));
    }

    [StaticFact("NF-N-001")]
    public void NoUpdateManagerInProjectFiles()
    {
        // Velopack's UpdateManager reaches the network; the App uses Velopack for startup only.
        var csprojs = Directory.GetFiles(Path.Combine(TestEnv.RepoRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .Where(p => !p.Contains("\\obj\\") && !p.Contains("\\bin\\")).ToList();
        Assert.True(csprojs.Count >= 5, "too few project files scanned");
        var bad = csprojs.Where(p => Regex.IsMatch(File.ReadAllText(p), @"\bUpdateManager\b")).ToList();
        Assert.True(bad.Count == 0, "UpdateManager appears in: " + string.Join(", ", bad.Select(Path.GetFileName)));
    }

    static readonly string[] ForbiddenRefs =
    {
        "System.Net.Http", "System.Net.Sockets", "System.Net.NameResolution", "System.Net.Requests",
        "System.Net.WebClient", "System.Net.WebSockets", "System.Net.WebSockets.Client",
        "System.Net.HttpListener", "System.Net.Mail", "System.Net.Ping", "System.Net.WebProxy",
    };

    [StaticFact("NF-N-001")]
    public void NoNetworkAssemblyReferencesInReelkeeperDlls()
    {
        var bad = new List<string>();
        var scanned = 0;
        foreach (var p in new[] { "Reelkeeper.Core", "Reelkeeper.Catalog", "Reelkeeper.Media", "Reelkeeper.Cli", "Reelkeeper.App" })
        {
            var dll = Source.BuiltDll(p);
            Assert.True(dll != null, $"{p} has no built {Source.Configuration} DLL: the product did not build");
            scanned++;
            foreach (var r in Source.AssemblyRefs(dll!).Where(r => ForbiddenRefs.Contains(r)))
                bad.Add($"{p}.dll references {r}");
        }
        Assert.Equal(5, scanned);
        Assert.True(bad.Count == 0, "Reelkeeper assemblies reference network assemblies:\n  " + string.Join("\n  ", bad));
    }

    // ======================================================================
    // ARCH-N-002: Core references nothing but the base library; Catalog and
    // Media implement Core interfaces; the hosts (Cli, App) wire them.
    // ======================================================================
    static List<string> ProjectRefs(string project)
    {
        var csproj = Path.Combine(TestEnv.RepoRoot, "src", project, project + ".csproj");
        var x = XDocument.Load(csproj);
        return x.Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension((string?)e.Attribute("Include") ?? "")).ToList();
    }

    static List<string> PackageRefs(string project)
    {
        var csproj = Path.Combine(TestEnv.RepoRoot, "src", project, project + ".csproj");
        return XDocument.Load(csproj).Descendants("PackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? "").ToList();
    }

    [StaticFact("ARCH-N-002")]
    public void CoreReferencesOnlyTheBaseLibrary()
    {
        Assert.Empty(ProjectRefs("Reelkeeper.Core"));
        Assert.Empty(PackageRefs("Reelkeeper.Core"));
        var dll = Source.BuiltDll("Reelkeeper.Core");
        Assert.True(dll != null, "Reelkeeper.Core has no built DLL");
        var bad = Source.AssemblyRefs(dll!).Where(r => !(r.StartsWith("System.") || r is "System" or "netstandard" or "mscorlib")).ToList();
        Assert.True(bad.Count == 0, "Reelkeeper.Core references non-BCL assemblies: " + string.Join(", ", bad));
    }

    static readonly Regex[] CoreForbidden =
    {
        new(@"\b(Microsoft\s*\.\s*Data\s*\.\s*Sqlite|SqliteConnection|SqliteCommand|SQLitePCL)\b"),
        new(@"\b(Avalonia|LibVLCSharp|CommunityToolkit)\b"),
        new(@"\b(ffmpeg|ffprobe|FFmpeg|Ffmpeg|Ffprobe|FFprobe)\w*\b"),
    };

    [StaticFact("ARCH-N-002")]
    public void CoreSourceNamesNoStorageMediaOrUiTypes()
    {
        var files = Source.Cs("Reelkeeper.Core");
        Assert.True(files.Count >= 5, "too few Core files scanned");
        var hits = Source.Find(files, CoreForbidden);
        Assert.True(hits.Count == 0, "Core source names SQLite, FFmpeg or UI types (SDD 2):\n  " + Source.Describe(hits));
    }

    [StaticFact("ARCH-N-002")]
    public void ProjectReferencesFollowTheLayering()
    {
        Assert.Equal(new[] { "Reelkeeper.Core" }, ProjectRefs("Reelkeeper.Catalog").Order().ToArray());
        Assert.Equal(new[] { "Reelkeeper.Core" }, ProjectRefs("Reelkeeper.Media").Order().ToArray());
        // Reelkeeper.Hosting is the composition root (AddReelkeeper): it wires Core, Catalog and Media for each host
        var hostOk = new[] { "Reelkeeper.Core", "Reelkeeper.Catalog", "Reelkeeper.Media", "Reelkeeper.Hosting" };
        var hosting = ProjectRefs("Reelkeeper.Hosting").Except(new[] { "Reelkeeper.Core", "Reelkeeper.Catalog", "Reelkeeper.Media" }).ToList();
        Assert.True(hosting.Count == 0, $"Reelkeeper.Hosting references {string.Join(", ", hosting)}: it may reference only Core, Catalog and Media");
        foreach (var host in new[] { "Reelkeeper.Cli", "Reelkeeper.App" })
        {
            var extra = ProjectRefs(host).Except(hostOk).ToList();
            Assert.True(extra.Count == 0, $"{host} references {string.Join(", ", extra)}: hosts may reference only Core, Catalog and Media");
        }
        // nothing references a host
        foreach (var p in new[] { "Reelkeeper.Core", "Reelkeeper.Catalog", "Reelkeeper.Media", "Reelkeeper.Hosting" })
            Assert.DoesNotContain(ProjectRefs(p), r => r is "Reelkeeper.Cli" or "Reelkeeper.App");
    }

    static readonly Regex[] HostForbidden =
    {
        new(@"\b(Microsoft\s*\.\s*Data\s*\.\s*Sqlite|SqliteConnection|SqliteCommand)\b"),   // hosts call Core services, not SQLite
    };

    [StaticFact("ARCH-N-002")]
    public void HostsNeverTouchSqliteDirectly()
    {
        var files = Source.Cs("Reelkeeper.Cli").Concat(Source.Cs("Reelkeeper.App")).ToList();
        Assert.True(files.Count >= 5, "too few host files scanned");
        var hits = Source.Find(files, HostForbidden);
        Assert.True(hits.Count == 0, "the App/Cli reach into SQLite instead of calling Core services:\n  " + Source.Describe(hits));
    }

    // ======================================================================
    // NF-N-002 (hygiene, Peggy's condition): the crash hooks (REELKEEPER_TEST_HOOKS / REELKEEPER_CRASH_AFTER, Bill's
    // TestHooks class) exist ONLY in a build made with -p:ReelkeeperTestHooks=true. No built Reelkeeper assembly in
    // the tree (src bin folders, the installer's output) may contain the symbol: a shipped product must not be
    // killable by an environment variable.
    // ======================================================================
    static readonly string[] HookMarkers = { "REELKEEPER_CRASH_AFTER", "REELKEEPER_TEST_HOOKS", "AfterWriteStatement" };

    static bool ContainsHook(byte[] bytes)
    {
        foreach (var m in HookMarkers)
            foreach (var enc in new[] { System.Text.Encoding.UTF8, System.Text.Encoding.Unicode })
                if (bytes.AsSpan().IndexOf(enc.GetBytes(m)) >= 0) return true;
        return false;
    }

    [Fact]
    public void HookDetectorSelfCheck()
    {
        Assert.True(ContainsHook(System.Text.Encoding.Unicode.GetBytes("xx REELKEEPER_CRASH_AFTER yy")));     // a .NET user string is UTF-16
        Assert.True(ContainsHook(System.Text.Encoding.UTF8.GetBytes("call AfterWriteStatement")));          // a method name is UTF-8
        Assert.False(ContainsHook(System.Text.Encoding.UTF8.GetBytes("a normal assembly with SqliteConnection")));
    }

    [StaticFact("NF-N-002")]
    public void NoBuiltReelkeeperAssemblyContainsTheCrashHooks()
    {
        var skip = new[] { "\\obj\\", "/obj/" };
        var dlls = new List<string>();
        foreach (var top in new[] { "src", "tools" })
        {
            var dir = Path.Combine(TestEnv.RepoRoot, top);
            if (!Directory.Exists(dir)) continue;
            dlls.AddRange(Directory.GetFiles(dir, "Reelkeeper*.dll", SearchOption.AllDirectories).Where(p => !skip.Any(p.Contains)));
            dlls.AddRange(Directory.GetFiles(dir, "reelkeeper*.dll", SearchOption.AllDirectories).Where(p => !skip.Any(p.Contains)));
        }
        dlls = dlls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.True(dlls.Count >= 5, $"only {dlls.Count} built Reelkeeper assemblies found: build the product first");
        var bad = dlls.Where(p => ContainsHook(File.ReadAllBytes(p))).Select(p => Path.GetRelativePath(TestEnv.RepoRoot, p)).ToList();
        Assert.True(bad.Count == 0,
            "the crash-hook symbol is in built assemblies (a hooks build must go to a temp folder, never into bin/ or the installer): " +
            string.Join(" | ", bad.Take(8)));
    }

    // ======================================================================
    // ARCH-N-001: all business logic is usable through the CLI. Every public
    // operation of the Core service interfaces must be mapped, in
    // src/Reelkeeper.Cli/cli-coverage.txt (Joseph), to a reelkeeper command or
    // declared `internal` with a reason. Joseph's CLI-side test covers the
    // other direction (every command is listed in the file).
    //   IClipService.SetRating: reelkeeper rate
    //   ICatalogService.Something: internal  <reason>
    // ======================================================================
    [StaticFact("ARCH-N-001")]
    public void EveryCoreServiceOperationMapsToACliCommand()
    {
        var dll = Source.BuiltDll("Reelkeeper.Core");
        Assert.True(dll != null, "Reelkeeper.Core has no built DLL");
        var asm = System.Reflection.Assembly.LoadFrom(dll!);
        var ops = asm.GetExportedTypes()
            // every public interface of the services namespace (IServices.cs): the Core's operations,
            // not its ports (Abstractions: ICatalogStore, IMediaProbe, ...)
            .Where(t => t.IsInterface && t.Namespace == "Reelkeeper.Core.Services")
            .SelectMany(t => t.GetMethods().Concat(t.GetInterfaces().SelectMany(i => i.GetMethods()))
                .Where(m => !m.IsSpecialName).Select(m => $"{t.Name}.{m.Name}"))
            .Distinct().Order().ToList();
        Assert.True(ops.Count >= 10, $"only {ops.Count} service operations found: did the interface naming change?");

        var file = Path.Combine(TestEnv.RepoRoot, "src", "Reelkeeper.Cli", "cli-coverage.txt");
        Assert.True(File.Exists(file), "src/Reelkeeper.Cli/cli-coverage.txt does not exist (Joseph writes it): " +
            $"{ops.Count} Core service operations have no recorded CLI command");
        var map = new Dictionary<string, string>();
        var problems = new List<string>();
        var ln = 0;
        foreach (var raw in File.ReadAllLines(file))
        {
            ln++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var m = Regex.Match(line, @"^([A-Za-z]\w*\.[A-Za-z]\w*)\s*:\s*(.+)$");
            if (!m.Success) { problems.Add($"line {ln}: not 'Interface.Method: reelkeeper <command> | internal <reason>'"); continue; }
            if (!map.TryAdd(m.Groups[1].Value, m.Groups[2].Value.Trim())) problems.Add($"line {ln}: {m.Groups[1].Value} listed twice");
        }
        foreach (var k in ops.Except(map.Keys)) problems.Add($"{k} has no CLI mapping");
        foreach (var k in map.Keys.Except(ops)) problems.Add($"{k} is mapped but no longer exists in Core (stale)");
        var internals = map.Where(kv => kv.Key.Length > 0 && kv.Value.StartsWith("internal", StringComparison.Ordinal)).ToList();
        foreach (var kv in internals.Where(kv => kv.Value["internal".Length..].Trim().Length < 5)) problems.Add($"{kv.Key}: internal needs a reason");
        foreach (var kv in map.Where(kv => !kv.Value.StartsWith("internal") && !Regex.IsMatch(kv.Value, @"^reelkeeper\s+\S+")))
            problems.Add($"{kv.Key}: target '{kv.Value}' is neither 'reelkeeper <command>' nor 'internal <reason>'");
        var cap = (int)Math.Ceiling(ops.Count * 0.10);
        if (internals.Count > cap) problems.Add($"{internals.Count} operations are 'internal' (more than {cap} = 10% of {ops.Count})");
        foreach (var kv in internals) output.WriteLine($"internal (no CLI command): {kv.Key} -- {kv.Value["internal".Length..].Trim()}");   // every exemption is visible in the run
        Assert.True(problems.Count == 0, $"{problems.Count} problems ({ops.Count} operations, {internals.Count} internal):\n  " + string.Join("\n  ", problems.Take(15)));
    }

    // ======================================================================
    // NF-N-005 (the static half): every interactive control in the AXAML has
    // an accessible name and is reachable by keyboard. (A person with a screen
    // reader records the manual entry.)
    // ======================================================================
    static readonly HashSet<string> Interactive = new()
    {
        "Button", "ToggleButton", "RadioButton", "CheckBox", "TextBox", "ComboBox", "ListBox", "Slider",
        "MenuItem", "TabItem", "NumericUpDown", "CalendarDatePicker", "DatePicker", "AutoCompleteBox",
        "TreeView", "DataGrid", "ToggleSwitch", "SplitButton", "RepeatButton", "ListBoxItem",
    };
    static readonly HashSet<string> TextFromContent = new()
    { "Button", "ToggleButton", "RadioButton", "CheckBox", "MenuItem", "TabItem", "SplitButton", "RepeatButton", "ToggleSwitch", "ListBoxItem" };
    static readonly HashSet<string> IconOnly = new() { "PathIcon", "Image", "Path", "Viewbox", "Canvas", "Ellipse", "Rectangle" };

    public sealed record A11yIssue(string File, string Element, string Problem);

    public static List<A11yIssue> A11yIssues(XDocument doc, string file, out int scanned)
    {
        var issues = new List<A11yIssue>();
        scanned = 0;
        // controls inside Styles/ControlThemes/ControlTemplates are style setters, not screens
        bool InTemplate(XElement e) => e.Ancestors().Any(a => a.Name.LocalName is "Style" or "ControlTheme" or "ControlTemplate" or "DataTemplate" && a.Name.LocalName != "DataTemplate");
        foreach (var e in doc.Descendants().Where(e => Interactive.Contains(e.Name.LocalName) && !InTemplate(e)))
        {
            scanned++;
            string Attr(string name) => (string?)e.Attributes().FirstOrDefault(a => a.Name.LocalName == name) ?? "";
            var id = e.Name.LocalName + (Attr("Name").Length > 0 ? $" Name={Attr("Name")}" : Attr("x:Name").Length > 0 ? $" x:Name={Attr("x:Name")}" : "");
            var named = Attr("AutomationProperties.Name").Length > 0 || Attr("AutomationProperties.LabeledBy").Length > 0;
            if (!named)
            {
                bool hasText = false;
                if (TextFromContent.Contains(e.Name.LocalName))
                {
                    var content = Attr("Content") + Attr("Header") + Attr("Text") + Attr("OnContent");
                    var kids = e.Elements().Where(k => !k.Name.LocalName.Contains('.')).ToList();   // not property elements
                    var propKids = e.Elements().Where(k => k.Name.LocalName is "Button.Content" or "ToggleButton.Content" or "CheckBox.Content").ToList();
                    var textKids = kids.Concat(propKids.SelectMany(p => p.Elements())).Where(k => !IconOnly.Contains(k.Name.LocalName)).ToList();
                    hasText = content.Trim().Length > 0 || e.Value.Trim().Length > 0 || textKids.Count > 0;
                }
                if (!hasText) issues.Add(new A11yIssue(file, id, "no AutomationProperties.Name (and no text content to name it)"));
            }
            if (string.Equals(Attr("Focusable"), "False", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Attr("IsTabStop"), "False", StringComparison.OrdinalIgnoreCase))
                issues.Add(new A11yIssue(file, id, "Focusable/IsTabStop=False: not reachable by keyboard"));
        }
        return issues;
    }

    [Fact]
    public void A11yDetectorSelfCheck()
    {
        const string ns = "xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"";
        List<A11yIssue> Run(string body) => A11yIssues(XDocument.Parse($"<Window {ns}><StackPanel>{body}</StackPanel></Window>"), "t", out _);
        Assert.Empty(Run("<Button Content=\"Import\"/>"));
        Assert.Empty(Run("<Button AutomationProperties.Name=\"Import\"><PathIcon Data=\"M0,0\"/></Button>"));
        Assert.Empty(Run("<TextBox AutomationProperties.Name=\"Search\"/>"));
        Assert.NotEmpty(Run("<Button><PathIcon Data=\"M0,0\"/></Button>"));       // icon-only button
        Assert.NotEmpty(Run("<TextBox Watermark=\"Search\"/>"));                  // a watermark is not a name
        Assert.NotEmpty(Run("<Button Content=\"X\" Focusable=\"False\"/>"));       // unreachable by Tab
        Assert.NotEmpty(Run("<Slider Minimum=\"0\" Maximum=\"1\"/>"));
    }

    [StaticFact("NF-N-005")]
    public void EveryInteractiveControlHasAnAccessibleNameAndIsKeyboardReachable()
    {
        var axaml = Directory.GetFiles(Path.Combine(TestEnv.RepoRoot, "src", "Reelkeeper.App"), "*.axaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains("\\obj\\") && !p.Contains("\\bin\\")).ToList();
        Assert.True(axaml.Count >= 1, "no .axaml files found under src/Reelkeeper.App");
        var all = new List<A11yIssue>();
        var total = 0;
        foreach (var f in axaml)
        {
            all.AddRange(A11yIssues(XDocument.Load(f), Path.GetRelativePath(TestEnv.RepoRoot, f).Replace('\\', '/'), out var n));
            total += n;
        }
        Assert.True(all.Count == 0,
            $"{all.Count} accessibility problems in {total} interactive controls ({axaml.Count} files):\n  " +
            string.Join("\n  ", all.Take(12).Select(i => $"{i.File}  <{i.Element}>  {i.Problem}")));
    }
}
