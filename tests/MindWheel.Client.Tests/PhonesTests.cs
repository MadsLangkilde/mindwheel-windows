using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using MindWheel.Client.Engine;
using MindWheel.Client.Json;
using MindWheel.Client.Phones;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Transport;
using MindWheel.Tests.Shared;

namespace MindWheel.Client.Tests;

/// <summary>An engine's <c>/phone</c> endpoint on loopback: checks the bearer token and echoes what it gets, prefixed.</summary>
internal sealed class FakePhoneEndpoint : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    public HttpRequestHead? LastRequest;
    public int Accepted;
    public string Token = "secret";
    public TaskCompletionSource ClosedByPhone { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public WebSocket? Socket;

    public FakePhoneEndpoint()
    {
        _listener.Start();
        _ = LoopAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    private async Task LoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); } catch { return; }
            _ = Task.Run(async () =>
            {
                var stream = c.GetStream();
                var head = await WebSocketHandshake.ReadRequestAsync(stream, _cts.Token);
                LastRequest = head;
                if (head is null || head.Path != "/phone" || head.Header("Authorization") != "Bearer " + Token)
                {
                    await WebSocketHandshake.WriteRejectAsync(stream, 401, "Unauthorized", _cts.Token);
                    c.Dispose();
                    return;
                }
                await WebSocketHandshake.WriteAcceptAsync(stream, head.Header("Sec-WebSocket-Key")!, _cts.Token);
                Interlocked.Increment(ref Accepted);
                var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
                Socket = ws;
                var buffer = new byte[65536];
                while (true)
                {
                    WebSocketReceiveResult r;
                    try { r = await ws.ReceiveAsync(buffer, _cts.Token); } catch { return; }
                    if (r.MessageType == WebSocketMessageType.Close)
                    {
                        ClosedByPhone.TrySetResult();
                        try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); } catch { }
                        return;
                    }
                    var reply = r.MessageType == WebSocketMessageType.Text
                        ? Encoding.UTF8.GetBytes("engine:" + Encoding.UTF8.GetString(buffer, 0, r.Count))
                        : buffer[..r.Count].Reverse().ToArray();
                    await ws.SendAsync(reply, r.MessageType, true, _cts.Token);
                }
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        await Task.CompletedTask;
    }
}

public class PhonesTests
{
    private static async Task<ClientWebSocket> PhoneAsync(int port, bool tls = false, string? fingerprint = null)
    {
        var ws = new ClientWebSocket();
        if (tls)
            ws.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert is not null && PhoneCertificates.Fingerprint(new System.Security.Cryptography.X509Certificates.X509Certificate2(cert)) == fingerprint;
        await ws.ConnectAsync(new Uri($"{(tls ? "wss" : "ws")}://127.0.0.1:{port}/"), new CancellationTokenSource(5000).Token);
        return ws;
    }

