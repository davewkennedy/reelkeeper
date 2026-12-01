using System.Diagnostics;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.Cli;

public static class CatalogCmds
{
    public static Task<int> Create(Ctx c)
    {
        var folder = c.Rest.Count > 0 ? c.Rest[0] : c.Args.Get("catalog")
                     ?? throw new UsageException("missing <folder>");
        c.NoExtra(1);
        var svc = c.Svc<ICatalogService>();
        var warning = svc.Create(folder);
        if (warning is not null) c.Note("warning: " + warning);
        var info = svc.Info!;
        return Task.FromResult(c.Emit(new { Info = info, Warning = warning },
            w => w.WriteLine($"created {info.Folder}")));
    }

    public static Task<int> Info(Ctx c)
    {
        c.NoExtra(0);
        var info = c.Svc<ICatalogService>().Info!;
        var s = c.Store;
        var data = new
        {
            Info = info,
            Clips = s.ClipCount(),
            Keywords = s.AllKeywords().Count,
            Trips = s.Trips().Count,
            Collections = s.Collections().Count,
        };
        return Task.FromResult(c.Emit(data, w =>
        {
            w.WriteLine($"catalog   {info.Folder}{(info.ReadOnly ? "  (read only: open elsewhere)" : "")}");
            w.WriteLine($"schema    {info.SchemaVersion}");
            w.WriteLine($"clips     {data.Clips}");
            w.WriteLine($"keywords  {data.Keywords}");
            w.WriteLine($"trips     {data.Trips}");
            w.WriteLine($"collections {data.Collections}");
        }));
    }

    public static Task<int> Backup(Ctx c)
    {
        c.NoExtra(0);
        var path = c.Svc<ICatalogService>().Backup();
        return Task.FromResult(c.Emit(new { Path = path }, w => w.WriteLine("backup: " + path)));
    }

    sealed class ProgressNote(Ctx c) : IProgress<ImportProgress>
    {
        readonly Stopwatch _clock = Stopwatch.StartNew();
        long _last = -2000;

        public void Report(ImportProgress p)
        {
            var now = _clock.ElapsedMilliseconds;
            if (now - _last < 1000) return;   // at most one line a second
            _last = now;
            var total = p.FilesTotal is { } t ? "/" + t : "";
            c.Note($"import: {p.FilesSeen}{total} files, {p.Added} added, {p.Skipped} unchanged, {p.Errors} errors");
        }
    }

    /// <summary>Thumbnails and skim strips are made by a background queue; a one-shot command waits for it so the
    /// previews exist when the process exits (--no-wait skips; previews are disposable).</summary>
    public static async Task WaitForPreviews(Ctx c)
    {
        if (c.Args.Flag("no-wait")) return;
        var queue = c.Svc<ICatalogService>().PreviewQueue;
        if (queue is null || queue.Pending == 0) return;
        c.Note($"{queue.Pending} preview(s) still pending, waiting... (Ctrl+C or --no-wait to skip)");
        await queue.WhenIdleAsync(c.Cancel);
    }

    public static async Task<int> Import(Ctx c)
    {
        var folder = c.Arg(0, "<folder>");
        c.NoExtra(1);
        if (!Directory.Exists(folder)) throw new NotFoundException("folder " + folder);
        var options = new ImportOptions { DryRun = c.Args.Flag("dry-run"), AcceptRelinks = !c.Args.Flag("no-relink"), RelinkOffline = c.Args.Flag("relink-offline") };
        var progress = c.Args.Flag("quiet") ? null : new ProgressNote(c);
        var report = await c.Svc<IImportService>().ImportAsync(Path.GetFullPath(folder), options, progress, c.Cancel);
        if (!options.DryRun && !report.Cancelled) await WaitForPreviews(c);
        var code = report.Cancelled ? Exit.Cancelled : report.Errors.Count > 0 ? Exit.Partial : Exit.Ok;
        c.Emit(new { DryRun = options.DryRun, Report = report, ExitCode = code }, w =>
        {
            w.WriteLine($"{(options.DryRun ? "would add" : "added")} {report.Added}, updated {report.Updated}, " +
                        $"unchanged {report.Unchanged}, replaced {report.Replaced}, relinked {report.Relinked}, " +
                        $"relink offers {report.Relinks.Count}, second copies skipped {report.Duplicates.Count}, not video {report.NotVideo}, " +
                        $"errors {report.Errors.Count}{(report.Cancelled ? ", CANCELLED" : "")}");
            if (report.Trips is { } t) w.WriteLine($"{t.Proposed} trip(s) proposed from {t.ClipsConsidered} clip(s)");
            if (report.TripError is { } te) w.WriteLine("  trip proposal failed: " + te);
            foreach (var r in report.Relinks) w.WriteLine($"  relink {r.OldPath} -> {r.NewPath}");
            foreach (var e in report.Errors) w.WriteLine($"  error {e.Path}: {e.Reason}");
        });
        return code;
    }

