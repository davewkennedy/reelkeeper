// Project Reelkeeper: turns `ffprobe -print_format json -show_format -show_streams` output into the facts
// the catalog records (owner: Dale). SDD 4.3 and 4.11. Pure: no process, no file access, no clock
// except what is passed in, so every rule is unit-testable from captured JSON.
//
// Capture time, first usable source wins (a source is unusable if its year is < 1990 or it lies more
// than a day in the future):
//   1. QuickTime com.apple.quicktime.creationdate: local wall clock WITH its UTC offset.
//   2. creation_time (format tags, else the video stream's): an instant in UTC, converted to the PC's
//      zone at that date (offset unknown). Exception: cameras known to write LOCAL time labelled "Z"
//      (GoPro, DJI): the value is taken as the wall clock as written.
//   3. File name patterns (VID_/IMG_/PXL_..., Samsung, Dropbox, WhatsApp): wall clock (PXL_ is UTC).
//   4. The file's modified time.
// Dimensions are DISPLAY dimensions (a 90/270 degree rotation swaps width and height). fps is
// avg_frame_rate (safe for variable frame rate phone video).
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Reelkeeper.Core.Model;

namespace Reelkeeper.Media.Probe;

/// <summary>A parse: the catalog's MediaInfo plus facts only Media needs (rotation, container).</summary>
public sealed record ParsedProbe(MediaInfo Media, int Rotation, string Container);

public sealed class ProbeException(string message) : Exception(message);

public static partial class FfprobeParser
{
    static readonly DateTime MinPlausible = new(1990, 1, 1);

