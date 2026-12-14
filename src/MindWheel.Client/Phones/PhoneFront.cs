using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MindWheel.Client.Engine;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Phones;

/// <summary>The phones' listener the engine asks for (<c>platform.phones.listen</c> / <c>platform.phones.stop</c>).</summary>
public interface IPhoneGateway
{
    /// <summary>Listens on <paramref name="port"/>; the certificate's fingerprint (SHA-256 of its DER bytes, lower-case hex).</summary>
    Task<string> ListenAsync(int port, CancellationToken ct = default);
    Task StopAsync();
}

/// <summary>Where the TLS front's certificate comes from: on Windows the user's certificate store, in tests a new one.</summary>
public interface ICertificateSource
{
    X509Certificate2 GetOrCreate();
}

public static class PhoneCertificates
{
    public const string Subject = "CN=MindWheel";

    /// <summary>A self-signed ECDSA P-256 certificate, CN MindWheel, valid 10 years.</summary>
    public static X509Certificate2 CreateSelfSigned(ECDsa key)
    {
        var req = new CertificateRequest(Subject, key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var now = DateTimeOffset.UtcNow.AddDays(-1);
        return req.CreateSelfSigned(now, now.AddYears(10));
    }

    public static string Fingerprint(X509Certificate2 cert) => Convert.ToHexStringLower(SHA256.HashData(cert.RawData));
}

/// <summary>A certificate made on the spot and kept in memory (tests, and machines without a certificate store).</summary>
public sealed class EphemeralCertificateSource : ICertificateSource
{
    private X509Certificate2? _cert;

    public X509Certificate2 GetOrCreate()
    {
        if (_cert is not null) return _cert;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var made = PhoneCertificates.CreateSelfSigned(key);
        // A round trip through PKCS#12 gives a key SslStream can use on every platform.
        _cert = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12, "mindwheel"), "mindwheel");
        return _cert;
    }
}

/// <summary>
/// The shell's TLS front for phones (engine-host.md, Phones on Windows): listens on all interfaces, completes TLS and
/// each phone's WebSocket upgrade, opens <c>ws://127.0.0.1:&lt;engine port&gt;/phone</c> with the engine's token, and
/// relays every message unchanged both ways until either side closes, when it closes the other.
/// </summary>
public sealed class PhoneFront : IPhoneGateway, IAsyncDisposable
{
    private readonly Func<EngineInfo?> _engine;
    private readonly ICertificateSource _certificates;
    private readonly bool _useTls;
    private readonly ConcurrentDictionary<int, PhoneLink> _links = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private int _nextLink;

    /// <param name="engine">The engine phones go to: its port and token.</param>
    /// <param name="useTls">False only for tests: phones speak plain WebSocket.</param>
    public PhoneFront(Func<EngineInfo?> engine, ICertificateSource certificates, bool useTls = true)
    {
        _engine = engine;
        _certificates = certificates;
        _useTls = useTls;
    }

    public int Port { get; private set; }
    public bool IsListening => _listener is not null;
    public int Connections => _links.Count;
    public event Action<string>? Problem;

    public async Task<string> ListenAsync(int port, CancellationToken ct = default)
    {
        var cert = _certificates.GetOrCreate();
        if (IsListening && Port == port) return PhoneCertificates.Fingerprint(cert);
        await StopAsync().ConfigureAwait(false);
        var listener = new TcpListener(IPAddress.IPv6Any, port);
        listener.Server.DualMode = true;
        try
        {
            listener.Start();
        }
        catch (SocketException e)
        {
            throw new RemoteException(ErrorCodes.Failed, $"Port {port} is in use on this PC, so phones can't connect there ({e.SocketErrorCode}). Pick another port in Settings → Phones.");
        }
        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _ = AcceptLoopAsync(listener, cert, _cts.Token);
        return PhoneCertificates.Fingerprint(cert);
    }