    public static async Task<int> MissingCheck(Ctx c)
    {
        c.NoExtra(0);
        var r = await c.Svc<IClipService>().CheckFilesAsync(c.Cancel);
        return c.Emit(r, w => w.WriteLine($"ok {r.Ok}, missing {r.Missing}, offline {r.Offline}, changed {r.Changed}"));
    }

    public static Task<int> Locate(Ctx c)
    {
        var oldFolder = c.Arg(0, "<old-folder>");
        var newFolder = c.Arg(1, "<new-folder>");
        c.NoExtra(2);
        if (!Directory.Exists(newFolder)) throw new NotFoundException("folder " + newFolder);
        var n = c.Svc<IClipService>().LocateFolder(oldFolder, Path.GetFullPath(newFolder));
        return Task.FromResult(c.Emit(new { Relinked = n }, w => w.WriteLine($"relinked {n} clip(s)")));
    }

    public static Task<int> Remove(Ctx c)
    {
        var items = Targets.Items(c, 0);
        var clips = Targets.ClipItemsOnly(c, items, "remove");
        c.Svc<IClipService>().Remove(clips);
        return Task.FromResult(c.Emit(new { Removed = clips.Count },
            w => w.WriteLine($"removed {clips.Count} clip(s) from the catalog (files untouched)")));
    }

    public static Task<int> Export(Ctx c)
    {
        var path = c.Arg(0, "<file.json>");
        c.NoExtra(1);
        if (File.Exists(path) && !c.Args.Flag("yes")) throw new UsageException($"{path} exists: add --yes to overwrite");
        c.Svc<IExportService>().ExportJson(Path.GetFullPath(path), overwrite: c.Args.Flag("yes"));
        return Task.FromResult(c.Emit(new { Path = Path.GetFullPath(path) }, w => w.WriteLine("exported " + Path.GetFullPath(path))));
    }
}

public static class BrowseCmds
{
    public static Task<int> Folders(Ctx c)
    {
        c.NoExtra(0);
        var tree = c.Svc<INavigationService>().FolderTree();
        return Task.FromResult(c.Emit(tree, w => PrintFolder(w, tree, 0)));
    }

    static void PrintFolder(TextWriter w, FolderNode n, int depth)
    {
        w.WriteLine($"{new string(' ', depth * 2)}{n.Name}  ({n.Count})  {n.Path}");
        foreach (var ch in n.Children) PrintFolder(w, ch, depth + 1);
    }

    public static Task<int> Dates(Ctx c)
    {
        c.NoExtra(0);
        var tree = c.Svc<INavigationService>().DateTree();
        return Task.FromResult(c.Emit(tree, w => { foreach (var n in tree) PrintDate(w, n, 0); }));
    }

    static void PrintDate(TextWriter w, DateNode n, int depth)
    {
        var label = n.Day is { } d ? $"{n.Year}-{n.Month:00}-{d:00}" : n.Month is { } m ? $"{n.Year}-{m:00}" : $"{n.Year}";
        w.WriteLine($"{new string(' ', depth * 2)}{label}  ({n.Count})");
        foreach (var ch in n.Children) PrintDate(w, ch, depth + 1);
    }

    public static Task<int> Timeline(Ctx c)
    {
        c.NoExtra(0);
        var days = c.Svc<INavigationService>().Timeline();
        return Task.FromResult(c.Emit(days, w => { foreach (var d in days) w.WriteLine($"{d.Day:yyyy-MM-dd}  {d.Count}"); }));
    }

    static ItemQuery BuildQuery(Ctx c, string? text)
    {
        var (scope, filter) = Targets.Selector(c.Args);
        if (text is not null) filter = filter with { Text = text };
        var sort = c.Args.Get("sort") is { } s ? Filters.Parse<SortField>(s.Replace("-", ""), "sort") : SortField.CapturedAt;
        return new ItemQuery
        {
            Scope = scope,
            Filter = filter,
            Sort = new SortOrder(sort, c.Args.Flag("desc")),
            Offset = c.Args.GetInt("offset") ?? 0,
            Count = c.Args.GetInt("count") ?? 200,
        };
    }

