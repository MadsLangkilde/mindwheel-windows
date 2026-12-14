using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Transport;

namespace MindWheel.Tests.Shared;

/// <summary>
/// An engine in memory: answers the shell's requests from scripted handlers, sends events, binary frames and its own
/// requests (ids starting with "e"), and records everything it got.
/// </summary>
public sealed class FakeEngine
{
    private readonly ConcurrentDictionary<string, Func<JsonObject, JsonNode?>> _handlers = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<RemoteMessage>> _answers = new();
    private long _next;

    public FakeEngine(string token = "secret")
    {
        Token = token;
        On("hello", p =>
        {
            if (p.Str("token") != Token) throw new RemoteException(ErrorCodes.Unauthorized, "Bad token.");
            return Hello.ToJson();
        });
        On("state", _ => Hello.ToJson());
    }

    public string Token { get; set; }
    public HelloInfo Hello { get; set; } = new("Test PC", 1, "Claude", "acme", [new Scope("acme", "Acme", "acme", "Acme", true)], ["facts"], true, ["platform.speak"]);
    public InMemorySocket? Socket { get; private set; }
    public ConcurrentQueue<RemoteMessage.Request> Requests { get; } = new();
    public ConcurrentQueue<RemoteMessage.Event> Events { get; } = new();
    public ConcurrentQueue<BinaryFrame> Frames { get; } = new();
    public int Connections;
    /// <summary>Hold answers to this method until released, to test timeouts.</summary>
    public HashSet<string> Silent { get; } = [];

    public FakeEngine On(string method, Func<JsonObject, JsonNode?> handler)
    {
        _handlers[method] = handler;
        return this;
    }

    public void Attach(InMemorySocket server)
    {
        Socket = server;
        Interlocked.Increment(ref Connections);
        _ = Task.Run(() => LoopAsync(server));
    }

    private async Task LoopAsync(InMemorySocket s)
    {
        while (true)
        {
            var m = await s.ReceiveAsync();
            if (m is null) return;
            if (m is SocketMessage.Binary b)
            {
                if (BinaryFrame.Decode(b.Value) is { } f) Frames.Enqueue(f);
                continue;
            }
            var text = ((SocketMessage.Text)m).Value;
            switch (RemoteMessage.Decode(text))
            {
                case RemoteMessage.Request q:
                    Requests.Enqueue(q);
                    if (Silent.Contains(q.Method)) break;
                    RemoteMessage reply;
                    if (!_handlers.TryGetValue(q.Method, out var h))
                    {
                        reply = new RemoteMessage.Failure(q.Id, ErrorCodes.UnknownMethod, $"No {q.Method}.");
                    }
                    else
                    {
                        try
                        {
                            reply = new RemoteMessage.Response(q.Id, h(q.Params) ?? new JsonObject());
                        }
                        catch (RemoteException e)
                        {
                            reply = new RemoteMessage.Failure(q.Id, e.Code, e.Message);
                        }
                    }
                    try
                    {
                        await s.SendTextAsync(reply.Encode());
                    }
                    catch (IOException)
                    {
                        return;
                    }
                    break;
                case RemoteMessage.Event e:
                    Events.Enqueue(e);
                    break;
                case RemoteMessage.Response r:
                    if (_answers.TryRemove(r.Id, out var ok)) ok.TrySetResult(r);
                    break;
                case RemoteMessage.Failure f:
                    if (_answers.TryRemove(f.Id, out var bad)) bad.TrySetResult(f);
                    break;
            }
        }
    }

    public Task SendEventAsync(string name, JsonObject data) => Socket!.SendTextAsync(new RemoteMessage.Event(name, data).Encode());

    public Task SendFrameAsync(BinaryFrame f) => Socket!.SendBinaryAsync(f.Encode());

    /// <summary>A request from the engine to the shell (platform services).</summary>
    public async Task<RemoteMessage> CallShellAsync(string method, JsonObject p, TimeSpan? timeout = null)
    {
        var id = "e" + Interlocked.Increment(ref _next);
        var tcs = new TaskCompletionSource<RemoteMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _answers[id] = tcs;
        await Socket!.SendTextAsync(new RemoteMessage.Request(id, method, p).Encode());
        return await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(5));
    }

    public Task DropAsync() => Socket?.CloseAsync() ?? Task.CompletedTask;

    public async Task<T> WaitForAsync<T>(Func<T?> probe, TimeSpan? timeout = null) where T : class
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (DateTime.UtcNow < until)
        {
            if (probe() is { } v) return v;
            await Task.Delay(10);
        }
        throw new TimeoutException("Nothing arrived.");
    }
}

