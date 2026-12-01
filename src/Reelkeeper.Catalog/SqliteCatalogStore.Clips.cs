using Reelkeeper.Core.Abstractions;
using Reelkeeper.Core.Model;
using Microsoft.Data.Sqlite;

namespace Reelkeeper.Catalog;

// Clips, moments and item records.
public sealed partial class SqliteCatalogStore
{
    private const string ClipCols =
        "c.id, c.volume_id, c.rel_path, c.path, c.folder, c.file_size, c.file_mtime_utc, c.fingerprint, c.status, " +
        "c.captured_at, c.captured_offset, c.captured_src, c.captured_assumed, c.duration_ms, c.width, c.height, c.fps, " +
        "c.codec, c.camera_make, c.camera_model, c.lat, c.lon, c.poster_ms, c.imported_at_utc, i.id, IFNULL(c.file_captured_at, c.captured_at)";
    private const string ClipFrom = " FROM clips c JOIN items i ON i.kind = 'clip' AND i.ref_id = c.id ";

    private static Clip MapClip(SqliteDataReader r) => new()
    {
        Id = new ClipId(r.GetInt64(0)),
        Location = new FileLocation(r.GetString(1), r.GetString(2), r.GetString(3)),
        Folder = r.GetString(4),
        FileSize = r.GetInt64(5),
        FileModifiedUtc = ParseUtc(r.GetString(6)),
        Fingerprint = r.GetString(7),
        Status = ParseStatus(r.GetString(8)),
        Captured = new CaptureTime(ParseLocal(r.GetString(9)), r.IsDBNull(10) ? null : r.GetInt32(10),
                                   ParseSrc(r.GetString(11)), r.GetInt64(12) != 0),
        Duration = FromMs(r.GetInt64(13)),
        Width = r.GetInt32(14),
        Height = r.GetInt32(15),
        Fps = r.GetDouble(16),
        Codec = r.GetString(17),
        CameraMake = r.IsDBNull(18) ? null : r.GetString(18),
        CameraModel = r.IsDBNull(19) ? null : r.GetString(19),
        Gps = r.IsDBNull(20) || r.IsDBNull(21) ? null : new GeoPoint(r.GetDouble(20), r.GetDouble(21)),
        PosterTime = r.IsDBNull(22) ? null : FromMs(r.GetInt64(22)),
        ImportedAtUtc = ParseUtc(r.GetString(23)),
        ItemId = new ItemId(r.GetInt64(24)),
        FileCapturedLocal = ParseLocal(r.GetString(25)),
    };

    public ClipId AddClip(NewClip clip) => Write(() =>
    {
        var m = clip.Media;
        var id = Insert(
            "INSERT INTO clips (volume_id, rel_path, path, folder, name, file_size, file_mtime_utc, fingerprint, status, " +
            "captured_at, captured_offset, captured_src, captured_assumed, duration_ms, width, height, fps, codec, " +
            "camera_make, camera_model, lat, lon, poster_ms, imported_at_utc, file_captured_at) VALUES ($vol, $rel, $path, $folder, $name, " +
            "$size, $mtime, $fp, 'ok', $cap, $off, $src, $assumed, $dur, $w, $h, $fps, $codec, $make, $model, $lat, $lon, " +
            "NULL, $imp, $cap)",
            ("$vol", clip.Location.VolumeId), ("$rel", clip.Location.RelativePath), ("$path", clip.Location.Path),
            ("$folder", clip.Folder), ("$name", Path.GetFileName(clip.Location.Path)), ("$size", clip.FileSize),
            ("$mtime", Utc(clip.FileModifiedUtc)), ("$fp", clip.Fingerprint), ("$cap", Local(clip.Captured.Local)),
            ("$off", clip.Captured.OffsetMinutes), ("$src", Src(clip.Captured.Source)), ("$assumed", clip.Captured.Assumed ? 1 : 0),
            ("$dur", Ms(m.Duration)), ("$w", m.Width), ("$h", m.Height), ("$fps", m.Fps), ("$codec", m.Codec),
            ("$make", m.CameraMake), ("$model", m.CameraModel), ("$lat", m.Location?.Latitude), ("$lon", m.Location?.Longitude),
            ("$imp", Utc(clip.ImportedAtUtc)));
        var item = Insert("INSERT INTO items (kind, ref_id, clip_id) VALUES ('clip', $id, $id)", ("$id", id));
        RefreshSearch([item]);
        return new ClipId(id);
    });

