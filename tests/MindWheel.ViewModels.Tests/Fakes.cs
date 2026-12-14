using MindWheel.Client.Connection;
using MindWheel.Client.Engine;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Tests.Shared;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Voice;

namespace MindWheel.ViewModels.Tests;

internal sealed class FakeDialogs : IDialogs
{
    public bool Answer = true;
    public string? Folder = @"C:\Users\me\code\shop";
    public string? PromptAnswer = "answer";
    public List<string> Questions { get; } = [];

    public Task<bool> ConfirmAsync(string question, string confirm = "Yes", string cancel = "Cancel", string? detail = null)
    {
        Questions.Add(question);
        return Task.FromResult(Answer);
    }

    public Task<string?> PickFolderAsync(string title) => Task.FromResult(Folder);
    public Task<string?> PromptAsync(string title, string label, string initial = "", bool multiline = false) => Task.FromResult(PromptAnswer);
}

internal sealed class FakeNavigator : INavigator
{
    public List<string> Log { get; } = [];
    public void OpenSection(string sectionId) => Log.Add("section:" + sectionId);
    public void OpenEntry(string id) => Log.Add("entry:" + id);
    public void OpenSession(string id) => Log.Add("session:" + id);
    public void OpenFactoryEditor(string? id) => Log.Add("factory:" + id);
    public void OpenNewTasks(string? factoryId = null) => Log.Add("newTasks:" + factoryId);
    public void GoBack() => Log.Add("back");
    public void OpenProjectsEditor(string? projectId) => Log.Add("projects:" + projectId);
    public void OpenMeeting(string? meetingId) => Log.Add("meeting:" + meetingId);
    public void OpenWorkItem(int id) => Log.Add("workitem:" + id);
    public void OpenUrl(string url) => Log.Add("url:" + url);
    public void OpenPreview(string delivery, string path, string title) => Log.Add($"preview:{delivery}/{path}");
    public void OpenDiagram(string source, string title) => Log.Add("diagram:" + title);
    public void OpenCapture(string session, string url) => Log.Add($"capture:{session}/{url}");
}

internal sealed class FakeSecrets : ISecretStore
{
    public Dictionary<string, string> Stored { get; } = [];
    public void Write(string name, string secret) => Stored[name] = secret;
    public bool Exists(string name) => Stored.ContainsKey(name);
    public void Delete(string name) => Stored.Remove(name);
}

internal sealed class FakeFrames : IBinaryChannel
{
    public List<BinaryFrame> Sent { get; } = [];
    public event Action<BinaryFrame>? FrameReceived;
    public Task<bool> SendFrameAsync(BinaryFrame frame, CancellationToken ct = default)
    {
        Sent.Add(frame);
        return Task.FromResult(true);
    }
    public void Receive(BinaryFrame f) => FrameReceived?.Invoke(f);
}

internal sealed class FakeConnection : IConnectionStatus
{
    public ConnectionState State { get; private set; } = new ConnectionState.Starting(true);
    public HelloInfo? LastHello { get; private set; }
    public event Action<ConnectionState>? StateChanged;
    public int Retries;
    public HelloInfo? NextHello;

    public void Set(ConnectionState s)
    {
        State = s;
        if (s is ConnectionState.Connected c) LastHello = c.Hello;
        StateChanged?.Invoke(s);
    }

    public void Connect(HelloInfo hello) => Set(new ConnectionState.Connected(hello, new EngineInfo(1, "t", 1, 1)));
    public void RetryNow() => Retries++;

    public Task<HelloInfo?> RefreshHelloAsync(CancellationToken ct = default)
    {
        LastHello = NextHello ?? LastHello;
        return Task.FromResult(LastHello);
    }
}

internal sealed class FakeVoiceDevice : IVoiceDevice
{
    public bool CanStreamMicrophone { get; set; } = true;
    public List<string> Log { get; } = [];
    public Action<byte[]>? Streaming;
    public List<byte[]> Played { get; } = [];
    public event Action<string>? Partial;
    public event Action<string>? Heard;
    public event Action<string>? UtteranceDone;
    public event Action? UserStartedTalking;
    public event Action<string>? Problem;

    public void Configure(double rate, string language, string? voice) => Log.Add(FormattableString.Invariant($"configure:{rate}:{language}"));
    public void StartListening() => Log.Add("listen");
    public void StopListening() => Log.Add("stop-listen");
    public void Speak(string text, string utteranceId) => Log.Add($"speak:{utteranceId}:{text}");
    public void StopSpeaking() => Log.Add("stop-speak");
    public void StartBargeInWatch() => Log.Add("watch");
    public void StopBargeInWatch() => Log.Add("unwatch");
    public void StartStreaming(Action<byte[]> onFrame) { Log.Add("stream"); Streaming = onFrame; }
    public void StopStreaming() { Log.Add("stop-stream"); Streaming = null; }
    public void Play(byte[] pcm24k) => Played.Add(pcm24k);
    public void ClearPlayback() => Log.Add("clear");

    public void SayHeard(string text) => Heard?.Invoke(text);
    public void SayPartial(string text) => Partial?.Invoke(text);
    public void Done(string id) => UtteranceDone?.Invoke(id);
    public void Talk() => UserStartedTalking?.Invoke();
    public void Fail(string m) => Problem?.Invoke(m);
}

/// <summary>Services over a <see cref="FakeRpc"/> and a real <see cref="EventBus"/>, running everything inline.</summary>
internal sealed class TestWorld
{
    public FakeRpc Rpc { get; } = new();
    public EventBus Events { get; } = new();
    public FakeDialogs Dialogs { get; } = new();
    public FakeNavigator Navigator { get; } = new();
    public FakeSecrets Secrets { get; } = new();
    public FakeFrames Frames { get; } = new();
    public AppServices Services { get; }

    public TestWorld(string? scope = "acme")
    {
        Services = new AppServices(Rpc, Events, new InlineDispatcher(), Dialogs, Navigator, null, Frames, Secrets) { Scope = scope };
    }

    public void Event(string name, System.Text.Json.Nodes.JsonObject? data = null) => Events.Publish(new RemoteEvent(name, data ?? new()));
}
