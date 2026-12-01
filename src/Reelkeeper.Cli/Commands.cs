using System.Diagnostics;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.Cli;

/// <summary>The command table (SDD 4.12/4.13). Handlers live in CommandsCatalog.cs and CommandsOrganize.cs.</summary>
public static class Commands
{
    // name, usage, summary, needs catalog, writes, handler
    static Command C(string name, string usage, string summary, bool catalog, bool writes, Func<Ctx, Task<int>> run)
        => new(name, usage, summary, catalog, writes, run);

    public static readonly IReadOnlyList<Command> All =
    [
        C("catalog create", "catalog create <folder>", "create a new catalog folder", false, true, CatalogCmds.Create),
        C("catalog info", "catalog info", "show the open catalog and its counts", true, false, CatalogCmds.Info),
        C("backup", "backup", "back up the catalog (backups/<timestamp>.reelkeeper)", true, false, CatalogCmds.Backup),
        C("import", "import <folder> [--dry-run] [--no-relink] [--relink-offline] [--no-wait] [--quiet]", "add the videos in a folder (never modifies them)", true, true, CatalogCmds.Import),
        C("missing check", "missing check", "re-check every clip's file (missing/offline/changed)", true, true, CatalogCmds.MissingCheck),
        C("locate", "locate <old-folder> <new-folder>", "point clips under a moved folder to its new place", true, true, CatalogCmds.Locate),
        C("remove", "remove <items> [--yes]", "remove clips from the catalog (never from disk)", true, true, CatalogCmds.Remove),
        C("export", "export <file.json>", "export the catalog's records as JSON", true, false, CatalogCmds.Export),
        C("folders", "folders", "the folder tree with counts", true, false, BrowseCmds.Folders),
        C("dates", "dates", "the year/month/day tree with counts", true, false, BrowseCmds.Dates),
        C("timeline", "timeline", "clips per day across the catalog", true, false, BrowseCmds.Timeline),
        C("list", "list [scope] [filters] [--sort field] [--desc] [--offset N] [--count N]", "list clips and moments", true, false, BrowseCmds.List),
        C("search", "search <text> [filters]", "search the whole catalog (titles, captions, keywords, file names)", true, false, BrowseCmds.Search),
        C("show", "show <item-id>... ", "everything recorded about one item (several ids: just their records)", true, false, BrowseCmds.Show),

        C("rate", "rate <0-5> <items|selector> [--yes]", "set star ratings", true, true, OrganizeCmds.Rate),
        C("flag", "flag <pick|reject|none> <items|selector> [--yes]", "set flags", true, true, OrganizeCmds.Flag),
        C("label", "label <red|yellow|green|blue|purple|none> <items|selector> [--yes]", "set color labels", true, true, OrganizeCmds.Label),
        C("title", "title <text> <items|selector> | title --clear <items>", "set titles", true, true, OrganizeCmds.Title),
        C("caption", "caption <text> <items|selector> | caption --clear <items>", "set captions", true, true, OrganizeCmds.Caption),
        C("keyword add", "keyword add <path> <items|selector>   (path: Places>California>Borrego; --trip N tags a whole trip)", "add a keyword (created if new)", true, true, OrganizeCmds.KeywordAdd),
        C("keyword remove", "keyword remove <path> <items|selector>   (--trip N removes the trip's copies)", "remove a keyword from items", true, true, OrganizeCmds.KeywordRemove),
        C("keyword list", "keyword list [--item <ids>]", "the keyword tree with counts, or the keywords of some items (n of m)", true, false, OrganizeCmds.KeywordList),
        C("keyword rename", "keyword rename <path> <new-name>", "rename a keyword", true, true, OrganizeCmds.KeywordRename),
        C("keyword delete", "keyword delete <path>", "delete a keyword and its children everywhere", true, true, OrganizeCmds.KeywordDelete),
        C("suggest", "suggest <items> [--count N]", "suggest keywords for the items", true, false, OrganizeCmds.Suggest),

        C("moment add", "moment add <clip-item-id> --start <t> --end <t>", "mark a moment in a clip", true, true, MomentCmds.Add),
        C("moment edit", "moment edit <moment-item-id> [--start <t>] [--end <t>]", "change a moment's span", true, true, MomentCmds.Edit),
        C("moment delete", "moment delete <moment-item-id>", "delete a moment and its records", true, true, MomentCmds.Delete),
        C("date fix", "date fix <clip-item-id> --to <yyyy-MM-ddTHH:mm[:ss]> [--offset <+hh:mm>]", "correct a clip's capture time", true, true, MomentCmds.DateFix),
        C("date shift", "date shift <items|selector> --by <+1d2h30m> [--yes]", "shift capture times", true, true, MomentCmds.DateShift),
        C("poster set", "poster set <clip-item-id> (--at <t> | --default)", "choose a clip's poster frame", true, true, MomentCmds.PosterSet),

        C("trips propose", "trips propose", "propose trips from the clips' dates and places", true, true, TripCmds.Propose),
        C("trips list", "trips list [--status proposed|accepted|dismissed]", "list trips", true, false, TripCmds.List),
        C("trips show", "trips show <trip-id>", "one trip and its clips", true, false, TripCmds.Show),
        C("trips accept", "trips accept <trip-id>", "accept a proposed trip", true, true, TripCmds.Accept),
        C("trips rename", "trips rename <trip-id> <name>", "rename a trip", true, true, TripCmds.Rename),
        C("trips merge", "trips merge <trip-id> <trip-id>... [--name N]", "merge trips", true, true, TripCmds.Merge),
        C("trips split", "trips split <trip-id> --at <yyyy-MM-ddTHH:mm[:ss]>", "split a trip at a local time", true, true, TripCmds.Split),
        C("trips dismiss", "trips dismiss <trip-id>", "dismiss a trip", true, true, TripCmds.Dismiss),
        C("trips create", "trips create <name> <clip-item-ids>", "create a trip by hand", true, true, TripCmds.Create),
        C("trips add", "trips add <trip-id> <items>", "add clips to a trip", true, true, TripCmds.AddClips),
        C("trips remove", "trips remove <trip-id> <items>", "remove clips from a trip", true, true, TripCmds.RemoveClips),

        C("collection list", "collection list", "list collections", true, false, CollectionCmds.List),
        C("collection create", "collection create <name>", "create a manual collection", true, true, CollectionCmds.Create),
        C("collection smart", "collection smart <name> --rule <file.json | inline json>", "create a smart collection", true, true, CollectionCmds.Smart),
        C("collection count", "collection count --rule <file.json | inline json>", "how many items a rule matches (nothing is saved)", true, false, CollectionCmds.Count),
        C("collection add", "collection add <collection-id> <items|selector>", "add items to a collection", true, true, CollectionCmds.Add),
        C("collection remove", "collection remove <collection-id> <items|selector>", "remove items from a collection", true, true, CollectionCmds.Remove),
        C("collection show", "collection show <collection-id>", "one collection and its rule", true, false, CollectionCmds.Show),
        C("collection rule", "collection rule <collection-id> --rule <file.json | inline json>", "change a smart collection rule", true, true, CollectionCmds.SetRule),
        C("collection rename", "collection rename <collection-id> <name>", "rename a collection", true, true, CollectionCmds.Rename),
        C("collection delete", "collection delete <collection-id>", "delete a collection (not its items)", true, true, CollectionCmds.Delete),

        C("xmp write", "xmp write <items|selector> [--yes]", "write XMP sidecars next to the videos (merged, atomic)", true, true, CollectionCmds.XmpWrite),
        C("xmp read", "xmp read <items|selector> [--yes]", "read XMP sidecars into the catalog", true, true, CollectionCmds.XmpRead),
    ];