    public Clip? GetClip(ClipId id)
        => Rows("SELECT " + ClipCols + ClipFrom + "WHERE c.id = $id", MapClip, ("$id", id.Value)).FirstOrDefault();

    public Clip? FindClip(string volumeId, string relativePath)
        => Rows("SELECT " + ClipCols + ClipFrom + "WHERE c.volume_id = $v AND c.rel_path = $r", MapClip,
                ("$v", volumeId), ("$r", relativePath)).FirstOrDefault();

    public IReadOnlyList<Clip> FindClipsByFingerprint(string fingerprint)
        => Rows("SELECT " + ClipCols + ClipFrom + "WHERE c.fingerprint = $f ORDER BY c.id", MapClip, ("$f", fingerprint));

    public IReadOnlyList<Clip> GetClips(IReadOnlyCollection<ClipId> ids)
    {
        var result = new List<Clip>();
        foreach (var chunk in ids.Select(i => i.Value).Distinct().Chunk(500))
        {
            var (sql, args) = InList(chunk);
            result.AddRange(Rows("SELECT " + ClipCols + ClipFrom + $"WHERE c.id IN ({sql})", MapClip, args));
        }
        return result;
    }

    public IEnumerable<Clip> AllClips() => Rows("SELECT " + ClipCols + ClipFrom + "ORDER BY c.id", MapClip);

    public int ClipCount() => Convert.ToInt32(Scalar("SELECT COUNT(*) FROM clips"));

    public void UpdateClipFile(ClipId id, long fileSize, DateTime fileModifiedUtc, string fingerprint, MediaInfo media) => Write(() =>
    {
        var clip = GetClip(id) ?? throw new KeyNotFoundException($"clip {id}");
        var keepUser = clip.Captured.Source == CaptureSource.User;
        var cap = keepUser || media.Captured is null ? clip.Captured : media.Captured.Value;
        var fileCap = media.Captured?.Local ?? clip.FileCapturedLocal;
        Exec("UPDATE clips SET file_size = $size, file_mtime_utc = $mtime, fingerprint = $fp, status = 'changed', " +
             "captured_at = $cap, captured_offset = $off, captured_src = $src, captured_assumed = $assumed, duration_ms = $dur, " +
             "width = $w, height = $h, fps = $fps, codec = $codec, camera_make = $make, camera_model = $model, lat = $lat, " +
             "lon = $lon, poster_ms = CASE WHEN poster_ms > $dur THEN NULL ELSE poster_ms END, file_captured_at = $fcap WHERE id = $id",
             ("$size", fileSize), ("$mtime", Utc(fileModifiedUtc)), ("$fp", fingerprint), ("$cap", Local(cap.Local)),
             ("$off", cap.OffsetMinutes), ("$src", Src(cap.Source)), ("$assumed", cap.Assumed ? 1 : 0),
             ("$dur", Ms(media.Duration)), ("$w", media.Width), ("$h", media.Height), ("$fps", media.Fps), ("$codec", media.Codec),
             ("$make", media.CameraMake), ("$model", media.CameraModel), ("$lat", media.Location?.Latitude),
             ("$lon", media.Location?.Longitude), ("$fcap", Local(fileCap)), ("$id", id.Value));
    });

    public void Relink(ClipId id, FileLocation location, string folder) => Write(() =>
    {
        if (Exec("UPDATE clips SET volume_id = $v, rel_path = $r, path = $p, folder = $f, name = $n, status = 'ok' WHERE id = $id",
                 ("$v", location.VolumeId), ("$r", location.RelativePath), ("$p", location.Path), ("$f", folder),
                 ("$n", Path.GetFileName(location.Path)), ("$id", id.Value)) == 0)
            throw new KeyNotFoundException($"clip {id}");
        RefreshSearch([ItemOfClip(id).Value]);
    });