    private static async Task<(WebSocketMessageType Type, byte[] Data)> ReceiveAsync(WebSocket ws)
    {
        var buffer = new byte[65536];
        var r = await ws.ReceiveAsync(buffer, new CancellationTokenSource(5000).Token);
        return (r.MessageType, buffer[..r.Count]);
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    [Fact]
    public void HandshakeFollowsTheRfc()
    {
        Assert.Equal("s3pPLMBiTxaQ9kYGzzhZRbK+xOo=", WebSocketHandshake.AcceptKey("dGhlIHNhbXBsZSBub25jZQ=="));
        var head = WebSocketHandshake.Parse("GET /x HTTP/1.1\r\nHost: a\r\nUpgrade: WebSocket\r\nSec-WebSocket-Key: abc\r\n\r\n")!;
        Assert.True(head.IsWebSocketUpgrade);
        Assert.Equal("/x", head.Path);
        Assert.Null(WebSocketHandshake.Parse("garbage"));
    }

    [Fact]
    public async Task RelaysPhonesToTheEngineWithTheTokenAndClosesTogether()
    {
        await using var endpoint = new FakePhoneEndpoint();
        await using var front = new PhoneFront(() => new EngineInfo(endpoint.Port, "secret", 1, 1), new EphemeralCertificateSource(), useTls: false);
        var fingerprint = await front.ListenAsync(FreePort());
        Assert.Matches("^[0-9a-f]{64}$", fingerprint);
        using var phone = await PhoneAsync(front.Port);
        Assert.Equal("Bearer secret", endpoint.LastRequest!.Header("Authorization"));
        Assert.StartsWith("127.0.0.1:", endpoint.LastRequest.Header("X-MindWheel-Peer"));

        await phone.SendAsync(Encoding.UTF8.GetBytes("""{"id":"1","method":"pair"}"""), WebSocketMessageType.Text, true, CancellationToken.None);
        var text = await ReceiveAsync(phone);
        Assert.Equal(WebSocketMessageType.Text, text.Type);
        Assert.Equal("""engine:{"id":"1","method":"pair"}""", Encoding.UTF8.GetString(text.Data));

        await phone.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, true, CancellationToken.None);
        var bin = await ReceiveAsync(phone);
        Assert.Equal(WebSocketMessageType.Binary, bin.Type);
        Assert.Equal(new byte[] { 3, 2, 1 }, bin.Data);
        Assert.Equal(1, front.Connections);

        await phone.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", new CancellationTokenSource(5000).Token);
        await endpoint.ClosedByPhone.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 0; i < 100 && front.Connections > 0; i++) await Task.Delay(20);
        Assert.Equal(0, front.Connections);
    }

    [Fact]
    public async Task TheEngineClosingClosesThePhone()
    {
        await using var endpoint = new FakePhoneEndpoint();
        await using var front = new PhoneFront(() => new EngineInfo(endpoint.Port, "secret", 1, 1), new EphemeralCertificateSource(), useTls: false);
        await front.ListenAsync(FreePort());
        using var phone = await PhoneAsync(front.Port);
        for (var i = 0; i < 100 && endpoint.Socket is null; i++) await Task.Delay(20);
        await endpoint.Socket!.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "removed", CancellationToken.None);
        var r = await ReceiveAsync(phone);
        Assert.Equal(WebSocketMessageType.Close, r.Type);
    }

    [Fact]
    public async Task AWrongTokenIsRefusedAndThePhoneNeverConnects()
    {
        await using var endpoint = new FakePhoneEndpoint { Token = "other" };
        await using var front = new PhoneFront(() => new EngineInfo(endpoint.Port, "secret", 1, 1), new EphemeralCertificateSource(), useTls: false);
        await front.ListenAsync(FreePort());
        await Assert.ThrowsAnyAsync<WebSocketException>(() => PhoneAsync(front.Port));
        Assert.Equal(0, endpoint.Accepted);
    }

    [Fact]
    public async Task SpeaksTlsWithThePinnedCertificate()
    {
        await using var endpoint = new FakePhoneEndpoint();
        await using var front = new PhoneFront(() => new EngineInfo(endpoint.Port, "secret", 1, 1), new EphemeralCertificateSource());
        var fingerprint = await front.ListenAsync(FreePort());
        using var phone = await PhoneAsync(front.Port, tls: true, fingerprint);
        await phone.SendAsync(Encoding.UTF8.GetBytes("hi"), WebSocketMessageType.Text, true, CancellationToken.None);
        Assert.Equal("engine:hi", Encoding.UTF8.GetString((await ReceiveAsync(phone)).Data));
        await Assert.ThrowsAnyAsync<Exception>(() => PhoneAsync(front.Port, tls: true, fingerprint: "0000"));
    }

    [Fact]
    public async Task ATakenPortIsAnErrorAndStopClosesPhones()
    {
        var taken = new TcpListener(IPAddress.IPv6Any, 0);
        taken.Server.DualMode = true;
        taken.Start();
        var port = ((IPEndPoint)taken.LocalEndpoint).Port;
        await using var endpoint = new FakePhoneEndpoint();
        await using var front = new PhoneFront(() => new EngineInfo(endpoint.Port, "secret", 1, 1), new EphemeralCertificateSource(), useTls: false);
        var e = await Assert.ThrowsAsync<RemoteException>(() => front.ListenAsync(port));
        Assert.Contains($"Port {port} is in use", e.Message);
        taken.Stop();

        await front.ListenAsync(FreePort());
        using var phone = await PhoneAsync(front.Port);
        await front.StopAsync();
        Assert.False(front.IsListening);
        try
        {
            Assert.Equal(WebSocketMessageType.Close, (await ReceiveAsync(phone)).Type);
        }
        catch (WebSocketException)
        {
            // Stopped before the relay began: the connection drops without a close frame.
        }
    }

    [Fact]
    public void AddressesAreOrderedForTheInvite()
    {
        var a = NetworkAddresses.From([
            (IPAddress.Parse("100.101.2.3"), "tail1234.ts.net"), (IPAddress.Parse("8.8.4.4"), null), (IPAddress.Parse("192.168.1.5"), "lan"),
            (IPAddress.Parse("127.0.0.1"), null), (IPAddress.Parse("169.254.1.1"), null), (IPAddress.Parse("10.0.0.2"), null), (IPAddress.IPv6Loopback, null),
        ], "DESK");
        Assert.Equal(["192.168.1.5", "10.0.0.2", "100.101.2.3", "8.8.4.4", "169.254.1.1", "desk.tail1234.ts.net"], a.Addresses);
        Assert.Equal("desk.tail1234.ts.net", a.TailscaleName);
        Assert.True(a.Up);
        Assert.False(NetworkAddresses.From([], "x").Up);
    }
}

