#if DEBUG
// DEV ONLY (Bobby): fake Core services over generated clips, so the shell can run and be screenshotted before Bill's
// real implementations exist. Not registered in a normal start; run with --fake [clips]. Delete when Core lands.
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Reelkeeper.Core.Services;

namespace Reelkeeper.App.Dev;

public sealed class FakeCatalog : ICatalogService, ISearchService, INavigationService, ITripService, ICollectionService,
                                  IImportService, IOrganizeService, ICatalogEvents, IPreviewStore, IClipService
{
    private sealed class Row
    {
        public long Id; public string Name = ""; public string Folder = ""; public DateTime At; public int Secs;
        public int Rating; public Flag Flag; public ColorLabel Label; public int Trip; public bool Moment;
    }

    private readonly List<Row> _rows = new();
    private static readonly string[] Folders = { "Borrego 2024", "Kauai 2023", "Home", "Yosemite 2022" };
    private static readonly (string Name, DateTime Start, DateTime End)[] TripDefs =
    {
        ("Borrego Springs", new DateTime(2024, 3, 8), new DateTime(2024, 3, 17)), ("Kauai", new DateTime(2023, 7, 2), new DateTime(2023, 7, 16)),
        ("Yosemite", new DateTime(2022, 9, 20), new DateTime(2022, 9, 25)),
    };
    private CatalogInfo? _info;

    public FakeCatalog(int clips, bool open)
    {
        var rnd = new Random(7);
        var t0 = new DateTime(2022, 1, 1);
        for (var i = 1; i <= clips; i++)
        {
            var at = t0.AddMinutes(rnd.Next(0, 60 * 24 * 365 * 3));
            var trip = Array.FindIndex(TripDefs, t => at >= t.Start && at <= t.End.AddDays(1)) + 1;
            _rows.Add(new Row
            {
                Id = i, Name = $"VID_{at:yyyyMMdd_HHmmss}.mp4", Folder = Folders[rnd.Next(Folders.Length)], At = at, Secs = rnd.Next(4, 900),
                Rating = rnd.Next(10) == 0 ? rnd.Next(1, 6) : 0, Flag = rnd.Next(25) == 0 ? Flag.Pick : rnd.Next(60) == 0 ? Flag.Reject : Flag.None,
                Label = rnd.Next(30) == 0 ? (ColorLabel)rnd.Next(1, 6) : ColorLabel.None, Trip = trip, Moment = rnd.Next(40) == 0,
            });
        }
        if (open) _info = new CatalogInfo(@"C:\Videos\Demo catalog", @"C:\Videos\Demo catalog\catalog.reelkeeper", @"C:\Videos\Demo catalog\previews", 1, false);
    }

    // ----- ICatalogService -----
    public ICatalogStore? Current => null;
    public IPreviewStore? Previews => this;
    public IPreviewQueue? PreviewQueue => null;
    public CatalogInfo? Info => _info;
    public IReadOnlyList<string> Recent { get; } = new[] { @"C:\Videos\Demo catalog" };
    public event Action<CatalogInfo?>? CurrentChanged;
    public string? Create(string folder) { Open(folder); return null; }
    public CatalogInfo Open(string folderOrFile, bool readOnlyIfLocked = true)
    {
        _info = new CatalogInfo(folderOrFile, Path.Combine(folderOrFile, "catalog.reelkeeper"), Path.Combine(folderOrFile, "previews"), 1, false);
        CurrentChanged?.Invoke(_info); Raise(CatalogChange.Of(ChangeKind.Catalog)); return _info;
    }
    public void Close() { _info = null; CurrentChanged?.Invoke(null); }
    public string Backup() => "backup";

    // ----- ICatalogEvents -----
    public event Action<CatalogChange>? Changed;
    public void Raise(CatalogChange change) => Changed?.Invoke(change);

    // ----- ISearchService -----
    private IEnumerable<Row> Filter(Scope scope, ItemFilter f)
    {
        IEnumerable<Row> q = _rows;
        q = scope switch
        {
            Scope.Folder s => q.Where(r => r.Folder == s.Path || s.Path == ""), Scope.Trip s => q.Where(r => r.Trip == (int)s.Id.Value),
            Scope.Date s => q.Where(r => r.At.Year == s.Year && (s.Month is null || r.At.Month == s.Month) && (s.Day is null || r.At.Day == s.Day)),
            Scope.Collection => q.Where(r => r.Rating >= 4), _ => q,
        };
        if (!string.IsNullOrWhiteSpace(f.Text)) q = q.Where(r => r.Name.Contains(f.Text, StringComparison.OrdinalIgnoreCase));
        if (f.MinRating is > 0) q = q.Where(r => r.Rating >= f.MinRating);
        if (f.Flags is { Count: > 0 }) q = q.Where(r => f.Flags.Contains(r.Flag));
        if (f.Labels is { Count: > 0 }) q = q.Where(r => f.Labels.Contains(r.Label));
        if (f.From is { } a) q = q.Where(r => DateOnly.FromDateTime(r.At) >= a);
        if (f.To is { } b) q = q.Where(r => DateOnly.FromDateTime(r.At) <= b);
        if (f.Trip is { } t) q = q.Where(r => r.Trip == (int)t.Value);
        return q;
    }

    public QueryPage Query(ItemQuery query)
    {
        var rows = Filter(query.Scope, query.Filter);
        Func<Row, IComparable> key = query.Sort.Field switch
        {
            SortField.Name => r => r.Name, SortField.Duration => r => r.Secs, SortField.Rating => r => r.Rating, SortField.ImportedAt => r => r.Id, _ => r => r.At,
        };
        var ordered = (query.Sort.Descending ? rows.OrderByDescending(key) : rows.OrderBy(key)).ThenBy(r => r.Id).ToList();
        var page = ordered.Skip(query.Offset).Take(query.Count).Select(ToSummary).ToList();
        return new QueryPage(page, ordered.Count);
    }

    public IReadOnlyList<ItemId> Ids(Scope scope, ItemFilter filter) => Filter(scope, filter).Select(r => new ItemId(r.Id)).ToList();
    public int CountMatches(SmartRule rule) => 42;

    private static ItemSummary ToSummary(Row r) => new()
    {
        Id = new ItemId(r.Id), Kind = r.Moment ? ItemKind.Moment : ItemKind.Clip, ClipId = new ClipId(r.Id), MomentId = r.Moment ? new MomentId(r.Id) : null,
        Path = Path.Combine(@"D:\Video", r.Folder, r.Name), FileName = r.Name, Title = r.Id % 7 == 0 ? $"Clip {r.Id}" : null,
        Captured = CaptureTime.FromLocal(r.At, null, CaptureSource.FileName), Duration = TimeSpan.FromSeconds(r.Moment ? 12 : r.Secs),
        Start = r.Moment ? TimeSpan.FromSeconds(30) : TimeSpan.Zero, End = r.Moment ? TimeSpan.FromSeconds(42) : null, Width = 1920, Height = 1080,
        Rating = r.Rating, Flag = r.Flag, Label = r.Label, Status = r.Id % 997 == 0 ? ClipStatus.Missing : ClipStatus.Ok, ImportedAtUtc = r.At,
    };

    // ----- INavigationService -----
    public FolderNode FolderTree() => new("", "All", _rows.Count, Folders.Select(f => new FolderNode(f, f, _rows.Count(r => r.Folder == f), [])).ToList());
    public IReadOnlyList<DateNode> DateTree() => _rows.GroupBy(r => r.At.Year).OrderBy(y => y.Key).Select(y => new DateNode(y.Key, null, null, y.Count(),
        y.GroupBy(r => r.At.Month).OrderBy(m => m.Key).Select(m => new DateNode(y.Key, m.Key, null, m.Count(), [])).ToList())).ToList();
    public IReadOnlyList<DayCount> Timeline() => _rows.GroupBy(r => DateOnly.FromDateTime(r.At)).OrderBy(g => g.Key).Select(g => new DayCount(g.Key, g.Count())).ToList();

    // ----- ITripService -----
    public IReadOnlyList<TripSummary> List(TripStatus? status = null) => TripDefs.Select((t, i) =>
        new TripSummary(new TripId(i + 1), t.Name, i == 2 ? TripStatus.Proposed : TripStatus.Accepted, t.Start, t.End, _rows.Count(r => r.Trip == i + 1))).ToList();
    public TripProposalReport Propose() => new(0, 0, 0);
    public Trip? Get(TripId trip) => null;
    public void Accept(TripId trip) { }
    public void Rename(TripId trip, string name) { }
    public TripId Merge(IReadOnlyCollection<TripId> trips, string? name = null) => throw new NotSupportedException();
    public TripId Split(TripId trip, DateTime atLocal) => throw new NotSupportedException();
    public void Dismiss(TripId trip) { }
    public TripId Create(string name, IReadOnlyCollection<ClipId> clips) => throw new NotSupportedException();
    public void AddClips(TripId trip, IReadOnlyCollection<ClipId> clips) { }
    public void RemoveClips(TripId trip, IReadOnlyCollection<ClipId> clips) { }
    public IReadOnlyList<ClipId> CandidatesFor(TripId trip) => [];
    public KeywordId AddKeyword(TripId trip, string keywordPath) => throw new NotSupportedException();
    public void RemoveKeyword(TripId trip, KeywordId keyword) { }

    // ----- ICollectionService -----
    public const string BrokenRuleMessage = "invalid rule: unknown field \"Lens\"";
    IReadOnlyList<CollectionSummary> ICollectionService.List() => new[]
    {
        new CollectionSummary(new CollectionId(1), "Best of (4+ stars)", CollectionKind.Smart, _rows.Count(r => r.Rating >= 4)),
        new CollectionSummary(new CollectionId(2), "Old lens rule", CollectionKind.Smart, 0, BrokenRuleMessage),   // dev/UI tests: a smart collection whose rule cannot be read
    };
    CollectionId ICollectionService.Create(string name) => throw new NotSupportedException();
    public CollectionId CreateSmart(string name, SmartRule rule) => throw new NotSupportedException();
    void ICollectionService.Rename(CollectionId collection, string name) { }
    public void SetRule(CollectionId collection, SmartRule rule) { }
    public void Delete(CollectionId collection) { }
    public void Add(CollectionId collection, IReadOnlyCollection<ItemId> items) { }
    public void Remove(CollectionId collection, IReadOnlyCollection<ItemId> items) { }
    Collection? ICollectionService.Get(CollectionId collection) => collection.Value == 2
        ? new Collection { Id = collection, Name = "Old lens rule", Kind = CollectionKind.Smart, Rule = null, RuleError = BrokenRuleMessage }
        : null;
    public SmartRule ParseRule(string json) => throw new NotSupportedException();
    public string FormatRule(SmartRule rule) => "";

    // ----- IImportService (simulated) -----
    public async Task<ImportReport> ImportAsync(string folder, ImportOptions options, IProgress<ImportProgress>? progress, CancellationToken ct)
    {
        const int total = 60; var added = 0;
        try
        {
            for (var i = 1; i <= total; i++)
            {
                await Task.Delay(40, ct);
                if (i % 7 != 0) added++;
                progress?.Report(new ImportProgress(i, i < 10 ? null : total, $"{folder}\\MVI_{i:0000}.mp4", added, i / 7, 0));
            }
        }
        catch (OperationCanceledException) { return new ImportReport { Folder = folder, Added = added, Cancelled = true }; }
        Raise(CatalogChange.Of(ChangeKind.Clips));
        return new ImportReport { Folder = folder, Added = added, Unchanged = total / 7 };
    }
    public int ApplyRelinks(IReadOnlyCollection<RelinkOffer> offers) => 0;

    // ----- IOrganizeService -----
    private void Edit(IReadOnlyCollection<ItemId> items, Action<Row> a, ChangeKind k = ChangeKind.Items)
    {
        foreach (var id in items) if (id.Value >= 1 && id.Value <= _rows.Count) a(_rows[(int)id.Value - 1]);
        Raise(CatalogChange.Of(k, items));
    }
    public void SetRating(IReadOnlyCollection<ItemId> items, int rating) => Edit(items, r => r.Rating = rating);
    public void SetFlag(IReadOnlyCollection<ItemId> items, Flag flag) => Edit(items, r => r.Flag = flag);
    public void SetLabel(IReadOnlyCollection<ItemId> items, ColorLabel label) => Edit(items, r => r.Label = label);
    public void SetTitle(IReadOnlyCollection<ItemId> items, string? title) { }
    public void SetCaption(IReadOnlyCollection<ItemId> items, string? caption) { }
    public KeywordId AddKeyword(IReadOnlyCollection<ItemId> items, string keywordPath) => throw new NotSupportedException();
    public void AddKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword) { }
    public void RemoveKeyword(IReadOnlyCollection<ItemId> items, KeywordId keyword) { }
    public IReadOnlyList<KeywordNode> KeywordTree() => [];
    public IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> items) => [];
    public IReadOnlyList<KeywordInfo> KeywordsOf(IReadOnlyCollection<ItemId> items) => [];
    public KeywordId? FindKeyword(string keywordPath) => null;
    public void RenameKeyword(KeywordId keyword, string name) { }
    public void DeleteKeyword(KeywordId keyword) { }
    public IReadOnlyList<KeywordInfo> Suggest(IReadOnlyCollection<ItemId> items, int count = 10) => [];

    // ----- IClipService -----
    public Task<FileCheckReport> CheckFilesAsync(CancellationToken cancellationToken) => Task.FromResult(new FileCheckReport(_rows.Count - 21, 12, 9, 0));
    public int LocateFolder(string oldFolder, string newFolder) => 0;
    public void Remove(IReadOnlyCollection<ClipId> clips) { var ids = clips.Select(c => c.Value).ToHashSet(); _rows.RemoveAll(r => ids.Contains(r.Id)); Raise(CatalogChange.Of(ChangeKind.Clips)); }
    public void SetCaptureTime(ClipId clip, DateTime local, int? offsetMinutes) { }
    public void ShiftCaptureTime(IReadOnlyCollection<ClipId> clips, TimeSpan delta) { var ids = clips.Select(c => c.Value).ToHashSet(); foreach (var r in _rows.Where(r => ids.Contains(r.Id))) r.At += delta; Raise(CatalogChange.Of(ChangeKind.Clips)); }
    public Task SetPosterAsync(ClipId clip, TimeSpan? at) => Task.CompletedTask;
    public Clip? Get(ClipId clip) => null;
    public Clip? ClipOfItem(ItemId item) => null;

    // ----- IPreviewStore (none: the fake thumbnail source draws its own) -----
    public string? ThumbnailPath(ClipId clip) => null;
    public string? MomentThumbnailPath(MomentId moment) => null;
    public (string Path, int Frames)? SkimStrip(ClipId clip) => null;
    public event Action<ClipId>? PreviewReady { add { } remove { } }
}
#endif