    public void SetCaptureTime(IReadOnlyCollection<ClipId> ids, Func<Clip, CaptureTime> captured) => Write(() =>
    {
        foreach (var clip in GetClips(ids))
        {
            var c = captured(clip);
            Exec("UPDATE clips SET captured_at = $cap, captured_offset = $off, captured_src = $src, captured_assumed = $a WHERE id = $id",
                 ("$cap", Local(c.Local)), ("$off", c.OffsetMinutes), ("$src", Src(c.Source)), ("$a", c.Assumed ? 1 : 0),
                 ("$id", clip.Id.Value));
        }
    });

    public void SetPosterTime(ClipId id, TimeSpan? poster) => Write(() =>
    {
        if (Exec("UPDATE clips SET poster_ms = $p WHERE id = $id", ("$p", poster is { } p ? Ms(p) : null), ("$id", id.Value)) == 0)
            throw new KeyNotFoundException($"clip {id}");
    });

    public void SetStatus(IReadOnlyCollection<ClipId> ids, ClipStatus status)
        => ForChunks(ids.Select(i => i.Value), (sql, args) =>
               Exec($"UPDATE clips SET status = $s WHERE id IN ({sql})", [.. args, ("$s", StatusText(status))]));

    public void RemoveClips(IReadOnlyCollection<ClipId> ids)
        // ON DELETE CASCADE removes moments, items (both kinds via items.clip_id), item_keywords, trip_clips and
        // collection_items; the search rows go explicitly (FTS5 has no foreign keys).
        => ForChunks(ids.Select(i => i.Value), (sql, args) =>
        {
            Exec($"DELETE FROM search_fts WHERE rowid IN (SELECT id FROM items WHERE clip_id IN ({sql}))", args);
            Exec($"DELETE FROM clips WHERE id IN ({sql})", args);
            DeleteEmptyTrips();
        });

    private void DeleteEmptyTrips() => Exec("DELETE FROM trips WHERE id NOT IN (SELECT trip_id FROM trip_clips)");

    // ---------------------------------------------------------------- moments

    private const string MomentCols = "m.id, m.clip_id, m.start_ms, m.end_ms, m.created_at_utc, i.id, c.duration_ms";
    private const string MomentFrom = " FROM moments m JOIN items i ON i.kind = 'moment' AND i.ref_id = m.id JOIN clips c ON c.id = m.clip_id ";

    private static Moment MapMoment(SqliteDataReader r) => new()
    {
        Id = new MomentId(r.GetInt64(0)),
        ClipId = new ClipId(r.GetInt64(1)),
        Start = FromMs(r.GetInt64(2)),
        End = FromMs(r.GetInt64(3)),
        CreatedAtUtc = ParseUtc(r.GetString(4)),
        ItemId = new ItemId(r.GetInt64(5)),
        OutOfRange = r.GetInt64(3) > r.GetInt64(6),
    };

    public MomentId AddMoment(ClipId clip, TimeSpan start, TimeSpan end) => Write(() =>
    {
        if (GetClip(clip) is null) throw new KeyNotFoundException($"clip {clip}");
        var id = Insert("INSERT INTO moments (clip_id, start_ms, end_ms, created_at_utc) VALUES ($c, $s, $e, $t)",
                        ("$c", clip.Value), ("$s", Ms(start)), ("$e", Ms(end)), ("$t", NowUtc()));
        var item = Insert("INSERT INTO items (kind, ref_id, clip_id) VALUES ('moment', $id, $c)", ("$id", id), ("$c", clip.Value));
        RefreshSearch([item]);
        return new MomentId(id);
    });

    public Moment? GetMoment(MomentId id)
        => Rows("SELECT " + MomentCols + MomentFrom + "WHERE m.id = $id", MapMoment, ("$id", id.Value)).FirstOrDefault();

    public IReadOnlyList<Moment> MomentsOf(ClipId clip)
        => Rows("SELECT " + MomentCols + MomentFrom + "WHERE m.clip_id = $c ORDER BY m.start_ms, m.id", MapMoment, ("$c", clip.Value));

    public void UpdateMoment(MomentId id, TimeSpan start, TimeSpan end) => Write(() =>
    {
        if (Exec("UPDATE moments SET start_ms = $s, end_ms = $e WHERE id = $id", ("$s", Ms(start)), ("$e", Ms(end)), ("$id", id.Value)) == 0)
            throw new KeyNotFoundException($"moment {id}");
    });

