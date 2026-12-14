using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Transport;
using MindWheel.Tests.Shared;

namespace MindWheel.Client.Tests;

public class RpcChannelTests
{
    private static (RpcChannel Rpc, FakeEngine Engine, Task Run, CancellationTokenSource Cts) Open(TimeSpan? timeout = null)
    {
        var engine = new FakeEngine();
        var (client, server) = InMemorySocket.Pair();
        engine.Attach(server);
        var rpc = new RpcChannel(timeout);
        var cts = new CancellationTokenSource();
        var run = rpc.RunAsync(client, cts.Token);
        return (rpc, engine, run, cts);
    }

    [Fact]
    public async Task CallGetsItsAnswer()
    {
        var (rpc, engine, _, _) = Open();
        engine.On("entry.get", p => Wire.Of(("id", p.Str("id")), ("body", "Hello")));
        var r = await rpc.CallAsync("entry.get", Wire.Of(("id", "x")));
        Assert.Equal("Hello", r.Str("body"));
        Assert.StartsWith("d", engine.Requests.Single(q => q.Method == "entry.get").Id);
    }

    [Fact]
    public async Task FailureBecomesRemoteException()
    {
        var (rpc, engine, _, _) = Open();
        engine.On("entry.get", _ => throw new RemoteException(ErrorCodes.NotFound, "No such entry."));
        var e = await Assert.ThrowsAsync<RemoteException>(() => rpc.CallAsync("entry.get"));
        Assert.Equal(ErrorCodes.NotFound, e.Code);
        Assert.Equal("No such entry.", e.UserMessage());
        var u = await Assert.ThrowsAsync<RemoteException>(() => rpc.CallAsync("nope"));
        Assert.True(u.IsUnknownMethod);
        Assert.Contains("Update MindWheel", u.UserMessage());
    }

    [Fact]
    public async Task ManyCallsAtOnceGetTheirOwnAnswers()
    {
        var (rpc, engine, _, _) = Open();
        engine.On("echo", p => Wire.Of(("n", p.Int("n"))));
        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(i => rpc.CallAsync("echo", Wire.Of(("n", i)))));
        Assert.Equal(Enumerable.Range(0, 50), results.Select(r => r.Int("n")!.Value));
        Assert.Equal(0, rpc.PendingCount);
    }

    [Fact]
    public async Task UnansweredCallTimesOut()
    {
        var (rpc, engine, _, _) = Open(TimeSpan.FromMilliseconds(100));
        engine.Silent.Add("slow");
        var e = await Assert.ThrowsAsync<RemoteException>(() => rpc.CallAsync("slow"));
        Assert.Equal(ErrorCodes.Timeout, e.Code);
        Assert.Equal(0, rpc.PendingCount);
    }

    [Fact]
    public async Task DroppedSocketFailsWaitingCallsAtOnce()
    {
        var (rpc, engine, run, _) = Open(TimeSpan.FromSeconds(30));
        engine.Silent.Add("slow");
        var call = rpc.CallAsync("slow");
        await engine.WaitForAsync(() => engine.Requests.FirstOrDefault(r => r.Method == "slow"));
        await engine.DropAsync();
        var e = await Assert.ThrowsAsync<RemoteException>(() => call);
        Assert.Equal(ErrorCodes.Offline, e.Code);
        await run;
        Assert.False(rpc.IsOpen);
        var offline = await Assert.ThrowsAsync<RemoteException>(() => rpc.CallAsync("x"));
        Assert.Equal(ErrorCodes.Offline, offline.Code);
    }

    [Fact]
    public async Task EventsReachSubscribersByNameAndPrefix()
    {
        var (rpc, engine, _, _) = Open();
        var got = new List<string>();
        var done = new TaskCompletionSource();
        using var a = rpc.Events.Subscribe("session.changed", e => got.Add("exact:" + e.Data.Str("id")));
        using var b = rpc.Events.Subscribe("voice.*", e => got.Add("prefix:" + e.Name));
        using var c = rpc.Events.Subscribe("index.changed", _ => done.TrySetResult());
        rpc.Events.Subscribe("*", _ => throw new InvalidOperationException("handler bug"));
        await engine.SendEventAsync("session.changed", Wire.Of(("id", "s1")));
        await engine.SendEventAsync("voice.sentence", Wire.Of(("text", "Hi")));
        await engine.SendEventAsync("voiceless", new JsonObject());
        await engine.SendEventAsync("index.changed", new JsonObject());
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["exact:s1", "prefix:voice.sentence"], got);
    }

    [Fact]
    public async Task EngineRequestsAreAnswered()
    {
        var (rpc, engine, _, _) = Open();
        rpc.RequestHandler = (method, p, _) => method switch
        {
            "platform.voices" => Task.FromResult<JsonNode?>(Wire.Of(("voices", new JsonArray()))),
            "platform.speak" => throw new RemoteException(ErrorCodes.BadParams, "text is needed."),
            _ => throw new InvalidOperationException("boom"),
        };
        Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.voices", new JsonObject()));
        var bad = Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speak", new JsonObject()));
        Assert.Equal(ErrorCodes.BadParams, bad.Code);
        var failed = Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.open", new JsonObject()));
        Assert.Equal(ErrorCodes.Failed, failed.Code);
    }

    [Fact]
    public async Task WithoutAHandlerServicesAreUnavailable()
    {
        var (_, engine, _, _) = Open();
        var f = Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speak", new JsonObject()));
        Assert.Equal(ErrorCodes.Unavailable, f.Code);
    }

    [Fact]
    public async Task EngineRequestDoesNotBlockReplies()
    {
        var (rpc, engine, _, _) = Open();
        var release = new TaskCompletionSource();
        rpc.RequestHandler = async (_, _, _) =>
        {
            await release.Task;
            return new JsonObject();
        };
        engine.On("ping", _ => Wire.Of(("pong", true)));
        var shellCall = engine.CallShellAsync("platform.speech.start", new JsonObject());
        Assert.True((await rpc.CallAsync("ping")).Bool("pong"));
        release.SetResult();
        Assert.IsType<RemoteMessage.Response>(await shellCall);
    }

    [Fact]
    public async Task BinaryFramesTravelBothWays()
    {
        var (rpc, engine, _, _) = Open();
        var got = new TaskCompletionSource<BinaryFrame>();
        rpc.FrameReceived += f => got.TrySetResult(f);
        await engine.SendFrameAsync(BinaryFrame.Voice("c", 1, [9, 9], "pcm24k"));
        Assert.Equal(new byte[] { 9, 9 }, (await got.Task.WaitAsync(TimeSpan.FromSeconds(5))).Payload);
        Assert.True(await rpc.SendFrameAsync(BinaryFrame.Voice("c", 2, [1])));
        var f = await engine.WaitForAsync(() => engine.Frames.FirstOrDefault());
        Assert.Equal(2, f.Seq);
    }

    [Fact]
    public async Task ShellEventsReachTheEngine()
    {
        var (rpc, engine, _, _) = Open();
        Assert.True(await rpc.SendEventAsync("platform.speech.final", Wire.Of(("text", "hello"))));
        var e = await engine.WaitForAsync(() => engine.Events.FirstOrDefault());
        Assert.Equal("hello", e.Data.Str("text"));
    }
}
