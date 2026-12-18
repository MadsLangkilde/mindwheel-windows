using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MindWheel.Client.Connection;
using MindWheel.Client.Engine;
using MindWheel.Client.Phones;
using MindWheel.Client.Platform;
using MindWheel.Client.Structure;
using MindWheel.Client.Rpc;
using MindWheel.Client.Transport;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.Integration.Tests;

/// <summary>Runs only when <c>MINDWHEEL_ENGINE</c> points at a built <c>mindwheel-engine</c>.</summary>
public sealed class EngineFactAttribute : FactAttribute
{
    public EngineFactAttribute()
    {
        if (EngineFixture.Binary is null) Skip = "Set MINDWHEEL_ENGINE to a built mindwheel-engine to run the integration tests.";
    }
}

/// <summary>
/// The real engine on a throwaway knowledge base and data folder (as engine/scripts/smoke.sh), started by the shell's
/// own engine locator, and the shell's real connection, RPC channel and platform dispatcher talking to it.
/// </summary>
public sealed class EngineFixture : IAsyncDisposable
{
    public static string? Binary => System.Environment.GetEnvironmentVariable("MINDWHEEL_ENGINE") is { Length: > 0 } p && File.Exists(p) ? p : null;

    public string Root { get; } = Directory.CreateTempSubdirectory("mindwheel-it-").FullName;
    public string Kb => Path.Combine(Root, "kb");
    public string Data => Path.Combine(Root, "data");
    public string EngineJson => Path.Combine(Data, "engine.json");
    public const string SeededDelivery = "seed0apk01";
    /// <summary>The engine's home folder: isolated, so it finds the stub <c>claude</c> and never the user's own.</summary>
    public string Home => Path.Combine(Root, "home");
    public string StubClaude => Path.Combine(Home, ".local", "bin", "claude");
    public string StubLog => Path.Combine(Home, ".local", "bin", "calls.log");
    /// <summary>Code folders for the test project: an iOS Xcode project and a static web page.</summary>
    public string Code => Path.Combine(Home, "code");

    /// <summary>The kb plugin (scripts/kb.py) from the kb repository next to this one; only read.</summary>
    public static string Plugin => System.Environment.GetEnvironmentVariable("MINDWHEEL_PLUGIN") is { Length: > 0 } p ? p
        : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../claude_plugins/kb"));
    public SystemEngineEnvironment EngineEnvironment { get; }
    public EngineLocator Locator { get; }
    public EngineConnection Connection { get; }
    public RecordingServices Services { get; } = new();
    public PhoneFront Phones { get; }
    public StaticNetwork Network { get; } = new();
    public PlatformServiceDispatcher Dispatcher { get; }
    public ConcurrentQueue<RemoteEvent> Events { get; } = new();
    public bool StartedByLocator { get; private set; }

    public EngineFixture(bool phonesOverTls = true, AppUpdater? updater = null, string? appVersion = null)
    {
        Directory.CreateDirectory(Path.Combine(Kb, "projects", "demo", "facts"));
        Directory.CreateDirectory(Path.Combine(Kb, "projects", "demo", "decisions"));
        Directory.CreateDirectory(Data);
        File.WriteAllText(Path.Combine(Kb, "kb.json"), """{"version": 1, "projects": [{"id": "demo", "title": "Demo", "paths": []}]}""");
        File.WriteAllText(Path.Combine(Kb, "projects", "demo", "facts", "engine.md"), "---\ntitle: The engine runs on Windows\n---\nIt is a Swift process the WinUI shell talks to.\n");
        File.WriteAllText(Path.Combine(Kb, "projects", "demo", "decisions", "2026-11-23-loopback.md"),
            "---\ntitle: Use a loopback WebSocket\ndate: 2026-11-23\n---\nThe shell and the engine talk over 127.0.0.1.\n");

        File.WriteAllText(Path.Combine(Kb, "projects", "demo", "settings.json"), """{"tracker": {"kind": "local"}}""");
        // An APK delivery from an earlier run, for test.send (building one needs the Android SDK).
        Directory.CreateDirectory(Path.Combine(Data, "deliveries", SeededDelivery));
        File.WriteAllBytes(Path.Combine(Data, "deliveries", SeededDelivery, "app.apk"), [0x50, 0x4b, 3, 4]);
        File.WriteAllText(Path.Combine(Data, "deliveries", "history.json"), $$"""
            {"deliveries": [{"id": "{{SeededDelivery}}", "scope": "demo", "target": "android-app", "kind": "apk", "title": "Demo build 3",
              "created": "2026-11-24T08:00:00Z", "state": "ready", "file": "app.apk", "size": 4}], "cards": []}
            """);
        Directory.CreateDirectory(Path.GetDirectoryName(StubClaude)!);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Stub", "claude"), StubClaude);
        File.SetUnixFileMode(StubClaude, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Directory.CreateDirectory(Path.Combine(Code, "app", "App.xcodeproj"));
        File.WriteAllText(Path.Combine(Code, "app", "App.xcodeproj", "project.pbxproj"), "// !$*UTF8*$!\n{ buildSettings = { SDKROOT = iphoneos; TARGETED_DEVICE_FAMILY = \"1,2\"; }; }\n");
        Directory.CreateDirectory(Path.Combine(Code, "site"));
        File.WriteAllText(Path.Combine(Code, "site", "index.html"), "<!doctype html><title>Demo</title><link rel=stylesheet href=style.css><h1>Demo</h1>");
        File.WriteAllText(Path.Combine(Code, "site", "style.css"), "h1 { color: navy; }");

        // Nothing answers at that address, so a session that lost the connection waits for Try Again instead of the engine's check.
        string[] versionArguments = appVersion is null ? [] : ["--app-version", appVersion];
        EngineEnvironment = new SystemEngineEnvironment(EngineJson, Binary, ["--kb", Kb, "--data", Data, "--plugin", Plugin, .. versionArguments],
            new Dictionary<string, string> { ["HOME"] = Home, ["CFFIXED_USER_HOME"] = Home, ["ZDOTDIR"] = Home, ["ANTHROPIC_BASE_URL"] = "http://127.0.0.1:9" });
        Locator = new EngineLocator(EngineEnvironment);
        Connection = new EngineConnection(Locator, new WebSocketConnector());
        Connection.Rpc.Events.Subscribe("*", e => Events.Enqueue(e));
        Phones = new PhoneFront(() => Connection.CurrentEngine, new EphemeralCertificateSource(), phonesOverTls);
        Dispatcher = new PlatformServiceDispatcher(Services, Connection.Rpc, new MicrophoneOwner(), Phones, Network, updater);
    }

    public async Task StartAsync()
    {
        StartedByLocator = Locator.Running() is null;
        Connection.Start();
        await Until(() => Connection.State is ConnectionState.Connected, TimeSpan.FromSeconds(20), () => $"Still {Connection.State}");
    }

    public IRpc Rpc => Connection.Rpc;

    public static async Task Until(Func<bool> condition, TimeSpan? timeout = null, Func<string>? why = null)
    {
        var end = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException(why?.Invoke() ?? "Timed out.");
            await Task.Delay(25);
        }
    }