    static int Print(Ctx c, QueryPage page)
        => c.Emit(page, w =>
        {
            foreach (var i in page.Items) w.WriteLine(Line(i));
            w.WriteLine($"{page.Items.Count} of {page.TotalCount}");
        });

    public static Task<int> List(Ctx c)
    {
        c.NoExtra(0);
        return Task.FromResult(Print(c, c.Svc<ISearchService>().Query(BuildQuery(c, null))));
    }

    public static Task<int> Search(Ctx c)
    {
        var text = string.Join(' ', c.Rest);
        if (text.Length == 0) throw new UsageException("missing <text>");
        return Task.FromResult(Print(c, c.Svc<ISearchService>().Query(BuildQuery(c, text))));
    }

    public static string Line(ItemSummary i)
    {
        var rating = new string('*', i.Rating).PadRight(5, '.');
        var flag = i.Flag switch { Flag.Pick => "P", Flag.Reject => "X", _ => "-" };
        var label = i.Label == ColorLabel.None ? "-" : i.Label.ToString();
        var span = i.Kind == ItemKind.Moment
            ? $"{TimeText.Format(i.Start)}-{TimeText.Format(i.End ?? i.Start)}" : TimeText.Format(i.Duration);
        var status = i.Status == ClipStatus.Ok ? "" : $" [{i.Status}]";
        return $"{i.Id.Value,7} {(i.Kind == ItemKind.Moment ? "moment" : "clip  ")} {rating} {flag} {label,-7} " +
               $"{i.Captured.Local:yyyy-MM-dd HH:mm} {span,9}  {(string.IsNullOrEmpty(i.Title) ? i.FileName : i.Title)}{status}";
    }

    public static Task<int> Show(Ctx c)
    {
        var ids = Targets.ParseIds(c.Rest);
        if (ids.Count == 0) throw new UsageException("missing <item-id>");
        var records = c.Svc<IOrganizeService>().GetItems(ids);
        var missing = ids.Where(i => records.All(r => r.Id != i)).ToList();
        if (missing.Count > 0) throw new NotFoundException("item id(s) " + string.Join(", ", missing));
        if (ids.Count > 1)    // several: just the records (the metadata panel's view)
            return Task.FromResult(c.Emit(records, w =>
            {
                foreach (var r in records)
                    w.WriteLine($"{r.Id.Value,7} {r.Kind,-6} rating {r.Rating} flag {r.Flag} label {r.Label} keywords {r.Keywords.Count}  {r.Title}");
            }));
        var item = records[0];
        var clip = c.Svc<IClipService>().Get(item.ClipId);
        var moment = item.MomentId is { } m ? c.Svc<IMomentService>().Get(m) : null;
        var moments = item.Kind == ItemKind.Clip ? c.Svc<IMomentService>().MomentsOf(item.ClipId) : [];
        var byId = c.Store.AllKeywords().ToDictionary(k => k.Id);
        string PathOf(KeywordId k)
        {
            var parts = new List<string>();
            for (KeywordId? cur = k; cur is { } x && byId.TryGetValue(x, out var kw); cur = kw.ParentId) parts.Insert(0, kw.Name);
            return string.Join(">", parts);
        }
        var keywords = item.Keywords.Select(PathOf).ToList();
        return Task.FromResult(c.Emit(new { Item = item, Clip = clip, Moment = moment, Moments = moments, KeywordPaths = keywords }, w =>
        {
            w.WriteLine($"item {item.Id} ({item.Kind})  rating {item.Rating}  flag {item.Flag}  label {item.Label}");
            if (!string.IsNullOrEmpty(item.Title)) w.WriteLine("title    " + item.Title);
            if (!string.IsNullOrEmpty(item.Caption)) w.WriteLine("caption  " + item.Caption);
            if (keywords.Count > 0) w.WriteLine("keywords " + string.Join("; ", keywords));
            if (moment is not null) w.WriteLine($"moment   {TimeText.Format(moment.Start)} - {TimeText.Format(moment.End)}{(moment.OutOfRange ? "  (out of range)" : "")}");
            if (clip is not null)
            {
                w.WriteLine($"clip {clip.Id}  {clip.Path}  [{clip.Status}]");
                w.WriteLine($"         {clip.Captured.Local:yyyy-MM-dd HH:mm:ss} ({clip.Captured.Source}{(clip.Captured.Assumed ? ", assumed" : "")})  " +
                            $"{TimeText.Format(clip.Duration)}  {clip.Width}x{clip.Height}  {clip.Fps:0.##} fps  {clip.Codec}");
            }
        }));
    }
}
