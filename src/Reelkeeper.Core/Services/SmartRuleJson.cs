using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Reelkeeper.Core.Model;

namespace Reelkeeper.Core.Services;

/// <summary>
/// The one smart-rule JSON format (COL-F-003), used by the store and the CLI alike:
///   {"type":"group","Match":"All","Rules":[ ... ]}   {"type":"cond","Field":"Rating","Op":"AtLeast","Value":"3"}
/// Reading is case-insensitive for property names and enum values ("match":"all" works); every required
/// part is checked before deserializing, so a malformed rule is an ArgumentException with the reason,
/// never a NullReferenceException (Boomhauer / Peggy).
/// Builds before 85c67f6 stored enums as numbers ("Match":0, "Field":0, "Op":2); those still
/// read (as the enum with that value), so a saved rule from an older build is never "broken".
/// </summary>
public static class SmartRuleJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string Serialize(SmartRule rule) => JsonSerializer.Serialize(rule, Options);

    /// <summary>Parses, normalizes and validates a rule. ArgumentException with the reason when it's not valid.</summary>
    public static SmartRule Parse(string json)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(json); }
        catch (JsonException e) { throw new ArgumentException("invalid rule JSON: " + e.Message, e); }
        var canonical = Canonical(node, "rule");
        SmartRule? rule;
        try { rule = canonical.Deserialize<SmartRule>(Options); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new ArgumentException("invalid rule: " + e.Message, e);
        }
        if (rule is null) throw new ArgumentException("empty rule");
        RuleValidator.Validate(rule);
        return rule;
    }

    /// <summary>Rebuilds a node with canonical names ("type" first, PascalCase keys) after checking what's required.</summary>
    private static JsonObject Canonical(JsonNode? node, string where)
    {
        if (node is not JsonObject o) throw new ArgumentException($"{where}: a rule is a JSON object");
        string? Get(string key) => o.FirstOrDefault(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value is JsonValue v
                                   && v.TryGetValue<string>(out var s) ? s : null;
        JsonNode? Node(string key) => o.FirstOrDefault(kv => kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase)).Value;
        // An enum part: its name, or (legacy) its number mapped to the name; null when absent or not a known value.
        string? Enum<T>(string key) where T : struct, System.Enum
        {
            if (Get(key) is { } name) return name;
            if (Node(key) is JsonValue v && v.TryGetValue<int>(out var n))
                return System.Enum.IsDefined(typeof(T), n) ? System.Enum.GetName(typeof(T), n)
                    : throw new ArgumentException($"{where}: \"{key}\" has no value {n}");
            return null;
        }
        var type = Get("type")?.ToLowerInvariant();
        switch (type)
        {
            case "group":
                {
                    var match = Enum<RuleMatch>("Match") ?? throw new ArgumentException($"{where}: a group needs \"Match\" (All or Any)");
                    if (Node("rules") is not JsonArray rules) throw new ArgumentException($"{where}: a group needs \"Rules\" (an array)");
                    var children = new JsonArray();
                    var i = 0;
                    foreach (var child in rules) children.Add(Canonical(child, $"{where}.Rules[{i++}]"));
                    return new JsonObject { ["type"] = "group", ["Match"] = match, ["Rules"] = children };
                }
            case "cond":
                {
                    var field = Enum<RuleField>("Field") ?? throw new ArgumentException($"{where}: a condition needs \"Field\"");
                    var op = Enum<RuleOp>("Op") ?? throw new ArgumentException($"{where}: a condition needs \"Op\"");
                    var c = new JsonObject { ["type"] = "cond", ["Field"] = field, ["Op"] = op };
                    if (Get("value") is { } v) c["Value"] = v;
                    if (Get("value2") is { } v2) c["Value2"] = v2;
                    return c;
                }
            default:
                throw new ArgumentException($"{where}: \"type\" must be \"group\" or \"cond\"");
        }
    }
}