    /// <param name="json">ffprobe output.</param>
    /// <param name="fileName">The file's name (patterns only; no path needed).</param>
    /// <param name="fileModifiedUtc">The file's last-write time, UTC.</param>
    /// <param name="nowUtc">Now (IClock.UtcNow), for the "not in the future" rule.</param>
    /// <param name="localOffsetAt">The PC's UTC offset at a UTC instant (IClock.LocalOffsetAt).</param>
    /// <param name="fingerprint">The file's fingerprint (computed by the caller from the bytes).</param>
    public static ParsedProbe Parse(string json, string fileName, DateTime fileModifiedUtc, DateTime nowUtc,
                                    Func<DateTime, TimeSpan> localOffsetAt, string fingerprint = "")
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException e) { throw new ProbeException("ffprobe output is not JSON: " + e.Message); }
        using (doc)
        {
            var root = doc.RootElement;
            var format = root.TryGetProperty("format", out var f) ? f : default;
            var video = FindVideo(root) ?? throw new ProbeException("no video stream");
            var ftags = Tags(format);
            var vtags = Tags(video);

            var codec = Str(video, "codec_name") ?? "unknown";
            int w = Int(video, "width"), h = Int(video, "height");
            if (w <= 0 || h <= 0) throw new ProbeException("video stream has no picture size");
            int rotation = Rotation(video, vtags);
            if (rotation is 90 or 270) (w, h) = (h, w);
            // avg_frame_rate is right for variable-rate phone video; a container time base can make it absurd
            // (an AVI remuxed from MKV reports 1000), so above 240 fps prefer a sane r_frame_rate.
            double avg = Rate(Str(video, "avg_frame_rate")), real = Rate(Str(video, "r_frame_rate"));
            double fps = avg > 0 && (avg <= 240 || real is <= 0 or > 240) ? avg : real;
            double dur = Dbl(format, "duration") is > 0 and var d ? d : Dbl(video, "duration");
            if (!(dur > 0) && vtags.TryGetValue("DURATION", out var md)) dur = MkvDuration(md);
            var container = Str(format, "format_name") ?? "";

            var (make, model) = Camera(ftags, vtags);
            var (lat, lon) = Gps(ftags);
            var captured = Capture(ftags, vtags, make, fileName, fileModifiedUtc, nowUtc, localOffsetAt);
            var media = new MediaInfo
            {
                Duration = TimeSpan.FromMilliseconds(Math.Round(dur * 1000)), Width = w, Height = h,
                Fps = Math.Round(fps, 3), Codec = codec, Captured = captured, CameraMake = make, CameraModel = model,
                Fingerprint = fingerprint,
                Location = lat is { } la && lon is { } lo ? new GeoPoint(la, lo) : null,
            };
            return new ParsedProbe(media, rotation, container);
        }
    }

    // ---------------------------------------------------------------- capture time
    static CaptureTime Capture(Dictionary<string, string> ftags, Dictionary<string, string> vtags,
        string? make, string fileName, DateTime mtimeUtc, DateTime nowUtc, Func<DateTime, TimeSpan> offsetAt)
    {
        bool Plausible(DateTime utc) => utc >= MinPlausible && utc <= nowUtc.AddDays(1);

        if (ftags.TryGetValue("com.apple.quicktime.creationdate", out var qt) && ParseOffsetTime(qt) is { } dto
            && Plausible(dto.UtcDateTime))
            return CaptureTime.FromLocal(dto.DateTime, (int)dto.Offset.TotalMinutes, CaptureSource.QuickTimeCreationDate);

        var ct = ftags.GetValueOrDefault("creation_time") ?? vtags.GetValueOrDefault("creation_time");
        if (ct != null && DateTime.TryParse(ct, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc) && Plausible(utc))
        {
            // GoPro/DJI: the value IS the local wall clock, labelled "Z". Others: a UTC instant, converted
            // with the PC's offset at that date (an assumption: the PC's zone may not be where it was filmed).
            return WritesLocalAsUtc(make)
                ? CaptureTime.FromLocal(utc, null, CaptureSource.CreationTime)
                : CaptureTime.FromLocal(Local(utc, offsetAt), null, CaptureSource.CreationTime, assumed: true);
        }

        if (FromFileName(fileName, offsetAt) is { } named && Plausible(DateTime.SpecifyKind(named, DateTimeKind.Utc).AddHours(-14)))
            return CaptureTime.FromLocal(named, null, CaptureSource.FileName);

        return CaptureTime.FromLocal(Local(mtimeUtc, offsetAt), null, CaptureSource.FileMtime);
    }

    static DateTime Local(DateTime utc, Func<DateTime, TimeSpan> offsetAt)
    {
        var u = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return DateTime.SpecifyKind(u + offsetAt(u), DateTimeKind.Unspecified);
    }

    /// <summary>Cameras that store local time in creation_time but label it UTC.</summary>
    public static bool WritesLocalAsUtc(string? make) =>
        make != null && (make.Equals("GoPro", StringComparison.OrdinalIgnoreCase) ||
                         make.Equals("DJI", StringComparison.OrdinalIgnoreCase));

    // "2019-03-12T11:00:05-0700", "...-07:00", "...+0200", with optional fractional seconds.
    static DateTimeOffset? ParseOffsetTime(string s)
    {
        var m = OffsetTimeRe().Match(s.Trim());
        if (!m.Success) return null;
        var text = m.Groups[1].Value + m.Groups[2].Value + ":" + m.Groups[3].Value;
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var v) ? v : null;
    }
    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?)([+-]\d{2}):?(\d{2})$")]
    private static partial Regex OffsetTimeRe();

    // File-name patterns. Returns LOCAL wall clock.
    public static DateTime? FromFileName(string fileName, Func<DateTime, TimeSpan> offsetAt)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        foreach (var (re, utcName) in NamePatterns)
        {
            var m = re.Match(name);
            if (!m.Success) continue;
            int Y = int.Parse(m.Groups["y"].Value), M = int.Parse(m.Groups["mo"].Value), D = int.Parse(m.Groups["d"].Value);
            int hh = m.Groups["h"].Success ? int.Parse(m.Groups["h"].Value) : 0;
            int mm = m.Groups["mi"].Success ? int.Parse(m.Groups["mi"].Value) : 0;
            int ss = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value) : 0;
            if (M is < 1 or > 12 || D is < 1 or > 31 || hh > 23 || mm > 59 || ss > 59) continue;
            if (D > DateTime.DaysInMonth(Y, M)) continue;
            var t = new DateTime(Y, M, D, hh, mm, ss, DateTimeKind.Unspecified);
            return utcName ? Local(t, offsetAt) : t;
        }
        return null;
    }
    static readonly (Regex, bool)[] NamePatterns =
    [
        // Pixel: PXL_20210704_091500123 (UTC)
        (new Regex(@"^PXL_(?<y>\d{4})(?<mo>\d{2})(?<d>\d{2})_(?<h>\d{2})(?<mi>\d{2})(?<s>\d{2})", RegexOptions.CultureInvariant), true),
        // Android / generic: VID_20190312_101500, IMG_..., MVIMG_...; Samsung: 20190312_101500
        (new Regex(@"^(?:(?:VID|IMG|MVIMG|MOV|video)[_-])?(?<y>(?:19|20)\d{2})(?<mo>\d{2})(?<d>\d{2})[_-](?<h>\d{2})(?<mi>\d{2})(?<s>\d{2})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase), false),
        // Dropbox camera uploads / Windows: 2019-03-12 10.15.00, 2019-03-12_10-15-00
        (new Regex(@"^(?<y>(?:19|20)\d{2})-(?<mo>\d{2})-(?<d>\d{2})[ _](?<h>\d{2})[.\-:](?<mi>\d{2})[.\-:](?<s>\d{2})", RegexOptions.CultureInvariant), false),
        // WhatsApp: VID-20190312-WA0001 (date only)
        (new Regex(@"^VID-(?<y>(?:19|20)\d{2})(?<mo>\d{2})(?<d>\d{2})-WA\d+", RegexOptions.CultureInvariant), false),
    ];

    // ---------------------------------------------------------------- camera and GPS
    static (string?, string?) Camera(Dictionary<string, string> ftags, Dictionary<string, string> vtags)
    {
        string? make = First(ftags, "com.apple.quicktime.make", "make", "com.android.manufacturer")
                       ?? First(vtags, "make", "com.apple.quicktime.make");
        string? model = First(ftags, "com.apple.quicktime.model", "model", "com.android.model")
                        ?? First(vtags, "model", "com.apple.quicktime.model");
        if (make == null)
        {
            var handler = vtags.GetValueOrDefault("handler_name") ?? "";
            var encoder = ftags.GetValueOrDefault("encoder") ?? "";
            var firmware = ftags.GetValueOrDefault("firmware") ?? "";
            if (handler.Contains("GoPro", StringComparison.OrdinalIgnoreCase) ||
                firmware.StartsWith("HD", StringComparison.Ordinal))
                make = "GoPro";
            else if (handler.Contains("DJI", StringComparison.OrdinalIgnoreCase) ||
                     encoder.StartsWith("DJI", StringComparison.OrdinalIgnoreCase))
                make = "DJI";
        }
        return (make?.Trim(), model?.Trim());
    }

    static (double?, double?) Gps(Dictionary<string, string> ftags)
    {
        var s = First(ftags, "com.apple.quicktime.location.ISO6709", "location", "location-eng");
        return s == null ? (null, null) : ParseIso6709(s);
    }

    /// <summary>ISO 6709 point, e.g. "+33.2559-116.3750+180.000/". Decimal degrees, or DDMM(.mm)/DDDMM(.mm).</summary>
    public static (double?, double?) ParseIso6709(string s)
    {
        var m = Iso6709Re().Match(s.Trim());
        if (!m.Success) return (null, null);
        double? lat = Coord(m.Groups[1].Value, 2), lon = Coord(m.Groups[2].Value, 3);
        if (lat is null || lon is null || Math.Abs(lat.Value) > 90 || Math.Abs(lon.Value) > 180) return (null, null);
        if (lat == 0 && lon == 0) return (null, null);   // "no fix" written as 0,0
        return (Math.Round(lat.Value, 6), Math.Round(lon.Value, 6));
    }
    [GeneratedRegex(@"^([+-]\d+(?:\.\d+)?)([+-]\d+(?:\.\d+)?)(?:[+-]\d+(?:\.\d+)?)?(?:CRS[^/]*)?/?$")]
    private static partial Regex Iso6709Re();

    static double? Coord(string v, int degDigits)
    {
        int sign = v[0] == '-' ? -1 : 1;
        var body = v[1..];
        int dot = body.IndexOf('.');
        int intDigits = dot < 0 ? body.Length : dot;
        if (!double.TryParse(body, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) return null;
        if (intDigits <= degDigits) return sign * x;                       // decimal degrees
        if (intDigits == degDigits + 2)                                   // DDMM.mmm
        {
            double deg = Math.Floor(x / 100), min = x - deg * 100;
            return sign * (deg + min / 60);
        }
        if (intDigits == degDigits + 4)                                   // DDMMSS.sss
        {
            double deg = Math.Floor(x / 10000), rest = x - deg * 10000, min = Math.Floor(rest / 100), sec = rest - min * 100;
            return sign * (deg + min / 60 + sec / 3600);
        }
        return null;
    }

    // ---------------------------------------------------------------- JSON helpers
    static JsonElement? FindVideo(JsonElement root)
    {
        if (!root.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array) return null;
        foreach (var s in streams.EnumerateArray())
        {
            if (Str(s, "codec_type") != "video") continue;
            // skip cover art / thumbnails embedded as video streams
            if (s.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) &&
                ap.ValueKind == JsonValueKind.Number && ap.GetInt32() == 1) continue;
            return s;
        }
        return null;
    }
    static Dictionary<string, string> Tags(JsonElement e)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object)
            foreach (var p in t.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String) d[p.Name] = p.Value.GetString()!;
        return d;
    }
    static string? First(Dictionary<string, string> d, params string[] keys)
    {
        foreach (var k in keys) if (d.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        return null;
    }
    static string? Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
    static int Int(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetInt32() : 0;
    static double Dbl(JsonElement e, string k)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        return v.ValueKind == JsonValueKind.String &&
               double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : 0;
    }
    static double Rate(string? r)
    {
        if (string.IsNullOrEmpty(r)) return 0;
        var parts = r.Split('/');
        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d > 0)
            return n / d;
        return double.TryParse(r, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : 0;
    }
    static int Rotation(JsonElement video, Dictionary<string, string> vtags)
    {
        double r = 0;
        if (video.TryGetProperty("side_data_list", out var sdl) && sdl.ValueKind == JsonValueKind.Array)
            foreach (var sd in sdl.EnumerateArray())
                if (sd.TryGetProperty("rotation", out var rv) && rv.ValueKind == JsonValueKind.Number) r = rv.GetDouble();
        if (r == 0 && vtags.TryGetValue("rotate", out var rt))
            double.TryParse(rt, NumberStyles.Float, CultureInfo.InvariantCulture, out r);
        int deg = (int)Math.Round(r) % 360;
        return deg < 0 ? deg + 360 : deg;
    }
    static double MkvDuration(string s) =>   // "00:00:03.023000000"
        TimeSpan.TryParse(s.Length > 16 ? s[..16] : s, CultureInfo.InvariantCulture, out var t) ? t.TotalSeconds : 0;
}