    /// <summary>The longest command name that starts the positionals (two words, else one).</summary>
    public static (Command? cmd, int used) Find(IReadOnlyList<string> pos)
    {
        if (pos.Count >= 2)
        {
            var two = pos[0] + " " + pos[1];
            var c2 = All.FirstOrDefault(c => string.Equals(c.Name, two, StringComparison.OrdinalIgnoreCase));
            if (c2 is not null) return (c2, 2);
        }
        var one = All.FirstOrDefault(c => string.Equals(c.Name, pos[0], StringComparison.OrdinalIgnoreCase));
        return one is null ? (null, 0) : (one, 1);
    }
}

public static class Help
{
    public static void Print(TextWriter w)
    {
        w.WriteLine("reelkeeper: command-line tool for the Reelkeeper video archive (same core as the app).");
        w.WriteLine();
        w.WriteLine("usage: reelkeeper <command> [arguments] [--catalog <folder>] [--json]");
        w.WriteLine();
        w.WriteLine("Every command takes --catalog <folder> (or set REELKEEPER_CATALOG) and --json.");
        w.WriteLine("With --json, stdout carries only the JSON result (UTF-8, no BOM); messages go to");
        w.WriteLine("stderr. JSON uses the Core property names; durations (TimeSpan) are integer");
        w.WriteLine("MILLISECONDS; ids are plain numbers (items: clips and moments share item ids).");
        w.WriteLine();
        w.WriteLine("Exit codes: 0 ok, 1 unexpected error, 2 usage, 3 not found, 4 partial (e.g. import errors),");
        w.WriteLine("            5 catalog locked, 130 cancelled (Ctrl+C).");
        w.WriteLine();
        w.WriteLine("Commands:");
        foreach (var c in Commands.All) w.WriteLine($"  {c.Name,-18} {c.Summary}");
        w.WriteLine();
        w.WriteLine("reelkeeper <command> --help shows one command's usage.");
        w.WriteLine("Items are addressed by item id. Selectors pick many: --trip N, --folder P,");
        w.WriteLine("--collection N, --search Q, --date yyyy[-MM[-dd]]. More than 100 items need --yes.");
        w.WriteLine("Times: 92, 1:32.5, 00:01:32.500, 1500ms. Video files are never modified.");
    }

    public static void PrintCommand(TextWriter w, Command c)
    {
        w.WriteLine("usage: reelkeeper " + c.Usage);
        w.WriteLine(c.Summary);
        if (c.NeedsCatalog) w.WriteLine("needs --catalog <folder> or REELKEEPER_CATALOG" + (c.Writes ? " (writes; exit 5 if the catalog is open elsewhere)" : " (read only)"));
    }
}