internal sealed class FakeGateway : IPhoneGateway
{
    public int? Listening;
    public int Stops;
    public Task<string> ListenAsync(int port, CancellationToken ct = default) { Listening = port; return Task.FromResult("ab12"); }
    public Task StopAsync() { Stops++; Listening = null; return Task.CompletedTask; }
}

internal sealed class FakeNetwork : INetworkInfo
{
    public NetworkAddresses Now = new(["192.168.1.5"], null);
    public event Action<string, bool>? Changed;
    public NetworkAddresses Current() => Now;
    public void Change(string key, bool up) => Changed?.Invoke(key, up);
}

public class DesktopServiceTests
{
    private static (FakeEngine Engine, RecordingServices Services, PlatformServiceDispatcher Dispatcher, FakeGateway Gateway, FakeNetwork Network) Open()
    {
        var engine = new FakeEngine();
        var (client, server) = InMemorySocket.Pair();
        engine.Attach(server);
        var rpc = new RpcChannel();
        _ = rpc.RunAsync(client, CancellationToken.None);
        var services = new RecordingServices();
        var gateway = new FakeGateway();
        var network = new FakeNetwork();
        var d = new PlatformServiceDispatcher(services, rpc, phones: gateway, network: network);
        return (engine, services, d, gateway, network);
    }

    [Fact]
    public async Task PhonesAndNetworkServices()
    {
        var (engine, _, _, gateway, network) = Open();
        var listen = Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.phones.listen", Wire.Of(("port", 7878))));
        Assert.Equal("ab12", ((JsonObject)listen.Result!).Str("fingerprint"));
        Assert.Equal(7878, gateway.Listening);
        Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.phones.listen", new JsonObject()));
        Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.phones.stop", new JsonObject()));
        Assert.Equal(1, gateway.Stops);
        var addr = (JsonObject)Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.network.addresses", new JsonObject())).Result!;
        Assert.Equal(["192.168.1.5"], addr.Strings("addresses"));
        network.Change("10.0.0.2", true);
        var e = await engine.WaitForAsync(() => engine.Events.FirstOrDefault(x => x.Name == "platform.network.changed"));
        Assert.Equal(("10.0.0.2", true), (e.Data.Str("key"), e.Data.Bool("up") == true));
    }

