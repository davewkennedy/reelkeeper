using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Cli;

/// <summary>JSON for --json: DTO property names as-is (PascalCase), enums as names, typed ids as plain numbers,
/// durations (TimeSpan) as integer MILLISECONDS, dates ISO,
/// CaptureTime as {Local:"yyyy-MM-ddTHH:mm:ss.fff", OffsetMinutes, Source, Assumed}. UTF-8, no BOM, no escaping of non-ASCII.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = Make();

    static JsonSerializerOptions Make()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = null,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        o.Converters.Add(new IdConverter<ClipId>(v => new ClipId(v), id => id.Value));
        o.Converters.Add(new IdConverter<MomentId>(v => new MomentId(v), id => id.Value));
        o.Converters.Add(new IdConverter<ItemId>(v => new ItemId(v), id => id.Value));
        o.Converters.Add(new IdConverter<KeywordId>(v => new KeywordId(v), id => id.Value));
        o.Converters.Add(new IdConverter<TripId>(v => new TripId(v), id => id.Value));
        o.Converters.Add(new IdConverter<CollectionId>(v => new CollectionId(v), id => id.Value));
        o.Converters.Add(new MsConverter());
        o.Converters.Add(new CaptureTimeConverter());
        return o;
    }

    public static string Serialize(object? value) => JsonSerializer.Serialize(value, value?.GetType() ?? typeof(object), Options);

    sealed class IdConverter<T>(Func<long, T> make, Func<T, long> get) : JsonConverter<T>
    {
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => make(reader.GetInt64());
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteNumberValue(get(value));
    }

    sealed class MsConverter : JsonConverter<TimeSpan>
    {
        public override TimeSpan Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => TimeSpan.FromMilliseconds(reader.GetInt64());
        public override void Write(Utf8JsonWriter writer, TimeSpan value, JsonSerializerOptions options)
            => writer.WriteNumberValue((long)Math.Round(value.TotalMilliseconds));
    }

    sealed class CaptureTimeConverter : JsonConverter<CaptureTime>
    {
        public override CaptureTime Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
            => throw new NotSupportedException();
        public override void Write(Utf8JsonWriter w, CaptureTime v, JsonSerializerOptions options)
        {
            w.WriteStartObject();
            w.WriteString("Local", v.Local.ToString("yyyy-MM-ddTHH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture));
            if (v.OffsetMinutes is { } m) w.WriteNumber("OffsetMinutes", m); else w.WriteNull("OffsetMinutes");
            w.WriteString("Source", v.Source.ToString());
            w.WriteBoolean("Assumed", v.Assumed);
            w.WriteEndObject();
        }
    }
}
