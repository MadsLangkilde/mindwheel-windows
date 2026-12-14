using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Transport;

namespace MindWheel.Client.Rpc;

/// <summary>What view models call: one request, one answer.</summary>
public interface IRpc
{
    bool IsOpen { get; }
    Task<JsonObject> CallAsync(string method, JsonObject? @params = null, TimeSpan? timeout = null, CancellationToken ct = default);
}

/// <summary>Binary frames: audio for the API voice engine, screenshots, file chunks.</summary>
public interface IBinaryChannel
{
    event Action<BinaryFrame>? FrameReceived;
    Task<bool> SendFrameAsync(BinaryFrame frame, CancellationToken ct = default);
}

/// <summary>Answers a request the engine sends to the shell (engine-host.md, Platform services).</summary>
public delegate Task<JsonNode?> RequestHandler(string method, JsonObject @params, CancellationToken ct);

/// <summary>
/// The two-way JSON channel over one socket at a time. Matches answers to requests by id, answers the engine's own
/// requests through <see cref="RequestHandler"/>, and hands events and binary frames on. Outlives reconnects: the
/// connection attaches each new socket with <see cref="RunAsync"/>.
/// </summary>
public sealed class RpcChannel : IRpc, IBinaryChannel
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonObject>> _pending = new();
    private readonly string _idPrefix;
    private long _nextId;
    private volatile IMessageSocket? _socket;
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public RpcChannel(TimeSpan? defaultTimeout = null, string idPrefix = "d")
    {
        DefaultTimeout = defaultTimeout ?? TimeSpan.FromSeconds(30);
        _idPrefix = idPrefix;
    }

    public TimeSpan DefaultTimeout { get; }
    public EventBus Events { get; } = new();
    public RequestHandler? RequestHandler { get; set; }
    public bool IsOpen => _socket is not null;
    public int PendingCount => _pending.Count;

    public event Action<BinaryFrame>? FrameReceived;
    /// <summary>A message that wasn't any of the protocol's shapes, or a handler that threw.</summary>
    public event Action<string>? Problem;

    /// <summary>Uses <paramref name="socket"/> until it closes or <paramref name="ct"/> is cancelled; then every waiting call fails.</summary>
    public async Task RunAsync(IMessageSocket socket, CancellationToken ct)
    {
        _socket = socket;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                SocketMessage? m;
                try
                {
                    m = await socket.ReceiveAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception e)
                {
                    Problem?.Invoke($"Receive failed: {e.Message}");
                    break;
                }
                if (m is null) break;
                switch (m)
                {
                    case SocketMessage.Text t:
                        OnText(t.Value);
                        break;
                    case SocketMessage.Binary b:
                        OnBinary(b.Value);
                        break;
                }
            }
        }
        finally
        {
            if (ReferenceEquals(_socket, socket)) _socket = null;
            FailAll("The connection to MindWheel's engine closed before it answered.");
        }
    }

    public async Task<JsonObject> CallAsync(string method, JsonObject? @params = null, TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var socket = _socket ?? throw new RemoteException(ErrorCodes.Offline, Messages.Offline);
        var id = _idPrefix + Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        try
        {
            try
            {
                await SendTextAsync(socket, new RemoteMessage.Request(id, method, @params ?? new JsonObject()).Encode(), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new RemoteException(ErrorCodes.Offline, Messages.Offline);
            }
            try
            {
                return await answer.Task.WaitAsync(timeout ?? DefaultTimeout, ct).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                throw new RemoteException(ErrorCodes.Timeout, "MindWheel's engine didn't answer in time.");
            }
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    /// <summary>Sends an event to the engine, such as <c>platform.speech.partial</c>. False when not connected.</summary>
    public async Task<bool> SendEventAsync(string name, JsonObject data, CancellationToken ct = default)
    {
        var socket = _socket;
        if (socket is null) return false;
        try
        {
            await SendTextAsync(socket, new RemoteMessage.Event(name, data).Encode(), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<bool> SendFrameAsync(BinaryFrame frame, CancellationToken ct = default)
    {
        var socket = _socket;
        if (socket is null) return false;
        await _sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendBinaryAsync(frame.Encode(), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task SendTextAsync(IMessageSocket socket, string text, CancellationToken ct)
    {
        await _sendGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await socket.SendTextAsync(text, ct).ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    internal void OnText(string text)
    {
        switch (RemoteMessage.Decode(text))
        {
            case RemoteMessage.Response r:
                if (_pending.TryRemove(r.Id, out var ok)) ok.TrySetResult(r.Result as JsonObject ?? new JsonObject());
                break;
            case RemoteMessage.Failure f:
                if (_pending.TryRemove(f.Id, out var bad)) bad.TrySetException(new RemoteException(f.Code, f.Message));
                break;
            case RemoteMessage.Event e:
                Events.Publish(new RemoteEvent(e.Name, e.Data));
                break;
            case RemoteMessage.Request q:
                _ = AnswerAsync(q);
                break;
            default:
                Problem?.Invoke("A message that isn't JSON-RPC came in.");
                break;
        }
    }

    private async Task AnswerAsync(RemoteMessage.Request q)
    {
        var socket = _socket;
        if (socket is null) return;
        RemoteMessage reply;
        var handler = RequestHandler;
        if (handler is null)
        {
            reply = new RemoteMessage.Failure(q.Id, ErrorCodes.Unavailable, "No desktop services are available.");
        }
        else
        {
            try
            {
                var result = await handler(q.Method, q.Params, CancellationToken.None).ConfigureAwait(false);
                reply = new RemoteMessage.Response(q.Id, result ?? new JsonObject());
            }
            catch (RemoteException e)
            {
                reply = new RemoteMessage.Failure(q.Id, e.Code, e.Message);
            }
            catch (Exception e)
            {
                Problem?.Invoke($"{q.Method} failed: {e.Message}");
                reply = new RemoteMessage.Failure(q.Id, ErrorCodes.Failed, e.Message);
            }
        }
        try
        {
            await SendTextAsync(socket, reply.Encode(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The socket closed while answering; the engine treats the request as failed.
        }
    }

    internal void OnBinary(byte[] bytes)
    {
        var frame = BinaryFrame.Decode(bytes);
        if (frame is null)
        {
            Problem?.Invoke("A binary frame with a bad header came in.");
            return;
        }
        FrameReceived?.Invoke(frame);
    }

    public void FailAll(string message)
    {
        foreach (var id in _pending.Keys.ToList())
        {
            if (_pending.TryRemove(id, out var t)) t.TrySetException(new RemoteException(ErrorCodes.Offline, message));
        }
    }

    /// <summary>Closes the current socket, which ends <see cref="RunAsync"/>.</summary>
    public async Task CloseAsync()
    {
        var s = _socket;
        if (s is not null) await s.CloseAsync().ConfigureAwait(false);
    }
}
