using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MindWheel.ViewModels.Infrastructure;

/// <summary>The layout this PC remembers (panel places and sizes), by key. Kept apart from the engine's settings.</summary>
public interface ILayoutStore
{
    string? Get(string key);
    void Set(string key, string? value);
}

public static class LayoutStoreExtensions
{
    public static double Number(this ILayoutStore store, string key, double fallback) =>
        double.TryParse(store.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : fallback;

    public static void SetNumber(this ILayoutStore store, string key, double value) =>
        store.Set(key, value.ToString("R", CultureInfo.InvariantCulture));
}

/// <summary>For tests and until the shell sets a store on disk: remembered while the app runs.</summary>
public sealed class MemoryLayoutStore : ILayoutStore
{
    private readonly Dictionary<string, string> _values = [];

    public string? Get(string key) => _values.GetValueOrDefault(key);

    public void Set(string key, string? value)
    {
        if (value is null) _values.Remove(key);
        else _values[key] = value;
    }
}

/// <summary>One JSON object in a file of its own, written whole on every change.</summary>
public sealed class FileLayoutStore(string path) : ILayoutStore
{
    private Dictionary<string, string>? _values;

    public string? Get(string key) => Values.GetValueOrDefault(key);

    public void Set(string key, string? value)
    {
        var values = Values;
        if (value is null ? !values.Remove(key) : values.TryGetValue(key, out var old) && old == value) return;
        if (value is not null) values[key] = value;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var o = new JsonObject();
            foreach (var (k, v) in values.OrderBy(p => p.Key, StringComparer.Ordinal)) o[k] = v;
            var temp = path + ".tmp";
            File.WriteAllText(temp, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private Dictionary<string, string> Values => _values ??= Load();

    private Dictionary<string, string> Load()
    {
        var values = new Dictionary<string, string>();
        try
        {
            if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject o)
                foreach (var (k, v) in o)
                    if (v is JsonValue j && j.TryGetValue<string>(out var s)) values[k] = s;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return values;
    }
}