    public async Task StopAsync()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _listener = null;
        foreach (var link in _links.Values) await link.CloseAsync().ConfigureAwait(false);
        _links.Clear();
    }

    private async Task AcceptLoopAsync(TcpListener listener, X509Certificate2 cert, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return;
            }
            _ = Task.Run(() => HandleAsync(client, cert, ct), ct);
        }
    }

    private async Task HandleAsync(TcpClient client, X509Certificate2 cert, CancellationToken ct)
    {
        var peer = client.Client.RemoteEndPoint is IPEndPoint ep
            ? new IPEndPoint(ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address, ep.Port).ToString()
            : "phone";
        Stream stream = client.GetStream();
        WebSocket? phone = null;
        ClientWebSocket? engine = null;
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshake.CancelAfter(TimeSpan.FromSeconds(15));
            if (_useTls)
            {
                var ssl = new SslStream(stream, false);
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13,
                }, handshake.Token).ConfigureAwait(false);
                stream = ssl;
            }
            var head = await WebSocketHandshake.ReadRequestAsync(stream, handshake.Token).ConfigureAwait(false);
            if (head is null || !head.IsWebSocketUpgrade)
            {
                await WebSocketHandshake.WriteRejectAsync(stream, 400, "Bad Request", ct).ConfigureAwait(false);
                return;
            }
            var info = _engine();
            if (info is null)
            {
                await WebSocketHandshake.WriteRejectAsync(stream, 503, "Service Unavailable", ct).ConfigureAwait(false);
                return;
            }
            engine = new ClientWebSocket();
            engine.Options.SetRequestHeader("Authorization", "Bearer " + info.Token);
            engine.Options.SetRequestHeader("X-MindWheel-Peer", peer);
            engine.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);
            try
            {
                await engine.ConnectAsync(new Uri($"ws://127.0.0.1:{info.Port}/phone"), handshake.Token).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Problem?.Invoke($"Couldn't forward {peer} to the engine: {e.Message}");
                await WebSocketHandshake.WriteRejectAsync(stream, 503, "Service Unavailable", ct).ConfigureAwait(false);
                return;
            }
            await WebSocketHandshake.WriteAcceptAsync(stream, head.Header("Sec-WebSocket-Key")!, ct).ConfigureAwait(false);
            phone = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(30) });
            var link = new PhoneLink(phone, engine);
            var id = Interlocked.Increment(ref _nextLink);
            _links[id] = link;
            try
            {
                await WebSocketRelay.RunAsync(phone, engine, ct).ConfigureAwait(false);
            }
            finally
            {
                _links.TryRemove(id, out _);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Problem?.Invoke($"A phone connection from {peer} failed: {e.Message}");
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            phone?.Dispose();
            engine?.Dispose();
            stream.Dispose();
            client.Dispose();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private sealed class PhoneLink(WebSocket phone, WebSocket engine)
    {
        public Task CloseAsync() => Task.WhenAll(WebSocketRelay.CloseAsync(phone), WebSocketRelay.CloseAsync(engine));
    }
}

/// <summary>Relays messages between two WebSockets, frame by frame and unchanged; when one side closes, so does the other.</summary>
public static class WebSocketRelay
{
    public static async Task RunAsync(WebSocket a, WebSocket b, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var ab = PumpAsync(a, b, cts.Token);
        var ba = PumpAsync(b, a, cts.Token);
        var first = await Task.WhenAny(ab, ba).ConfigureAwait(false);
        var status = await first.ConfigureAwait(false);
        await Task.WhenAll(CloseAsync(a, status), CloseAsync(b, status)).ConfigureAwait(false);
        cts.Cancel();
        try
        {
            await Task.WhenAll(ab, ba).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The other pump stops with the closed socket.
        }
    }

    /// <summary>Copies until <paramref name="from"/> closes or fails; the close status it got, if any.</summary>
    private static async Task<(WebSocketCloseStatus Status, string? Description)> PumpAsync(WebSocket from, WebSocket to, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (true)
            {
                var r = await from.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                if (r.MessageType == WebSocketMessageType.Close)
                    return (from.CloseStatus ?? WebSocketCloseStatus.NormalClosure, from.CloseStatusDescription);
                await to.SendAsync(new ArraySegment<byte>(buffer, 0, r.Count), r.MessageType, r.EndOfMessage, ct).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            return (WebSocketCloseStatus.EndpointUnavailable, null);
        }
    }

    private static Task CloseAsync(WebSocket ws, (WebSocketCloseStatus Status, string? Description) why) => CloseAsync(ws, why.Status, why.Description);

    public static async Task CloseAsync(WebSocket ws, WebSocketCloseStatus status = WebSocketCloseStatus.NormalClosure, string? description = null)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                await ws.CloseOutputAsync(status == WebSocketCloseStatus.Empty ? WebSocketCloseStatus.NormalClosure : status, description, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            ws.Abort();
        }
    }
}