    [Fact]
    public async Task OneOwnerOfTheMicrophone()
    {
        var (engine, services, d, _, _) = Open();
        Assert.True(d.Microphone.TryClaim("voice"));
        var f = Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speech.start", Wire.Of(("mode", "dictation"))));
        Assert.Equal((ErrorCodes.Unavailable, MicrophoneOwner.InUse), (f.Code, f.Message));
        Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.audio.capture", Wire.Of(("source", "microphone"), ("on", true))));
        Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.audio.capture", Wire.Of(("source", "system"), ("on", true))));
        d.Microphone.Release("voice");
        Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.audio.capture", Wire.Of(("source", "both"), ("on", true))));
        Assert.Equal("meeting", d.Microphone.Owner);
        Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speech.start", new JsonObject()));
        Assert.False(d.Microphone.TryClaim("voice"));
        Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.audio.capture", Wire.Of(("source", "both"), ("on", false))));
        Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.speech.start", new JsonObject()));
        Assert.NotNull(services.Speech);
    }

    [Fact]
    public async Task ScreenDisplaysAreChecked()
    {
        var (engine, _, _, _, _) = Open();
        foreach (var ok in new[] { null, "all", "primary", "2" })
            Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.screen.text", Wire.Of(("display", ok))));
        Assert.Equal(ErrorCodes.BadParams, Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.screen.text", Wire.Of(("display", "left")))).Code);
        Assert.Equal([0, 1, 2], DisplaySelection.Parse(null).Indexes(3));
        Assert.Equal([0], DisplaySelection.Parse("primary").Indexes(3));
        Assert.Equal([1], DisplaySelection.Parse("2").Indexes(3));
        Assert.Throws<RemoteException>(() => DisplaySelection.Parse("4").Indexes(3));
    }

    [Fact]
    public void ToastActionsAndStatusShapes()
    {
        Assert.Equal(new ToastAction("session", "s:1"), ToastAction.Parse("session:s:1"));
        Assert.Equal(new ToastAction("review", null), ToastAction.Parse("review"));
        Assert.Null(ToastAction.Parse(" "));

        var s = RemoteStatus.Parse(Wire.ParseObject("""
            {"enabled":true,"status":"running","port":7878,"fingerprint":"ab","addresses":["192.168.1.5"],
             "pairing":{"code":"123456","expires":"2026-11-23T10:10:00Z","invite":null},"outcome":{"paired":"Pixel 10"},
             "devices":[{"id":"d1","name":"Pixel 10","platform":"android","paired":"2026-11-23T10:00:00Z","connected":true,"push":false}]}
            """)!);
        Assert.Equal("123456", s.Pairing!.Code);
        Assert.Null(s.Pairing.InviteUrl);
        Assert.Equal("Pixel 10", s.Paired);
        Assert.True(s.Devices[0].Connected);

        var t = DesktopTools.Parse(Wire.ParseObject("""
            {"claude":{"found":true,"path":"C:\\c.exe","signedIn":false},"git":{"found":false,"problem":"Install Git for Windows."},
             "python":{"found":true},"plugin":{"found":true,"path":"p"},"knowledgeBase":{"path":"C:\\kb","loaded":true},"ready":false}
            """)!);
        Assert.False(t.Claude.Ok);
        Assert.Contains("signed in", t.Claude.Detail);
        Assert.Equal("Install Git for Windows.", t.Git.Detail);
        Assert.Equal(5, t.All.Count);
        Assert.Equal("This isn't available on Windows yet.", new RemoteException(ErrorCodes.Unavailable, "").UserMessage());
        Assert.Equal("Meetings run on the Mac.", new RemoteException(ErrorCodes.Unavailable, "Meetings run on the Mac.").UserMessage());
    }
}
