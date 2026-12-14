using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Transport;
using MindWheel.Tests.Shared;

namespace MindWheel.Client.Tests;

internal sealed class RecordingServices : IPlatformServices
{
    public IPlatformEvents? Events { get; set; }
    public List<string> Calls { get; } = [];
    public SpeechOptions? Speech;
    public SpeakRequest? Spoken;
    public (CaptureSource, bool)? Capture;
    public NotifyRequest? Notified;
    public string? Opened;
    public string? FolderToPick = "C:\\Code\\app";
    public bool NoScreen;

    public Task StartSpeechAsync(SpeechOptions options, CancellationToken ct = default) { Calls.Add("speech.start"); Speech = options; return Task.CompletedTask; }
    public Task StopSpeechAsync(CancellationToken ct = default) { Calls.Add("speech.stop"); return Task.CompletedTask; }
    public Task SpeakAsync(SpeakRequest request, CancellationToken ct = default) { Calls.Add("speak"); Spoken = request; return Task.CompletedTask; }
    public Task StopSpeakingAsync(CancellationToken ct = default) { Calls.Add("speak.stop"); return Task.CompletedTask; }
    public Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<VoiceInfo>>([new VoiceInfo("v1", "Microsoft Helle", "da-DK", false), new VoiceInfo("v2", "Aria (Natural)", "en-US", true)]);
    public Task SetAudioCaptureAsync(CaptureSource source, bool on, CancellationToken ct = default) { Capture = (source, on); return Task.CompletedTask; }
    public Task<string> ReadScreenTextAsync(string? display, CancellationToken ct = default) =>
        NoScreen ? throw new PlatformUnavailableException("No screen capture on this PC.") : Task.FromResult("Quarterly plan");
    public Task NotifyAsync(NotifyRequest request, CancellationToken ct = default) { Notified = request; return Task.CompletedTask; }
    public Task<string?> PickFolderAsync(string title, CancellationToken ct = default) => Task.FromResult(FolderToPick);
    public Task OpenAsync(string target, CancellationToken ct = default) { Opened = target; return Task.CompletedTask; }
}

public class PlatformDispatcherTests
{
    private static (FakeEngine Engine, RecordingServices Services) Open()
    {
        var engine = new FakeEngine();
        var (client, server) = InMemorySocket.Pair();
        engine.Attach(server);
        var rpc = new RpcChannel();
        _ = rpc.RunAsync(client, CancellationToken.None);
        var services = new RecordingServices();
        _ = new PlatformServiceDispatcher(services, rpc);
        return (engine, services);
    }

    private static JsonObject Result(RemoteMessage m) => (JsonObject)Assert.IsType<RemoteMessage.Response>(m).Result!;

    [Fact]
    public async Task SpeechStartPassesItsOptions()
    {
        var (engine, s) = Open();
        Result(await engine.CallShellAsync("platform.speech.start", Wire.Of(("language", "da-DK"), ("mode", "conversation"), ("aec", true))));
        Assert.Equal(new SpeechOptions("da-DK", SpeechMode.Conversation, true), s.Speech);
        var bad = Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speech.start", Wire.Of(("mode", "shouting"))));
        Assert.Equal(ErrorCodes.BadParams, bad.Code);
    }

    [Fact]
    public async Task SpeakNeedsTextAndId()
    {
        var (engine, s) = Open();
        Result(await engine.CallShellAsync("platform.speak", Wire.Of(("text", "Hej"), ("id", "u1"), ("rate", 1.2), ("voice", "v1"))));
        Assert.Equal(new SpeakRequest("u1", "Hej", "v1", 1.2), s.Spoken);
        Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speak", Wire.Of(("text", "Hej"))));
        Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speak", Wire.Of(("id", "u2"))));
    }

    [Fact]
    public async Task VoicesComeBackInTheirShape()
    {
        var (engine, _) = Open();
        var voices = Result(await engine.CallShellAsync("platform.voices", new JsonObject())).Objects("voices");
        Assert.Equal(2, voices.Count);
        Assert.True(voices[1].Bool("natural"));
        Assert.Equal("da-DK", voices[0].Str("language"));
    }

    [Fact]
    public async Task OtherServices()
    {
        var (engine, s) = Open();
        Result(await engine.CallShellAsync("platform.audio.capture", Wire.Of(("source", "system"), ("on", true))));
        Assert.Equal((CaptureSource.System, true), s.Capture);
        Assert.Equal("Quarterly plan", Result(await engine.CallShellAsync("platform.screen.text", new JsonObject())).Str("text"));
        Result(await engine.CallShellAsync("platform.notify", Wire.Of(("title", "Factory"), ("body", "Needs you"), ("action", "factory:f1"))));
        Assert.Equal("factory:f1", s.Notified!.Action);
        Assert.Equal("C:\\Code\\app", Result(await engine.CallShellAsync("platform.pickFolder", Wire.Of(("title", "Pick")))).Str("path"));
        s.FolderToPick = null;
        Assert.True(Result(await engine.CallShellAsync("platform.pickFolder", new JsonObject())).Bool("cancelled"));
        Result(await engine.CallShellAsync("platform.open", Wire.Of(("url", "https://example.com"))));
        Assert.Equal("https://example.com", s.Opened);
    }

    [Fact]
    public async Task UnavailableAndUnknownAreDistinct()
    {
        var (engine, s) = Open();
        s.NoScreen = true;
        Assert.Equal(ErrorCodes.Unavailable, Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.screen.text", new JsonObject())).Code);
        Assert.Equal(ErrorCodes.UnknownMethod, Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.teleport", new JsonObject())).Code);
    }

    [Fact]
    public async Task ServiceCallbacksBecomeEvents()
    {
        var (engine, s) = Open();
        await engine.CallShellAsync("platform.voices", new JsonObject());
        s.Events!.SpeechPartial("hel");
        s.Events.SpeechFinal("hello");
        s.Events.SpeakDone("u1", true);
        s.Events.Transcript(CaptureSource.Microphone, "We agreed", true, DateTimeOffset.Parse("2026-11-23T10:00:00Z"));
        s.Events.NotificationClicked("factory:f1");
        await engine.WaitForAsync(() => engine.Events.Count >= 5 ? "ok" : null);
        var events = engine.Events.ToList();
        Assert.Equal(["platform.speech.partial", "platform.speech.final", "platform.speak.done", "platform.transcript", "platform.notify.clicked"], events.Select(e => e.Name));
        Assert.True(events[2].Data.Bool("interrupted"));
        Assert.Equal("microphone", events[3].Data.Str("source"));
        Assert.StartsWith("2026-11-23T10:00:00", events[3].Data.Str("at"));
    }

    [Fact]
    public void MissingServicesAreListed()
    {
        Assert.Equal(["platform.camera"], PlatformServiceDispatcher.Missing(["platform.speak", "speech.start", "platform.camera"]));
    }
}
