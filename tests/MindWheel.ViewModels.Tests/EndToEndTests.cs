using MindWheel.Client.Connection;
using MindWheel.Client.Engine;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.Tests.Shared;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Plan;
using MindWheel.ViewModels.Shell;

namespace MindWheel.ViewModels.Tests;

/// <summary>The window over the real connection, RPC channel and platform dispatcher, against an engine in memory.</summary>
public class EndToEndTests
{
    private sealed class Env : IEngineEnvironment
    {
        public string EngineJsonPath => "engine.json";
        public string EngineExecutablePath => "mindwheel-engine.exe";
        public int CurrentProcessId => 1;
        public string? ReadAllText(string path) => """{"port": 50000, "token": "secret", "pid": 7, "version": 1}""";
        public bool FileExists(string path) => true;
        public bool IsProcessRunning(int pid) => pid == 7;
        public bool PortAnswers(int port) => true;
        public int StartEngine(string executable, IReadOnlyList<string> arguments) => 7;
        public Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class NoServices : IPlatformServices
    {
        public IPlatformEvents? Events { get; set; }
        public Task StartSpeechAsync(SpeechOptions options, CancellationToken ct = default) => throw new PlatformUnavailableException("No microphone.");
        public Task StopSpeechAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SpeakAsync(SpeakRequest request, CancellationToken ct = default) { Events?.SpeakDone(request.Id, false); return Task.CompletedTask; }
        public Task StopSpeakingAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<VoiceInfo>>([]);
        public Task SetAudioCaptureAsync(CaptureSource source, bool on, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> ReadScreenTextAsync(string? display, CancellationToken ct = default) => Task.FromResult("");
        public Task NotifyAsync(NotifyRequest request, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> PickFolderAsync(string title, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task OpenAsync(string target, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < end) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task TheWindowComesUpAndServesTheEngine()
    {
        var engine = new FakeEngine();
        engine.On("desktop.state", _ => Wire.Of(("mode", "plan"), ("needsYou", 1)));
        engine.On("app.structure", _ => Wire.ParseObject("""{"modes":[{"id":"plan","sections":[{"id":"today","title":"Today"}]},{"id":"build","sections":[{"id":"overview"}]}]}"""));
        engine.On("settings.get", _ => Wire.Of(("value", true)));
        engine.On("action.run", p => Wire.Of(("status", "done"), ("speech", ""), ("data", Wire.ParseObject("""{"day":"2026-11-23","today":[{"item":0,"text":"Ship it"}]}"""))));
        var connection = new EngineConnection(new EngineLocator(new Env()), new FakeConnector(engine));
        _ = new PlatformServiceDispatcher(new NoServices(), connection.Rpc);
        var shell = new ShellViewModel(connection.Rpc, connection.Rpc.Events, new InlineDispatcher(), new FakeDialogs(), connection);
        connection.Start();

        await Until(() => shell.Page is TodayViewModel { HasLoaded: true });
        Assert.Equal("Ship it", ((TodayViewModel)shell.Page!).Today.Single().Text);
        Assert.Equal(1, shell.NeedsYouTotal);

        var speak = await engine.CallShellAsync("platform.speak", Wire.Of(("text", "Hello"), ("id", "u1")));
        Assert.IsType<RemoteMessage.Response>(speak);
        await engine.WaitForAsync(() => engine.Events.FirstOrDefault(e => e.Name == "platform.speak.done"));
        var mic = Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.speech.start", Wire.Of(("mode", "dictation"))));
        Assert.Equal(ErrorCodes.Unavailable, mic.Code);

        await engine.DropAsync();
        await Until(() => engine.Connections >= 2 && shell.IsConnected);
        await connection.StopAsync();
        Assert.False(shell.IsConnected);
    }
}
