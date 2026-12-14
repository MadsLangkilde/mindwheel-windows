using System.Text.Json.Nodes;

namespace MindWheel.Client.Rpc;

public sealed record RemoteEvent(string Name, JsonObject Data);

public interface IEventSource
{
    /// <summary>
    /// Calls <paramref name="handler"/> for events matching <paramref name="pattern"/>: an exact name
    /// (<c>session.changed</c>), a prefix (<c>voice.*</c>) or everything (<c>*</c>). Dispose to stop.
    /// </summary>
    IDisposable Subscribe(string pattern, Action<RemoteEvent> handler);
}

/// <summary>Fans events out to whoever listens. A failing handler never stops the others.</summary>
public sealed class EventBus : IEventSource
{
    private readonly object _gate = new();
    private List<Subscription> _subs = [];

    public event Action<RemoteEvent, Exception>? HandlerFailed;

    public IDisposable Subscribe(string pattern, Action<RemoteEvent> handler)
    {
        var s = new Subscription(this, pattern, handler);
        lock (_gate) _subs = [.. _subs, s];
        return s;
    }

    public void Publish(RemoteEvent e)
    {
        List<Subscription> subs;
        lock (_gate) subs = _subs;
        foreach (var s in subs)
        {
            if (!Matches(s.Pattern, e.Name)) continue;
            try
            {
                s.Handler(e);
            }
            catch (Exception ex)
            {
                HandlerFailed?.Invoke(e, ex);
            }
        }
    }

    public static bool Matches(string pattern, string name) =>
        pattern == "*" || pattern == name || (pattern.EndsWith(".*", StringComparison.Ordinal) && name.StartsWith(pattern[..^1], StringComparison.Ordinal));

    public int Count
    {
        get { lock (_gate) return _subs.Count; }
    }

    private void Remove(Subscription s)
    {
        lock (_gate) _subs = _subs.Where(x => x != s).ToList();
    }

    private sealed class Subscription(EventBus bus, string pattern, Action<RemoteEvent> handler) : IDisposable
    {
        public string Pattern { get; } = pattern;
        public Action<RemoteEvent> Handler { get; } = handler;
        public void Dispose() => bus.Remove(this);
    }
}
