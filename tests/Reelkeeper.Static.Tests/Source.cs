using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using Reelkeeper.TestKit;

namespace Reelkeeper.Static.Tests;

/// <summary>The product's C# sources, with comments (and optionally string
/// contents) blanked so a scan never trips on prose. Line numbers are kept.</summary>
public static class Source
{
    public sealed record File(string Path, string Rel, string Code);

    static readonly string[] Skip = { "\\obj\\", "\\bin\\", "/obj/", "/bin/" };

    /// <summary>All product .cs files (src/**), comments blanked.
    /// strings = false also blanks the CONTENTS of string literals.</summary>
    public static List<File> Cs(string project = "", bool strings = false)
    {
        var src = System.IO.Path.Combine(TestEnv.RepoRoot, "src", project);
        return Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(p => !Skip.Any(s => p.Contains(s)))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .Select(p => new File(p, System.IO.Path.GetRelativePath(TestEnv.RepoRoot, p).Replace('\\', '/'),
                Strip(System.IO.File.ReadAllText(p), strings)))
            .ToList();
    }

    /// <summary>Blank // and /* */ comments; with strings=false also blank
    /// the inside of "..." @"..." $"..." """...""" and '.' literals.</summary>
    public static string Strip(string s, bool strings)
    {
        var o = new StringBuilder(s.Length);
        int i = 0, n = s.Length;
        char Blank(char c) => c is '\n' or '\r' ? c : ' ';
        while (i < n)
        {
            char c = s[i];
            if (c == '/' && i + 1 < n && s[i + 1] == '/')
            { while (i < n && s[i] != '\n') { o.Append(' '); i++; } continue; }
            if (c == '/' && i + 1 < n && s[i + 1] == '*')
            {
                o.Append("  "); i += 2;
                while (i < n && !(s[i] == '*' && i + 1 < n && s[i + 1] == '/')) { o.Append(Blank(s[i])); i++; }
                if (i < n) { o.Append("  "); i += 2; }
                continue;
            }
            // raw string literal """ ... """
            if (c == '"' && i + 2 < n && s[i + 1] == '"' && s[i + 2] == '"')
            {
                int q = 0; while (i + q < n && s[i + q] == '"') q++;
                o.Append(new string('"', q)); i += q;
                while (i < n && !(s[i] == '"' && i + q <= n && s.AsSpan(i, Math.Min(q, n - i)).ToString() == new string('"', q)))
                { o.Append(strings ? s[i] : Blank(s[i])); i++; }
                o.Append(new string('"', Math.Min(q, n - i))); i = Math.Min(n, i + q);
                continue;
            }
            bool verbatim = (c == '@' && i + 1 < n && s[i + 1] == '"') ||
                            ((c == '$') && i + 2 < n && s[i + 1] == '@' && s[i + 2] == '"') ||
                            ((c == '@') && i + 2 < n && s[i + 1] == '$' && s[i + 2] == '"');
            if (verbatim)
            {
                while (s[i] != '"') { o.Append(s[i]); i++; }
                o.Append('"'); i++;
                while (i < n)
                {
                    if (s[i] == '"' && i + 1 < n && s[i + 1] == '"') { o.Append(strings ? "\"\"" : "  "); i += 2; continue; }
                    if (s[i] == '"') break;
                    o.Append(strings ? s[i] : Blank(s[i])); i++;
                }
                if (i < n) { o.Append('"'); i++; }
                continue;
            }
            if (c == '"' || (c == '$' && i + 1 < n && s[i + 1] == '"'))
            {
                if (c == '$') { o.Append('$'); i++; }
                o.Append('"'); i++;
                while (i < n && s[i] != '"' && s[i] != '\n')
                {
                    if (s[i] == '\\' && i + 1 < n) { o.Append(strings ? s.Substring(i, 2) : "  "); i += 2; continue; }
                    o.Append(strings ? s[i] : Blank(s[i])); i++;
                }
                if (i < n && s[i] == '"') { o.Append('"'); i++; }
                continue;
            }
            if (c == '\'' && i + 2 < n && !char.IsLetterOrDigit(i > 0 ? s[i - 1] : ' '))
            {
                int j = i + 1;
                if (s[j] == '\\') j++;
                j++;
                if (j < n && s[j] == '\'')
                { o.Append('\''); o.Append(strings ? s.Substring(i + 1, j - i - 1) : new string(' ', j - i - 1)); o.Append('\''); i = j + 1; continue; }
            }
            o.Append(c); i++;
        }
        return o.ToString();
    }

    public sealed record Hit(string Rel, int Line, string Text, string Pattern);

    public static List<Hit> Find(IEnumerable<File> files, IEnumerable<Regex> patterns, Func<string, bool>? allowed = null)
    {
        var hits = new List<Hit>();
        foreach (var f in files)
        {
            if (allowed != null && allowed(f.Rel)) continue;
            var lines = f.Code.Split('\n');
            for (int ln = 0; ln < lines.Length; ln++)
                foreach (var rx in patterns)
                    if (rx.IsMatch(lines[ln]))
                        hits.Add(new Hit(f.Rel, ln + 1, lines[ln].Trim(), rx.ToString()));
        }
        return hits;
    }

    /// <summary>The 1-based line span of a method's braces, found by name in blanked code
    /// (so braces in strings and comments cannot confuse it), or null if not found.</summary>
    public static (int From, int To, int StartIndex, int EndIndex)? MethodRange(string code, string method)
    {
        var m = Regex.Match(code, @"\b" + Regex.Escape(method) + @"\s*\([^)]*\)\s*\{");
        if (!m.Success) return null;
        int open = code.IndexOf('{', m.Index), depth = 0, i = open;
        for (; i < code.Length; i++)
        {
            if (code[i] == '{') depth++;
            else if (code[i] == '}' && --depth == 0) break;
        }
        if (depth != 0) return null;
        int Line(int idx) => code.AsSpan(0, idx).Count('\n') + 1;
        return (Line(m.Index), Line(i), m.Index, i);
    }

    public static string Describe(IEnumerable<Hit> hits, int max = 8) =>
        string.Join("\n  ", hits.Take(max).Select(h => $"{h.Rel}:{h.Line}  {Trunc(h.Text, 100)}")) +
        (hits.Count() > max ? $"\n  ... and {hits.Count() - max} more" : "");

    static string Trunc(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    // ---- built assemblies --------------------------------------------------
    public static string Configuration =>
        typeof(Source).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "Configuration")?.Value ?? "Release";

    /// <summary>The newest built DLL (or EXE's DLL) of a product project.</summary>
    public static string? BuiltDll(string project)
    {
        var bin = System.IO.Path.Combine(TestEnv.RepoRoot, "src", project, "bin");
        if (!Directory.Exists(bin)) return null;
        // the assembly name can differ from the project name (the CLI builds reelkeeper.dll)
        var csproj = System.IO.Path.Combine(TestEnv.RepoRoot, "src", project, project + ".csproj");
        var asm = System.Xml.Linq.XDocument.Load(csproj).Descendants("AssemblyName").Select(e => e.Value.Trim()).FirstOrDefault() ?? project;
        return Directory.GetFiles(bin, asm + ".dll", SearchOption.AllDirectories)
            .Where(p => p.Contains(Configuration))
            .OrderByDescending(System.IO.File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    public static List<string> AssemblyRefs(string dll)
    {
        using var pe = new PEReader(System.IO.File.OpenRead(dll));
        var md = pe.GetMetadataReader();
        return md.AssemblyReferences.Select(h => md.GetString(md.GetAssemblyReference(h).Name)).ToList();
    }
}
