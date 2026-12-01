using System.Text.Json;
using System.Text.Json.Serialization;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

/// <summary>CAT-F-006, CAT-F-008, META-F-003/005, BRW-F-005.</summary>
public sealed class ClipService(CatalogService catalog, ICatalogEvents events, IFileSystem fs)
    : CatalogServiceBase(catalog, events), IClipService
{
    public Task<FileCheckReport> CheckFilesAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var clips = Read(s => s.AllClips().ToList());
        var byStatus = new Dictionary<ClipStatus, List<ClipId>>
        {
            [ClipStatus.Ok] = [], [ClipStatus.Missing] = [], [ClipStatus.Offline] = [], [ClipStatus.Changed] = [],
        };
        foreach (var c in clips)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (CurrentPath(c) is not { } path) { byStatus[ClipStatus.Offline].Add(c.Id); continue; }
            var f = fs.GetFile(path);
            if (f is null) byStatus[ClipStatus.Missing].Add(c.Id);
            // Changed: recorded as such (a re-import re-probes it and keeps every record, CAT-F-009).
            else if (c.Status == ClipStatus.Changed || !f.Matches(c.FileSize, c.FileModifiedUtc)) byStatus[ClipStatus.Changed].Add(c.Id);
            else byStatus[ClipStatus.Ok].Add(c.Id);
        }
        Write(ChangeKind.Clips, null, s =>
        {
            foreach (var (status, ids) in byStatus)
                if (ids.Count > 0) s.SetStatus(ids, status);
        });
        return new FileCheckReport(byStatus[ClipStatus.Ok].Count, byStatus[ClipStatus.Missing].Count,
                                   byStatus[ClipStatus.Offline].Count, byStatus[ClipStatus.Changed].Count);
    }, cancellationToken);

    /// <summary>The clip's path on its volume's current root, or null if the volume isn't mounted.</summary>
    private string? CurrentPath(Clip c)
    {
        var root = fs.VolumeRoot(c.Location.VolumeId);
        if (root is null) return null;
        var oldRoot = Path.GetPathRoot(c.Path) ?? "";
        return Path.Combine(root, c.Path[oldRoot.Length..]);
    }

    public int LocateFolder(string oldFolder, string newFolder)
    {
        var from = oldFolder.TrimEnd('\\', '/');
        var to = newFolder.TrimEnd('\\', '/');
        var clips = Read(s => s.AllClips().Where(c => c.Folder.Equals(from, StringComparison.OrdinalIgnoreCase) ||
                                                      c.Folder.StartsWith(from + "\\", StringComparison.OrdinalIgnoreCase)).ToList());
        var moved = new List<(ClipId Id, FileLocation Loc, string Folder, ItemId Item)>();
        foreach (var c in clips)
        {
            var newPath = to + c.Path[from.Length..];
            if (fs.FileExists(newPath)) moved.Add((c.Id, fs.Locate(newPath), Path.GetDirectoryName(newPath)!, c.ItemId));
        }
        Write(ChangeKind.Clips, [.. moved.Select(m => m.Item)], s =>
        {
            foreach (var m in moved) s.Relink(m.Id, m.Loc, m.Folder);
        });
        return moved.Count;
    }

    public void Remove(IReadOnlyCollection<ClipId> clips)
        => Write(ChangeKind.Clips | ChangeKind.Items | ChangeKind.Moments | ChangeKind.Trips | ChangeKind.Collections, null,
                 s => s.RemoveClips(clips));

    public void SetCaptureTime(ClipId clip, DateTime local, int? offsetMinutes)
        => Write(ChangeKind.Clips, null, s =>
        {
            if (s.GetClip(clip) is null) throw new KeyNotFoundException($"clip {clip}");
            s.SetCaptureTime([clip], _ => CaptureTime.FromLocal(local, offsetMinutes, CaptureSource.User));
        });

    public void ShiftCaptureTime(IReadOnlyCollection<ClipId> clips, TimeSpan delta)
        => Write(ChangeKind.Clips, null, s =>
            s.SetCaptureTime(clips, c => CaptureTime.FromLocal(c.Captured.Local + delta, c.Captured.OffsetMinutes, CaptureSource.User)));

    public Task SetPosterAsync(ClipId clip, TimeSpan? at)
    {
        var c = Read(s => s.GetClip(clip)) ?? throw new KeyNotFoundException($"clip {clip}");
        if (at is { } t && (t < TimeSpan.Zero || t > c.Duration)) throw new ArgumentException("the poster time is outside the clip");
        Write(ChangeKind.Clips | ChangeKind.Previews, [c.ItemId], s => s.SetPosterTime(clip, at));
        Catalog.PreviewQueue?.Enqueue(new PreviewRequest(clip, c.Path, c.Duration, at));
        Catalog.PreviewQueue?.Prioritize([clip]);
        return Task.CompletedTask;
    }

    public Clip? Get(ClipId clip) => Read(s => s.GetClip(clip));

    public Clip? ClipOfItem(ItemId item) => Read(s => s.GetItem(item) is { } i ? s.GetClip(i.ClipId) : null);
}