    public async Task<RemoteEvent> EventAsync(string name, Func<RemoteEvent, bool>? match = null, TimeSpan? timeout = null)
    {
        RemoteEvent? found = null;
        await Until(() => (found = Events.FirstOrDefault(e => e.Name == name && (match?.Invoke(e) ?? true))) is not null, timeout,
            () => $"No {name}; got {string.Join(", ", Events.Select(e => e.Name))}");
        return found!;
    }

    public static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    public async ValueTask DisposeAsync()
    {
        await Phones.DisposeAsync();
        var pid = EngineInfo.Parse(File.Exists(EngineJson) ? File.ReadAllText(EngineJson) : null)?.Pid;
        await Connection.DisposeAsync();
        if (pid is { } p)
        {
            try
            {
                using var proc = Process.GetProcessById(p);
                if (!proc.WaitForExit(8000)) proc.Kill();
            }
            catch (ArgumentException)
            {
            }
        }
        try
        {
            Directory.Delete(Root, true);
        }
        catch (IOException)
        {
        }
    }
}

public sealed class StaticNetwork : INetworkInfo
{
    public NetworkAddresses Now { get; set; } = new(["127.0.0.1"], null);
    public event Action<string, bool>? Changed;
    public NetworkAddresses Current() => Now;
    public void Change(NetworkAddresses now)
    {
        Now = now;
        Changed?.Invoke(now.Key, now.Up);
    }
}

/// <summary>Platform services that record what the engine asked for.</summary>
public sealed class RecordingServices : IPlatformServices
{
    public IPlatformEvents? Events { get; set; }
    public ConcurrentQueue<string> Calls { get; } = new();
    public ConcurrentQueue<NotifyRequest> Toasts { get; } = new();

    public Task StartSpeechAsync(SpeechOptions options, CancellationToken ct = default) { Calls.Enqueue("speech.start"); return Task.CompletedTask; }
    public Task StopSpeechAsync(CancellationToken ct = default) { Calls.Enqueue("speech.stop"); return Task.CompletedTask; }
    public Task SpeakAsync(SpeakRequest request, CancellationToken ct = default)
    {
        Calls.Enqueue("speak");
        Events?.SpeakDone(request.Id, false);
        return Task.CompletedTask;
    }
    public Task StopSpeakingAsync(CancellationToken ct = default) { Calls.Enqueue("speak.stop"); return Task.CompletedTask; }
    public Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync(CancellationToken ct = default)
    {
        Calls.Enqueue("voices");
        return Task.FromResult<IReadOnlyList<VoiceInfo>>([new VoiceInfo("v1", "Microsoft Helle", "da-DK", false)]);
    }
    public Task SetAudioCaptureAsync(CaptureSource source, bool on, CancellationToken ct = default) { Calls.Enqueue("capture"); return Task.CompletedTask; }
    public Task<string> ReadScreenTextAsync(string? display, CancellationToken ct = default) => Task.FromResult("screen");
    public Task NotifyAsync(NotifyRequest request, CancellationToken ct = default) { Toasts.Enqueue(request); return Task.CompletedTask; }
    public Task<string?> PickFolderAsync(string title, CancellationToken ct = default) => Task.FromResult<string?>(null);
    public Task OpenAsync(string target, CancellationToken ct = default) { Calls.Enqueue("open:" + target); return Task.CompletedTask; }
}

public sealed class Dialogs : IDialogs
{
    public Task<bool> ConfirmAsync(string question, string confirm = "Yes", string cancel = "Cancel", string? detail = null) => Task.FromResult(true);
    public Task<string?> PickFolderAsync(string title) => Task.FromResult<string?>(null);
    public Task<string?> PromptAsync(string title, string label, string initial = "", bool multiline = false) => Task.FromResult<string?>(null);
}
