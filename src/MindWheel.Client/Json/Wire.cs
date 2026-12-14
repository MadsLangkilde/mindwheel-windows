using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindWheel.Client.Json;

/// <summary>
/// Lenient readers and a small builder over <see cref="JsonObject"/>. The engine is another program that changes
/// over time, so every reader accepts a missing key, a null, or a number sent as text, and never throws.
/// </summary>
public static class Wire
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static JsonObject Empty => new();

    /// <summary>A string value only (not a number written as text).</summary>
    public static string? Str(this JsonObject? o, string key)
    {
        if (o is null || !o.TryGetPropertyValue(key, out var n) || n is not JsonValue v) return null;
        return v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
    }

    /// <summary>Any scalar as text: strings, numbers and booleans. Null for null, objects and arrays.</summary>
    public static string? Text(this JsonObject? o, string key)
    {
        if (o is null || !o.TryGetPropertyValue(key, out var n)) return null;
        return ScalarText(n);
    }

    public static string? ScalarText(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        return v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    public static long? Long(this JsonObject? o, string key)
    {
        var t = o.Text(key);
        if (t is null) return null;
        if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !double.IsNaN(d)) return (long)d;
        return null;
    }

    public static int? Int(this JsonObject? o, string key) => o.Long(key) is { } l ? (int)Math.Clamp(l, int.MinValue, int.MaxValue) : null;

    public static double? Double(this JsonObject? o, string key)
    {
        var t = o.Text(key);
        return t is not null && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    public static bool? Bool(this JsonObject? o, string key)
    {
        if (o is null || !o.TryGetPropertyValue(key, out var n) || n is not JsonValue v) return null;
        return v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    public static JsonObject? Obj(this JsonObject? o, string key) =>
        o is not null && o.TryGetPropertyValue(key, out var n) ? n as JsonObject : null;

    public static JsonArray Arr(this JsonObject? o, string key) =>
        o is not null && o.TryGetPropertyValue(key, out var n) && n is JsonArray a ? a : new JsonArray();

    public static IReadOnlyList<JsonObject> Objects(this JsonObject? o, string key) =>
        o.Arr(key).OfType<JsonObject>().ToList();

    /// <summary>A list of strings; a single string counts as a list of one, an empty one as none.</summary>
    public static IReadOnlyList<string> Strings(this JsonObject? o, string key)
    {
        if (o is null || !o.TryGetPropertyValue(key, out var n) || n is null) return [];
        if (n is JsonArray a) return a.Select(ScalarText).Where(s => s is not null).Select(s => s!).ToList();
        var t = ScalarText(n);
        return string.IsNullOrEmpty(t) ? [] : [t];
    }

    /// <summary>Builds an object from pairs, leaving out null values.</summary>
    public static JsonObject Of(params (string Key, object? Value)[] pairs)
    {
        var o = new JsonObject();
        foreach (var (k, v) in pairs)
        {
            if (v is null) continue;
            o[k] = ToNode(v);
        }
        return o;
    }

    public static JsonNode? ToNode(object? v) => v switch
    {
        null => null,
        JsonNode n => n.DeepClone(),
        string s => JsonValue.Create(s),
        bool b => JsonValue.Create(b),
        int i => JsonValue.Create(i),
        long l => JsonValue.Create(l),
        double d => JsonValue.Create(d),
        float f => JsonValue.Create((double)f),
        decimal m => JsonValue.Create(m),
        IDictionary<string, object?> map => new JsonObject(map.Select(kv => KeyValuePair.Create(kv.Key, ToNode(kv.Value)))),
        IDictionary<string, string> smap => new JsonObject(smap.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value)))),
        System.Collections.IEnumerable e => new JsonArray(e.Cast<object?>().Select(ToNode).ToArray()),
        _ => JsonValue.Create(Convert.ToString(v, CultureInfo.InvariantCulture)),
    };

    public static JsonObject? ParseObject(string text)
    {
        try
        {
            return JsonNode.Parse(text) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A copy with <paramref name="key"/> set, or removed when <paramref name="value"/> is null; other keys keep their order.</summary>
    public static JsonObject With(this JsonObject o, string key, JsonNode? value)
    {
        var copy = (JsonObject)o.DeepClone();
        if (value is null) copy.Remove(key);
        else copy[key] = value.Parent is null ? value : value.DeepClone();
        return copy;
    }

    public static JsonObject Clone(this JsonObject o) => (JsonObject)o.DeepClone();

    /// <summary>"max_parallel" or "maxParallel" → "Max parallel".</summary>
    public static string Humanize(string key)
    {
        var spaced = System.Text.RegularExpressions.Regex.Replace(key.Replace('_', ' ').Replace('-', ' '), "([a-z])([A-Z])", "$1 $2").Trim().ToLowerInvariant();
        if (spaced.Length == 0) return spaced;
        spaced = char.ToUpperInvariant(spaced[0]) + spaced[1..];
        spaced = System.Text.RegularExpressions.Regex.Replace(spaced, @"\bprs\b", "PRs", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        spaced = System.Text.RegularExpressions.Regex.Replace(spaced, @"\bpr\b", "PR", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        spaced = System.Text.RegularExpressions.Regex.Replace(spaced, @"\bpbis\b", "PBIs", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return spaced;
    }
}