/// <summary>ORG-F-001..005.</summary>
public sealed class OrganizeService(CatalogService catalog, ICatalogEvents events) : CatalogServiceBase(catalog, events), IOrganizeService
{
    public void SetRating(IReadOnlyCollection<ItemId> items, int rating)
    {
        if (rating is < 0 or > ItemRecord.MaxRating) throw new ArgumentException("rating is 0-5", nameof(rating));
        Write(ChangeKind.Items, items, s => s.SetRating(items, rating));
    }

    public void SetFlag(IReadOnlyCollection<ItemId> items, Flag flag) => Write(ChangeKind.Items, items, s => s.SetFlag(items, flag));
    public void SetLabel(IReadOnlyCollection<ItemId> items, ColorLabel label) => Write(ChangeKind.Items, items, s => s.SetLabel(items, label));
    public void SetTitle(IReadOnlyCollection<ItemId> items, string? title) => Write(ChangeKind.Items, items, s => s.SetTitle(items, title));
    public void SetCaption(IReadOnlyCollection<ItemId> items, string? caption) => Write(ChangeKind.Items, items, s => s.SetCaption(items, caption));

    public KeywordId AddKeyword(IReadOnlyCollection<ItemId> items, string keywordPath)
        => Write(ChangeKind.Keywords, items, s =>
        {
            var leaf = EnsurePath(s, keywordPath);
            s.AddKeyword(items, leaf, KeywordSource.User);
            return leaf;
        });

