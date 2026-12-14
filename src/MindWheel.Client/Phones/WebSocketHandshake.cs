using System.Security.Cryptography;
using System.Text;

namespace MindWheel.Client.Phones;

/// <summary>An HTTP request line and headers, as read before a WebSocket upgrade.</summary>
public sealed record HttpRequestHead(string Method, string Path, IReadOnlyDictionary<string, string> Headers)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

    public bool IsWebSocketUpgrade =>
        Method == "GET" && Header("Upgrade")?.Equals("websocket", StringComparison.OrdinalIgnoreCase) == true && Header("Sec-WebSocket-Key") is { Length: > 0 };
}

/// <summary>The server side of the WebSocket opening handshake (RFC 6455 §4.2), for the phones' TLS front.</summary>
public static class WebSocketHandshake
{
    private const string Guid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private const int MaxHead = 16 * 1024;

    public static string AcceptKey(string key) => Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key.Trim() + Guid)));

    /// <summary>Reads up to the blank line, one byte at a time so nothing after the head is consumed. Null when it isn't HTTP.</summary>
    public static async Task<HttpRequestHead?> ReadRequestAsync(Stream stream, CancellationToken ct)
    {
        var bytes = new List<byte>(1024);
        var one = new byte[1];
        while (bytes.Count < MaxHead)
        {
            var n = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (n == 0) return null;
            bytes.Add(one[0]);
            var c = bytes.Count;
            if (c >= 4 && bytes[c - 4] == '\r' && bytes[c - 3] == '\n' && bytes[c - 2] == '\r' && bytes[c - 1] == '\n') break;
        }
        return Parse(Encoding.ASCII.GetString(bytes.ToArray()));
    }

    public static HttpRequestHead? Parse(string head)
    {
        var lines = head.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 3 || !first[2].StartsWith("HTTP/", StringComparison.Ordinal)) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            headers[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        return new HttpRequestHead(first[0], first[1], headers);
    }

    public static Task WriteAcceptAsync(Stream stream, string key, CancellationToken ct) =>
        WriteAsync(stream, $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {AcceptKey(key)}\r\n\r\n", ct);

    public static Task WriteRejectAsync(Stream stream, int status, string reason, CancellationToken ct) =>
        WriteAsync(stream, $"HTTP/1.1 {status} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct);

    private static async Task WriteAsync(Stream stream, string text, CancellationToken ct)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(text), ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }
}
