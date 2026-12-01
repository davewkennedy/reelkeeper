using System.Text.Json;
using System.Text.Json.Serialization;
using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

/// <summary>
/// XMP-F-002: one JSON document of the whole catalog's records, in an open, documented shape
/// ("reelkeeper-export" v1): clips with their item records, moments, keywords (full paths),
/// trips and collections. Times: local capture time "yyyy-MM-ddTHH:mm:ss.fff" + offset; UTC
/// times ISO 8601; durations and spans in milliseconds. Written atomically via IFileSystem
/// (a .json path only).
/// </summary>
public sealed class ExportService(CatalogService catalog, ICatalogEvents events, IFileSystem fs, IClock clock)
    : CatalogServiceBase(catalog, events), IExportService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public void ExportJson(Stream output) => JsonSerializer.Serialize(output, Build(), Json);

    public void ExportJson(string path, bool overwrite = false)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("the export is a .json file", nameof(path));
        // Never beside videos: Google Takeout and others leave VIDEO.mp4.json files there (Peggy's review).
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        if (Read(s => s.QueryIds(new Scope.Folder(dir, IncludeSubfolders: false), ItemFilter.None).Count) > 0)
            throw new InvalidOperationException($"Refused: {dir} holds catalogued videos; export somewhere else.");
        if (!overwrite && fs.FileExists(path))
            throw new IOException($"{path} already exists; confirm to replace it.");
        using var ms = new MemoryStream();
        ExportJson(ms);
        fs.WriteSidecar(path, System.Text.Encoding.UTF8.GetString(ms.ToArray()));
    }

    private object Build() => Read(s =>
    {
        var keywords = s.AllKeywords().ToDictionary(k => k.Id);
        string Kw(KeywordId k) => OrganizeService.PathOf(k, keywords);
        object Rec(ItemRecord r) => new
        {
            itemId = r.Id.Value, rating = r.Rating, flag = r.Flag, label = r.Label, title = r.Title, caption = r.Caption,
            keywords = r.Keywords.Select(Kw).ToList(),
        };
        var clips = s.AllClips().ToList();
        var items = s.GetItems([.. s.QueryIds(Scope.Everything, ItemFilter.None)]).ToDictionary(i => i.Id);
        var collections = s.Collections().Select(c => s.GetCollection(c.Id)!).ToList();
        return new
        {
            format = "reelkeeper-export",
            version = 1,
            exportedAtUtc = clock.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            catalog = s.Info.Folder,
            clips = clips.Select(c => new
            {
                clipId = c.Id.Value,
                path = c.Path,
                volumeId = c.Location.VolumeId,
                relativePath = c.Location.RelativePath,
                folder = c.Folder,
                status = c.Status,
                fileSize = c.FileSize,
                fileModifiedUtc = c.FileModifiedUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                fingerprint = c.Fingerprint,
                captured = new
                {
                    local = c.Captured.Local.ToString("yyyy-MM-ddTHH:mm:ss.fff"),
                    offsetMinutes = c.Captured.OffsetMinutes,
                    source = c.Captured.Source,
                    assumed = c.Captured.Assumed,
                },
                durationMs = (long)c.Duration.TotalMilliseconds,
                width = c.Width, height = c.Height, fps = c.Fps, codec = c.Codec,
                cameraMake = c.CameraMake, cameraModel = c.CameraModel,
                gps = c.Gps is { } g ? new { latitude = g.Latitude, longitude = g.Longitude } : null,
                posterMs = c.PosterTime is { } p ? (long?)p.TotalMilliseconds : null,
                importedAtUtc = c.ImportedAtUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                record = items.TryGetValue(c.ItemId, out var r) ? Rec(r) : null,
                moments = s.MomentsOf(c.Id).Select(m => new
                {
                    momentId = m.Id.Value,
                    startMs = (long)m.Start.TotalMilliseconds,
                    endMs = (long)m.End.TotalMilliseconds,
                    outOfRange = m.OutOfRange,
                    record = items.TryGetValue(m.ItemId, out var mr) ? Rec(mr) : null,
                }).ToList(),
            }).ToList(),
            keywords = keywords.Values.Select(k => new { keywordId = k.Id.Value, parentId = k.ParentId?.Value, name = k.Name, path = Kw(k.Id) })
                               .OrderBy(k => k.path, StringComparer.OrdinalIgnoreCase).ToList(),
            trips = s.Trips().Select(t => s.GetTrip(t.Id)!).Select(t => new
            {
                tripId = t.Id.Value, name = t.Name, status = t.Status,
                start = t.StartLocal.ToString("yyyy-MM-ddTHH:mm:ss.fff"), end = t.EndLocal.ToString("yyyy-MM-ddTHH:mm:ss.fff"),
                clipIds = t.Clips.Select(c => c.Value).ToList(),
            }).ToList(),
            collections = collections.Select(c => new
            {
                collectionId = c.Id.Value, name = c.Name, kind = c.Kind,
                rule = c.Rule is null ? (JsonElement?)null : JsonDocument.Parse(JsonSerializer.Serialize(c.Rule, CollectionService.RuleJson)).RootElement,
                itemIds = c.Kind == CollectionKind.Manual
                    ? s.QueryIds(new Scope.Collection(c.Id), ItemFilter.None).Select(i => i.Value).ToList()
                    : null,
            }).ToList(),
        };
    });
}