    public void DeleteMoment(MomentId id) => Write(() =>
    {
        var item = Scalar("SELECT id FROM items WHERE kind = 'moment' AND ref_id = $id", ("$id", id.Value))
                   ?? throw new KeyNotFoundException($"moment {id}");
        Exec("DELETE FROM search_fts WHERE rowid = $i", ("$i", item));
        Exec("DELETE FROM items WHERE id = $i", ("$i", item));   // cascades keywords and collection entries
        Exec("DELETE FROM moments WHERE id = $id", ("$id", id.Value));
    });

    // ---------------------------------------------------------------- items

    private ItemRecord MapItem(SqliteDataReader r)
    {
        var id = r.GetInt64(0);
        var kind = r.GetString(1) == "clip" ? ItemKind.Clip : ItemKind.Moment;
        return new ItemRecord
        {
            Id = new ItemId(id),
            Kind = kind,
            ClipId = new ClipId(r.GetInt64(3)),
            MomentId = kind == ItemKind.Moment ? new MomentId(r.GetInt64(2)) : null,
            Rating = r.GetInt32(4),
            Flag = (Flag)r.GetInt32(5),
            Label = (ColorLabel)r.GetInt32(6),
            Title = r.IsDBNull(7) ? null : r.GetString(7),
            Caption = r.IsDBNull(8) ? null : r.GetString(8),
            Keywords = Rows("SELECT DISTINCT keyword_id FROM item_keywords WHERE item_id = $i ORDER BY keyword_id",
                            k => new KeywordId(k.GetInt64(0)), ("$i", id)),
        };
    }

    private const string ItemCols = "id, kind, ref_id, clip_id, rating, flag, label, title, caption";

    public ItemRecord? GetItem(ItemId id)
        => Rows($"SELECT {ItemCols} FROM items WHERE id = $id", MapItem, ("$id", id.Value)).FirstOrDefault();

    public IReadOnlyList<ItemRecord> GetItems(IReadOnlyCollection<ItemId> ids)
    {
        var result = new List<ItemRecord>();
        foreach (var chunk in ids.Select(i => i.Value).Distinct().Chunk(500))
        {
            var (sql, args) = InList(chunk);
            result.AddRange(Rows($"SELECT {ItemCols} FROM items WHERE id IN ({sql}) ORDER BY id", MapItem, args));
        }
        return result;
    }

    public ItemId ItemOfClip(ClipId clip)
        => new(Convert.ToInt64(Scalar("SELECT id FROM items WHERE kind = 'clip' AND ref_id = $c", ("$c", clip.Value))
                               ?? throw new KeyNotFoundException($"clip {clip}")));

    public ItemId ItemOfMoment(MomentId moment)
        => new(Convert.ToInt64(Scalar("SELECT id FROM items WHERE kind = 'moment' AND ref_id = $m", ("$m", moment.Value))
                               ?? throw new KeyNotFoundException($"moment {moment}")));

    public void SetRating(IReadOnlyCollection<ItemId> items, int rating)
    {
        if (rating is < 0 or > ItemRecord.MaxRating) throw new ArgumentOutOfRangeException(nameof(rating), "rating is 0-5");
        SetItemField(items, "rating", rating);
    }

    public void SetFlag(IReadOnlyCollection<ItemId> items, Flag flag) => SetItemField(items, "flag", (int)flag);
    public void SetLabel(IReadOnlyCollection<ItemId> items, ColorLabel label) => SetItemField(items, "label", (int)label);
    public void SetTitle(IReadOnlyCollection<ItemId> items, string? title) => SetItemField(items, "title", Blank(title), search: true);
    public void SetCaption(IReadOnlyCollection<ItemId> items, string? caption) => SetItemField(items, "caption", Blank(caption), search: true);

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private void SetItemField(IReadOnlyCollection<ItemId> items, string column, object? value, bool search = false)
        => ForChunks(items.Select(i => i.Value), (sql, args) =>
        {
            Exec($"UPDATE items SET {column} = $v WHERE id IN ({sql})", [.. args, ("$v", value)]);
            if (search) RefreshSearch(args.Select(a => (long)a.Item2!));
        });
}