/// <summary>Connects to a <see cref="FakeEngine"/>; can be told to refuse.</summary>
public sealed class FakeConnector(FakeEngine engine) : ISocketConnector
{
    public int Attempts;
    public int RefuseNext;
    public List<Uri> Uris { get; } = [];

    public Task<IMessageSocket> ConnectAsync(Uri uri, CancellationToken ct)
    {
        Interlocked.Increment(ref Attempts);
        lock (Uris) Uris.Add(uri);
        if (RefuseNext > 0)
        {
            RefuseNext--;
            throw new System.Net.Sockets.SocketException(10061);
        }
        var (client, server) = InMemorySocket.Pair();
        engine.Attach(server);
        return Task.FromResult<IMessageSocket>(client);
    }
}

/// <summary>An <see cref="IRpc"/> answering from handlers, for view-model tests. Actions are answered by name.</summary>
public sealed class FakeRpc : IRpc
{
    private readonly Dictionary<string, Func<JsonObject, JsonObject>> _methods = [];
    private readonly Dictionary<string, Func<JsonObject, JsonObject>> _actions = [];

    public bool IsOpen { get; set; } = true;
    public List<(string Method, JsonObject Params)> Calls { get; } = [];
    public List<(string Name, JsonObject Params)> ActionCalls { get; } = [];
    public HashSet<string> NeedsConfirmation { get; } = [];

    public FakeRpc()
    {
        On("action.run", p =>
        {
            var name = p.Str("name") ?? "";
            var ps = p.Obj("params") ?? new JsonObject();
            lock (ActionCalls) ActionCalls.Add((name, ps));
            if (NeedsConfirmation.Contains(name)) return Wire.Of(("status", "needs_confirmation"), ("speech", $"Really {name}?"), ("token", "t:" + name + ":" + ps.ToJsonString()));
            return RunAction(name, ps);
        });
        On("action.confirm", p =>
        {
            var token = p.Str("token") ?? "";
            var parts = token.Split(':', 3);
            return RunAction(parts[1], Wire.ParseObject(parts[2]) ?? new JsonObject());
        });
        On("action.cancel", _ => Wire.Of(("status", "cancelled")));
    }

    private JsonObject RunAction(string name, JsonObject ps) =>
        _actions.TryGetValue(name, out var a) ? a(ps) : Wire.Of(("status", "done"), ("speech", "Done."), ("data", new JsonObject()));

    public FakeRpc On(string method, Func<JsonObject, JsonObject> handler)
    {
        _methods[method] = handler;
        return this;
    }

    public FakeRpc On(string method, JsonObject result) => On(method, _ => result.Clone());

    /// <summary>An action answering <c>done</c> with this data.</summary>
    public FakeRpc Action(string name, Func<JsonObject, JsonObject> data, string speech = "Done.")
    {
        _actions[name] = p => Wire.Of(("status", "done"), ("speech", speech), ("data", data(p)));
        return this;
    }

    public FakeRpc Action(string name, JsonObject data, string speech = "Done.") => Action(name, _ => data.Clone(), speech);

    public FakeRpc FailingAction(string name, string speech)
    {
        _actions[name] = _ => Wire.Of(("status", "failed"), ("speech", speech));
        return this;
    }

    public IEnumerable<JsonObject> CallsTo(string method) { lock (Calls) return Calls.Where(c => c.Method == method).Select(c => c.Params).ToList(); }
    public IEnumerable<JsonObject> ActionsNamed(string name) { lock (ActionCalls) return ActionCalls.Where(c => c.Name == name).Select(c => c.Params).ToList(); }

    public Task<JsonObject> CallAsync(string method, JsonObject? @params = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var p = @params ?? new JsonObject();
        lock (Calls) Calls.Add((method, p));
        if (!IsOpen) return Task.FromException<JsonObject>(new RemoteException(ErrorCodes.Offline, Messages.Offline));
        if (!_methods.TryGetValue(method, out var h))
            return Task.FromException<JsonObject>(new RemoteException(ErrorCodes.UnknownMethod, $"No {method}."));
        try
        {
            return Task.FromResult(h(p));
        }
        catch (Exception e)
        {
            return Task.FromException<JsonObject>(e);
        }
    }
}
