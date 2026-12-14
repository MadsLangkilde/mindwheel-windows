using System.Collections.Concurrent;

namespace MindWheel.ViewModels.Infrastructure;

/// <summary>
/// What screens showed last, kept while the app runs. Pages are made anew on every visit; one opened again (back from
/// a session to its list, or to a factory's board) shows this at once and refreshes behind it, never blank.
/// </summary>
public sealed class PageMemory
{
    private readonly ConcurrentDictionary<string, object> _items = new();

    public T? Get<T>(string key) where T : class => _items.TryGetValue(key, out var v) ? v as T : null;

    public void Set<T>(string key, T? value) where T : class
    {
        if (value is null) _items.TryRemove(key, out _);
        else _items[key] = value;
    }

    public void Forget(string key) => _items.TryRemove(key, out _);
}