    public void AddKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword)
        => Write(ChangeKind.Keywords, items, s => s.AddKeyword(items, keyword, KeywordSource.User));

    public void RemoveKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword)
        => Write(ChangeKind.Keywords, items, s => s.RemoveKeyword(items, keyword, KeywordSource.User));

    /// <summary>Creates the missing levels of "A > B > C" and returns C.</summary>
    internal static KeywordId EnsurePath(ICatalogStore s, string keywordPath)
    {
        var names = Keyword.ParsePath(keywordPath);
        if (names.Count == 0) throw new ArgumentException("a keyword needs a name", nameof(keywordPath));
        KeywordId? parent = null;
        foreach (var n in names) parent = s.GetOrCreateKeyword(parent, n);
        return parent!.Value;
    }

    public IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> items) => Read(s => s.GetItems(items));

    public IReadOnlyList<KeywordInfo> KeywordsOf(IReadOnlyCollection<ItemId> items) => Read(s =>
    {
        var counts = s.KeywordCounts(items);
        var all = s.AllKeywords().ToDictionary(k => k.Id);
        return (IReadOnlyList<KeywordInfo>)counts.Where(kv => all.ContainsKey(kv.Key))
            .Select(kv => new KeywordInfo(kv.Key, all[kv.Key].Name, PathOf(kv.Key, all), kv.Value))
            .OrderBy(k => k.FullPath, StringComparer.OrdinalIgnoreCase).ToList();
    });

    internal static string PathOf(KeywordId id, IReadOnlyDictionary<KeywordId, Keyword> all)
    {
        var parts = new List<string>();
        for (KeywordId? cur = id; cur is { } c && all.TryGetValue(c, out var k); cur = k.ParentId) parts.Add(k.Name);
        parts.Reverse();
        return string.Join(" > ", parts);
    }

    public IReadOnlyList<KeywordNode> KeywordTree() => Read(s =>
    {
        var all = s.AllKeywords();
        var counts = s.KeywordCounts(s.QueryIds(Scope.Everything, ItemFilter.None));
        var byParent = all.ToLookup(k => k.ParentId);
        List<KeywordNode> Build(KeywordId? parent, string prefix)
            => [.. byParent[parent].Select(k =>
            {
                var full = prefix.Length == 0 ? k.Name : prefix + " > " + k.Name;
                return new KeywordNode(k.Id, k.Name, full, counts.GetValueOrDefault(k.Id), Build(k.Id, full));
            })];
        return Build(null, "");
    });

    public KeywordId? FindKeyword(string keywordPath) => Read(s =>
    {
        KeywordId? parent = null;
        foreach (var n in Keyword.ParsePath(keywordPath))
        {
            var next = s.AllKeywords().FirstOrDefault(k => k.ParentId == parent && k.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (next is null) return null;
            parent = next.Id;
        }
        return parent;
    });

    public void RenameKeyword(KeywordId keyword, string name) => Write(ChangeKind.Keywords, null, s => s.RenameKeyword(keyword, name));
    public void DeleteKeyword(KeywordId keyword) => Write(ChangeKind.Keywords, null, s => s.DeleteKeyword(keyword));

    public IReadOnlyList<KeywordInfo> Suggest(IReadOnlyCollection<ItemId> items, int count = 10) => Read(s =>
    {
        var selected = s.GetItems(items);
        if (selected.Count == 0) return (IReadOnlyList<KeywordInfo>)[];
        // Keywords every selected item already has aren't suggested.
        var everywhere = selected.Select(i => i.Keywords.ToHashSet()).Aggregate((a, b) => { a.IntersectWith(b); return a; });
        // Neighbours: items in the same trips and folders as the selection.
        var neighbours = new HashSet<ItemId>();
        foreach (var clip in s.GetClips([.. selected.Select(i => i.ClipId).Distinct()]))
        {
            if (s.TripOfClip(clip.Id) is { } trip) neighbours.UnionWith(s.QueryIds(new Scope.Trip(trip), ItemFilter.None));
            neighbours.UnionWith(s.QueryIds(new Scope.Folder(clip.Folder, IncludeSubfolders: false), ItemFilter.None));
        }
        neighbours.ExceptWith(items);
        var ranked = s.KeywordCounts(neighbours).OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key.Value).Select(kv => (kv.Key, kv.Value));
        var recent = s.RecentKeywords(10).Select(k => (k, 0));
        var all = s.AllKeywords().ToDictionary(k => k.Id);
        string FullPath(KeywordId id)
        {
            var parts = new List<string>();
            for (KeywordId? cur = id; cur is { } c && all.TryGetValue(c, out var k); cur = k.ParentId) parts.Add(k.Name);
            parts.Reverse();
            return string.Join(" > ", parts);
        }
        return (IReadOnlyList<KeywordInfo>)ranked.Concat(recent)
            .Where(x => !everywhere.Contains(x.Item1) && all.ContainsKey(x.Item1))
            .DistinctBy(x => x.Item1)
            .Take(count)
            .Select(x => new KeywordInfo(x.Item1, all[x.Item1].Name, FullPath(x.Item1), x.Item2))
            .ToList();
    });
}

/// <summary>MOM-F-001..005 (SDD 4.12).</summary>
public sealed class MomentService(CatalogService catalog, ICatalogEvents events) : CatalogServiceBase(catalog, events), IMomentService
{
    public MomentId Add(ClipId clip, TimeSpan start, TimeSpan end) => Write(ChangeKind.Moments, null, s =>
    {
        var c = s.GetClip(clip) ?? throw new KeyNotFoundException($"clip {clip}");
        if (Moment.Validate(start, end, c.Duration) is { } why) throw new ArgumentException(why);
        var m = s.AddMoment(clip, start, end);
        Catalog.PreviewQueue?.Enqueue(new PreviewRequest(clip, c.Path, c.Duration, c.PosterTime, m, start));
        return m;
    });

