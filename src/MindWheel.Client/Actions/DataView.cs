using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Actions;

/// <summary>How to show an action's <c>data</c> (or any JSON from the engine) when no screen knows its shape.</summary>
public abstract record DataBlock(string? Label)
{
    public sealed record Text(string? Label, string Body) : DataBlock(Label);
    public sealed record Fields(string? Label, IReadOnlyList<KeyValuePair<string, string>> Items) : DataBlock(Label);
    public sealed record Rows(string? Label, IReadOnlyList<DataRow> Items) : DataBlock(Label);
}

public abstract record DataLink
{
    public sealed record Entry(string Id) : DataLink;
    public sealed record Session(string Id, string Title) : DataLink;
    public sealed record WorkItem(int Id) : DataLink;
}

public sealed record DataRow(string Title, string Subtitle, IReadOnlyList<KeyValuePair<string, string>> Details, DataLink? Link, JsonObject Raw);

public static class DataView
{
    private static readonly string[] TitleKeys = ["title", "name", "text", "question", "id"];
    private static readonly string[] SubtitleKeys = ["summary", "about", "state", "status", "speech", "detail", "date"];
    private static readonly HashSet<string> LongTextKeys = ["body", "text", "output", "notes", "summary", "description"];

    public static IReadOnlyList<DataBlock> Blocks(JsonNode? data) => data switch
    {
        null => [],
        JsonArray a => Array(null, a) is { } b ? [b] : [],
        JsonObject o => ObjectBlocks(o),
        _ => Wire.ScalarText(data) is { } t ? [new DataBlock.Text(null, t)] : [],
    };

    private static List<DataBlock> ObjectBlocks(JsonObject o)
    {
        var output = new List<DataBlock>();
        var fields = new List<KeyValuePair<string, string>>();
        foreach (var (k, v) in o)
        {
            switch (v)
            {
                case JsonArray a:
                    if (Array(Wire.Humanize(k), a) is { } b) output.Add(b);
                    break;
                case JsonObject inner:
                    var s = Scalars(inner);
                    if (s.Count > 0) output.Add(new DataBlock.Fields(Wire.Humanize(k), s));
                    break;
                default:
                    var text = Wire.ScalarText(v);
                    if (string.IsNullOrWhiteSpace(text)) break;
                    if (LongTextKeys.Contains(k) && (text.Length > 80 || text.Contains('\n'))) output.Add(new DataBlock.Text(Wire.Humanize(k), text));
                    else fields.Add(new(Wire.Humanize(k), text));
                    break;
            }
        }
        if (fields.Count > 0) output.Insert(0, new DataBlock.Fields(null, fields));
        return output;
    }

    private static DataBlock? Array(string? label, JsonArray a)
    {
        if (a.Count == 0) return null;
        var objects = a.OfType<JsonObject>().ToList();
        if (objects.Count == a.Count) return new DataBlock.Rows(label, objects.Select(Row).ToList());
        var texts = a.Select(Wire.ScalarText).OfType<string>();
        return new DataBlock.Text(label, string.Join("\n", texts.Select(t => "• " + t)));
    }

    private static List<KeyValuePair<string, string>> Scalars(JsonObject o)
    {
        var list = new List<KeyValuePair<string, string>>();
        foreach (var (k, v) in o)
        {
            if (v is JsonArray arr)
            {
                var items = arr.Select(Wire.ScalarText).OfType<string>().ToList();
                if (items.Count > 0) list.Add(new(Wire.Humanize(k), string.Join(", ", items)));
            }
            else if (Wire.ScalarText(v) is { Length: > 0 } t && !string.IsNullOrWhiteSpace(t))
            {
                list.Add(new(Wire.Humanize(k), t));
            }
        }
        return list;
    }

    private static bool Has(JsonObject o, string k) => !string.IsNullOrWhiteSpace(o.Text(k));

    public static DataRow Row(JsonObject o)
    {
        var titleKey = TitleKeys.FirstOrDefault(k => Has(o, k));
        var title = titleKey is null ? "" : o.Text(titleKey)!;
        var numericId = o["id"] is JsonValue idv && idv.GetValueKind() == System.Text.Json.JsonValueKind.Number ? o.Int("id") : null;
        if (numericId is not null && titleKey != "id" && (Has(o, "state") || Has(o, "type"))) title = $"#{numericId} {title}";
        var subtitleKey = SubtitleKeys.FirstOrDefault(k => k != titleKey && Has(o, k));
        var subtitle = subtitleKey is null ? "" : o.Text(subtitleKey)!;
        var shown = new HashSet<string?> { titleKey, subtitleKey, "id" };
        var details = new List<KeyValuePair<string, string>>();
        foreach (var (k, v) in o)
        {
            if (shown.Contains(k)) continue;
            string? text = v switch
            {
                JsonArray a => a.Select(Wire.ScalarText).OfType<string>().ToList() is { Count: > 0 } l ? string.Join(", ", l) : null,
                JsonObject inner => Scalars(inner) is { Count: > 0 } s ? string.Join(" · ", s.Select(p => $"{p.Key}: {p.Value}")) : null,
                _ => Wire.ScalarText(v),
            };
            if (!string.IsNullOrWhiteSpace(text)) details.Add(new(Wire.Humanize(k), text));
            if (details.Count == 8) break;
        }
        return new DataRow(string.IsNullOrWhiteSpace(title) ? "Item" : title, subtitle, details, Link(o), o);
    }

    public static DataLink? Link(JsonObject o)
    {
        var id = o.Text("id");
        if (id is null) return null;
        if (Has(o, "section")) return new DataLink.Entry(id);
        if (Has(o, "space")) return new DataLink.Session(id, o.Str("title") ?? "Session");
        if ((Has(o, "state") || Has(o, "type")) && int.TryParse(id, out var n)) return new DataLink.WorkItem(n);
        return null;
    }
}
