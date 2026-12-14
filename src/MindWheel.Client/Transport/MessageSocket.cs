using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace MindWheel.Client.Transport;

public abstract record SocketMessage
{
    public sealed record Text(string Value) : SocketMessage;
    public sealed record Binary(byte[] Value) : SocketMessage;
}

/// <summary>One message-oriented connection. Behind an interface so the RPC channel can run against an in-memory engine in tests.</summary>
public interface IMessageSocket : IAsyncDisposable
{
    Task SendTextAsync(string text, CancellationToken ct = default);
    Task SendBinaryAsync(byte[] data, CancellationToken ct = default);
    /// <summary>The next whole message; null once the other side closed.</summary>
    Task<SocketMessage?> ReceiveAsync(CancellationToken ct = default);
    Task CloseAsync();
}

public interface ISocketConnector
{
    Task<IMessageSocket> ConnectAsync(Uri uri, CancellationToken ct);
}

/// <summary>The real thing: a plain WebSocket to the engine on 127.0.0.1 (engine-host.md, Connection).</summary>
public sealed class WebSocketConnector : ISocketConnector
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public async Task<IMessageSocket> ConnectAsync(Uri uri, CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await ws.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
        }
        catch
        {
            ws.Dispose();
            throw;
        }
        return new ClientWebSocketAdapter(ws);
    }
}

internal sealed class ClientWebSocketAdapter(ClientWebSocket ws) : IMessageSocket
{
    private readonly SemaphoreSlim _send = new(1, 1);

    public Task SendTextAsync(string text, CancellationToken ct = default) =>
        SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, ct);

    public Task SendBinaryAsync(byte[] data, CancellationToken ct = default) =>
        SendAsync(data, WebSocketMessageType.Binary, ct);

    private async Task SendAsync(byte[] bytes, WebSocketMessageType type, CancellationToken ct)
    {
        await _send.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ws.SendAsync(bytes, type, true, ct).ConfigureAwait(false);
        }
        finally
        {
            _send.Release();
        }
    }

    public async Task<SocketMessage?> ReceiveAsync(CancellationToken ct = default)
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult r;
            try
            {
                r = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                return null;
            }
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (!r.EndOfMessage) continue;
            return r.MessageType == WebSocketMessageType.Text
                ? new SocketMessage.Text(Encoding.UTF8.GetString(ms.ToArray()))
                : new SocketMessage.Binary(ms.ToArray());
        }
    }

    public async Task CloseAsync()
    {
        try
        {
            if (ws.State == WebSocketState.Open)
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false);
        }
        catch (WebSocketException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
        ws.Dispose();
    }
}

/// <summary>Two connected ends in memory, for tests and for running the shell against a fake engine.</summary>
public sealed class InMemorySocket : IMessageSocket
{
    private readonly Channel<SocketMessage> _inbox = Channel.CreateUnbounded<SocketMessage>();
    private InMemorySocket? _peer;
    private bool _closed;

    public static (InMemorySocket Client, InMemorySocket Server) Pair()
    {
        var a = new InMemorySocket();
        var b = new InMemorySocket();
        a._peer = b;
        b._peer = a;
        return (a, b);
    }

    public bool IsClosed => _closed;

    public Task SendTextAsync(string text, CancellationToken ct = default) => Deliver(new SocketMessage.Text(text));

    public Task SendBinaryAsync(byte[] data, CancellationToken ct = default) => Deliver(new SocketMessage.Binary(data));

    private Task Deliver(SocketMessage m)
    {
        if (_closed || _peer is null || _peer._closed) throw new IOException("The socket is closed.");
        _peer._inbox.Writer.TryWrite(m);
        return Task.CompletedTask;
    }

    public async Task<SocketMessage?> ReceiveAsync(CancellationToken ct = default)
    {
        try
        {
            return await _inbox.Reader.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    public Task CloseAsync()
    {
        if (_closed) return Task.CompletedTask;
        _closed = true;
        _inbox.Writer.TryComplete();
        _peer?._inbox.Writer.TryComplete();
        if (_peer is not null) _peer._closed = true;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => new(CloseAsync());
}