    public void Edit(MomentId moment, TimeSpan start, TimeSpan end) => Write(ChangeKind.Moments, null, s =>
    {
        var m = s.GetMoment(moment) ?? throw new KeyNotFoundException($"moment {moment}");
        var c = s.GetClip(m.ClipId)!;
        if (Moment.Validate(start, end, c.Duration) is { } why) throw new ArgumentException(why);
        s.UpdateMoment(moment, start, end);
        if (start != m.Start) Catalog.PreviewQueue?.Enqueue(new PreviewRequest(c.Id, c.Path, c.Duration, c.PosterTime, moment, start));
    });

    public void Delete(MomentId moment) => Write(ChangeKind.Moments | ChangeKind.Collections, null, s =>
    {
        if (s.GetMoment(moment) is null) throw new KeyNotFoundException($"moment {moment}");
        s.DeleteMoment(moment);
    });

    public IReadOnlyList<Moment> MomentsOf(ClipId clip) => Read(s => s.MomentsOf(clip));
    public Moment? Get(MomentId moment) => Read(s => s.GetMoment(moment));
}

/// <summary>COL-F-002..004.</summary>
public sealed class CollectionService(CatalogService catalog, ICatalogEvents events) : CatalogServiceBase(catalog, events), ICollectionService
{
    public static JsonSerializerOptions RuleJson => SmartRuleJson.Options;

    public CollectionId Create(string name) => Write(ChangeKind.Collections, null, s => s.AddCollection(name, CollectionKind.Manual, null));

    public CollectionId CreateSmart(string name, SmartRule rule)
    {
        RuleValidator.Validate(rule);
        return Write(ChangeKind.Collections, null, s => s.AddCollection(name, CollectionKind.Smart, rule));
    }

    public void Rename(CollectionId collection, string name) => Write(ChangeKind.Collections, null, s =>
    {
        var c = s.GetCollection(collection) ?? throw new KeyNotFoundException($"collection {collection}");
        s.UpdateCollection(collection, name, c.Rule);
    });

    public void SetRule(CollectionId collection, SmartRule rule)
    {
        RuleValidator.Validate(rule);
        Write(ChangeKind.Collections, null, s =>
        {
            var c = s.GetCollection(collection) ?? throw new KeyNotFoundException($"collection {collection}");
            if (c.Kind != CollectionKind.Smart) throw new InvalidOperationException("not a smart collection");
            s.UpdateCollection(collection, c.Name, rule);
        });
    }

    public void Delete(CollectionId collection) => Write(ChangeKind.Collections, null, s => s.DeleteCollection(collection));
    public void Add(CollectionId collection, IReadOnlyCollection<ItemId> items) => Write(ChangeKind.Collections, items, s => s.AddToCollection(collection, items));
    public void Remove(CollectionId collection, IReadOnlyCollection<ItemId> items) => Write(ChangeKind.Collections, items, s => s.RemoveFromCollection(collection, items));
    public IReadOnlyList<CollectionSummary> List() => Read(s => s.Collections());
    public Collection? Get(CollectionId collection) => Read(s => s.GetCollection(collection));

    public SmartRule ParseRule(string json) => SmartRuleJson.Parse(json);

    public string FormatRule(SmartRule rule) => SmartRuleJson.Serialize(rule);
}

/// <summary>Checks a rule's fields, operators and values before it's stored (the store compiles the same cases).</summary>
public static class RuleValidator
{
    public static void Validate(SmartRule rule)
    {
        switch (rule)
        {
            case RuleGroup g:
                if (g.Rules is null) throw new ArgumentException("a group needs Rules");
                if (!Enum.IsDefined(g.Match)) throw new ArgumentException("Match must be All or Any");
                foreach (var r in g.Rules)
                {
                    if (r is null) throw new ArgumentException("a group can't contain a null rule");
                    Validate(r);
                }
                return;
            case RuleCondition c:
                Check(c);
                return;
            default:
                throw new ArgumentException("unknown rule node");
        }
    }

    private static void Check(RuleCondition c)
    {
        if (!Enum.IsDefined(c.Field)) throw new ArgumentException("unknown Field");
        if (!Enum.IsDefined(c.Op)) throw new ArgumentException("unknown Op");
        bool needsValue = c.Op is not (RuleOp.IsSet or RuleOp.IsNotSet);
        if (needsValue && string.IsNullOrWhiteSpace(c.Value)) throw new ArgumentException($"{c.Field} {c.Op} needs a value");
        if (c.Op == RuleOp.Between && string.IsNullOrWhiteSpace(c.Value2)) throw new ArgumentException($"{c.Field} Between needs Value2");
        var ops = c.Field switch
        {
            RuleField.Rating or RuleField.Duration => [RuleOp.Equals, RuleOp.NotEquals, RuleOp.AtLeast, RuleOp.AtMost, RuleOp.Between],
            RuleField.Flag or RuleField.Kind => [RuleOp.Equals, RuleOp.NotEquals],
            RuleField.Label => [RuleOp.Equals, RuleOp.NotEquals, RuleOp.IsSet, RuleOp.IsNotSet],
            RuleField.Keyword or RuleField.Camera => [RuleOp.Equals, RuleOp.Contains, RuleOp.NotEquals, RuleOp.IsSet, RuleOp.IsNotSet],
            RuleField.CapturedDate => [RuleOp.Equals, RuleOp.AtLeast, RuleOp.AtMost, RuleOp.Between],
            RuleField.Trip => [RuleOp.Equals, RuleOp.NotEquals, RuleOp.IsSet, RuleOp.IsNotSet],
            RuleField.Folder => [RuleOp.Equals, RuleOp.NotEquals, RuleOp.Contains],
            RuleField.Text => [RuleOp.Contains, RuleOp.Equals, RuleOp.NotEquals],
            _ => Array.Empty<RuleOp>(),
        };
        if (!ops.Contains(c.Op)) throw new ArgumentException($"{c.Op} doesn't apply to {c.Field}");
        if (!needsValue) return;
        var v = c.Value!;
        var ok = c.Field switch
        {
            RuleField.Rating => int.TryParse(v, out var r) && r is >= 0 and <= 5,
            RuleField.Duration => double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) && d >= 0,
            RuleField.Flag => Enum.TryParse<Flag>(v, true, out _),
            RuleField.Label => Enum.TryParse<ColorLabel>(v, true, out _),
            RuleField.Kind => Enum.TryParse<ItemKind>(v, true, out _),
            RuleField.Keyword or RuleField.Trip => long.TryParse(v, out _),
            RuleField.CapturedDate => DateOnly.TryParseExact(v, "yyyy-MM-dd", out _) &&
                                      (c.Op != RuleOp.Between || DateOnly.TryParseExact(c.Value2, "yyyy-MM-dd", out _)),
            _ => true,
        };
        if (!ok) throw new ArgumentException($"{c.Field}: \"{v}\" isn't a valid value");
    }
}

/// <summary>BRW-F-007, FIND-F-001..003 and COL-F-001, DATE-F-001/002.</summary>
public sealed class SearchService(CatalogService catalog, ICatalogEvents events)
    : CatalogServiceBase(catalog, events), ISearchService, INavigationService
{
    public QueryPage Query(ItemQuery query) => Read(s => s.Query(query));
    public IReadOnlyList<ItemId> Ids(Scope scope, ItemFilter filter) => Read(s => s.QueryIds(scope, filter));

    public int CountMatches(SmartRule rule)
    {
        RuleValidator.Validate(rule);
        return Read(s => s.CountRule(rule));
    }
    public FolderNode FolderTree() => Read(s => s.FolderTree());
    public IReadOnlyList<DateNode> DateTree() => Read(s => s.DateTree());
    public IReadOnlyList<DayCount> Timeline() => Read(s => s.Timeline());
}

/// <summary>The current selection (SDD 4.12). Pure state, no catalog access.</summary>
public sealed class SelectionService : ISelectionService
{
    public IReadOnlyList<ItemId> Items { get; private set; } = [];
    public ItemId? Primary { get; private set; }
    public event Action? Changed;

    public void Set(IReadOnlyList<ItemId> items, ItemId? primary = null)
    {
        Items = [.. items.Distinct()];
        Primary = primary is { } p && Items.Contains(p) ? p : Items.Count > 0 ? Items[0] : null;
        Changed?.Invoke();
    }

    public void Clear() => Set([]);
}
