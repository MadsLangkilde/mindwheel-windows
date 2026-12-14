using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Voice;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Voice;

/// <summary>
/// This PC's speech for the voice screen: Windows recognition and synthesis for the keyless engine, microphone
/// frames and playback for the API engine. Callbacks may come on any thread; the view model posts them to the UI.
/// </summary>
public interface IVoiceDevice
{
    bool CanStreamMicrophone { get; }
    event Action<string>? Partial;
    event Action<string>? Heard;
    event Action<string>? UtteranceDone;
    event Action? UserStartedTalking;
    event Action<string>? Problem;

    void Configure(double rate, string language, string? voice);
    void StartListening();
    void StopListening();
    void Speak(string text, string utteranceId);
    void StopSpeaking();
    void StartBargeInWatch();
    void StopBargeInWatch();
    /// <summary>Microphone frames as PCM16 mono at <see cref="VoiceViewModel.MicFormat"/>'s rate.</summary>
    void StartStreaming(Action<byte[]> onFrame);
    void StopStreaming();
    void Play(byte[] pcm24k);
    void ClearPlayback();
}

public sealed record Bubble(string Role, string Text, bool Final = true)
{
    public bool IsUser => Role == "user";
}

public sealed record VoiceActionCard(string Name, string Status, string Speech);

/// <summary>
/// One voice conversation with the engine. Picks the engine (<c>api</c> streams audio through the engine's relay,
/// <c>keyless</c> listens and speaks with Windows' own speech), routes <c>voice.*</c> events, and on
/// <c>voice.fallback</c> carries on keyless in the same conversation.
/// </summary>
public sealed partial class VoiceViewModel : PageViewModel, IKeylessEffects
{
    /// <summary>engine-host.md: the shell streams PCM16 mono 24 kHz (remote-api.md's phones send 16 kHz).</summary>
    public const string MicFormat = "pcm24k";

    private readonly IVoiceDevice _device;
    private readonly KeylessVoiceMachine _machine;
    private readonly Dictionary<string, StringBuilder> _replies = [];
    private long _seq;
    private VoiceConfig _config = new();

    public VoiceViewModel(AppServices services, IVoiceDevice device) : base(services, "Voice")
    {
        _device = device;
        _machine = new KeylessVoiceMachine(this);
        _machine.StateChanged += s =>
        {
            if (Engine == VoiceEngine.Keyless) Phase = PhaseTitle(s);
        };
        device.Partial += t => Services.Ui.Post(() => PartialText = t);
        device.Heard += t => Services.Ui.Post(() => OnHeard(t));
        device.UtteranceDone += id => Services.Ui.Post(() => _machine.UtteranceDone(id));
        device.UserStartedTalking += () => Services.Ui.Post(_machine.BargeIn);
        device.Problem += m => Services.Ui.Post(() => Services.Notices.Show(m, NoticeKind.Problem));
        On("voice.*", e => OnEvent(e.Name, e.Data));
        if (services.Frames is { } frames) frames.FrameReceived += f => Services.Ui.Post(() => OnFrame(f));
    }

    public ObservableCollection<Bubble> Bubbles { get; } = [];
    public ObservableCollection<VoiceActionCard> Cards { get; } = [];

    [ObservableProperty] private bool _active;
    [ObservableProperty] private bool _starting;
    [ObservableProperty] private VoiceEngine _engine = VoiceEngine.Keyless;
    [ObservableProperty] private string _engineLabel = "";
    [ObservableProperty] private string _phase = "Not talking";
    [ObservableProperty] private string _partialText = "";
    [ObservableProperty] private string? _conversation;
    [ObservableProperty] private bool _keylessOnly;

    public KeylessState MachineState => _machine.State;
    public override bool IsEmpty => Bubbles.Count == 0;
    public override string EmptyText => "Press Start and talk. MindWheel listens, answers out loud, and can do anything it can do in the app; it asks before risky things.";

    protected override async Task LoadCoreAsync()
    {
        _config = await Api.VoiceConfigAsync();
        EngineLabel = VoiceEngineSelector.Label(_config.Engine, _config);
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (Active || Starting) return;
        if (!Services.Microphone.TryClaim("voice"))
        {
            Services.Notices.Show(MindWheel.Client.Platform.MicrophoneOwner.InUse + " by a meeting.", NoticeKind.Problem);
            return;
        }
        Starting = true;
        Phase = "Starting…";
        try
        {
            _config = await Api.VoiceConfigAsync();
            var (conversation, picked) = await Api.VoiceStartAsync(Scope, KeylessOnly);
            var choice = VoiceEngineSelector.Choose(_config, KeylessOnly, picked, _device.CanStreamMicrophone && Services.Frames is not null);
            Conversation = conversation;
            Engine = choice.Engine;
            EngineLabel = VoiceEngineSelector.Label(Engine, _config);
            if (choice.Reason is not null) Services.Notices.Show(choice.Reason);
            _device.Configure(_config.Rate, _config.RecognitionLanguage(System.Globalization.CultureInfo.CurrentUICulture.Name), _config.Voice);
            Active = true;
            Bubbles.Clear();
            Cards.Clear();
            if (Engine == VoiceEngine.Api) StartApi(conversation);
            else _machine.Start();
        }
        catch (Exception e)
        {
            Conversation = null;
            Phase = "Not talking";
            Services.Microphone.Release("voice");
            Services.Notices.Problem(e);
        }
        finally
        {
            Starting = false;
        }
    }

    [RelayCommand]
    private void End()
    {
        var conv = Conversation;
        if (conv is null) return;
        Conversation = null;
        Services.Microphone.Release("voice");
        _machine.End();
        _device.StopStreaming();
        _device.ClearPlayback();
        Active = false;
        Phase = "Not talking";
        PartialText = "";
        _ = Try(() => Api.VoiceEndAsync(conv));
    }

    /// <summary>The stop button: barge in without saying anything.</summary>
    [RelayCommand]
    private void StopSpeaking()
    {
        if (Engine == VoiceEngine.Keyless) _machine.BargeIn();
        else
        {
            _device.ClearPlayback();
            Interrupt();
        }
    }

    [RelayCommand] private void Pause() => _machine.Pause();
    [RelayCommand] private void Resume() => _machine.Resume();

    private void OnHeard(string text)
    {
        if (!string.IsNullOrWhiteSpace(text)) Bubbles.Add(new Bubble("user", text));
        PartialText = "";
        _machine.Heard(text);
        OnPropertyChanged(nameof(IsEmpty));
    }

    public void OnEvent(string name, System.Text.Json.Nodes.JsonObject data)
    {
        var conv = Conversation;
        if (conv is null) return;
        if (data.Text("conversation") is { } c && c != conv) return;
        switch (name)
        {
            case "voice.sentence":
            {
                var turn = data.Text("turn");
                var text = data.Str("text");
                if (turn is null || text is null) return;
                if (!_replies.TryGetValue(turn, out var sb)) _replies[turn] = sb = new StringBuilder();
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(text);
                ShowReply(turn, sb.ToString(), false);
                if (Engine == VoiceEngine.Keyless) _machine.Sentence(turn, data.Int("index") ?? 0, text);
                break;
            }
            case "voice.done":
            {
                var turn = data.Text("turn");
                if (turn is null) return;
                var text = data.Str("text") ?? (_replies.TryGetValue(turn, out var sb) ? sb.ToString() : "");
                _replies.Remove(turn);
                if (text.Length > 0) ShowReply(turn, text, true);
                if (Engine == VoiceEngine.Keyless) _machine.Done(turn, text);
                break;
            }
            case "voice.action":
                Cards.Add(new VoiceActionCard(data.Str("name") ?? "action", data.Str("status") ?? "done", data.Str("speech") ?? ""));
                break;
            case "voice.error":
                var message = data.Str("message") ?? "Something went wrong.";
                if (Engine == VoiceEngine.Keyless) _machine.Announce(message);
                else Services.Notices.Show(message, NoticeKind.Problem);
                break;
            case "voice.transcript":
            {
                var role = data.Str("role") ?? "assistant";
                var text = data.Str("text");
                if (text is null) return;
                var final = data.Bool("final") ?? true;
                if (Bubbles.Count > 0 && Bubbles[^1].Role == role && !Bubbles[^1].Final) Bubbles.RemoveAt(Bubbles.Count - 1);
                Bubbles.Add(new Bubble(role, text, final));
                PartialText = "";
                break;
            }
            case "voice.state":
                if (Engine == VoiceEngine.Api && data.Str("state") is { Length: > 0 } st) Phase = char.ToUpperInvariant(st[0]) + st[1..];
                break;
            case "voice.clear":
                if (Engine == VoiceEngine.Api) _device.ClearPlayback();
                break;
            case "voice.fallback":
                FallBack(data.Str("speech") ?? "", data.Str("reason"));
                break;
        }
        OnPropertyChanged(nameof(IsEmpty));
    }

    public void OnFrame(BinaryFrame frame)
    {
        if (Engine != VoiceEngine.Api || frame.Kind != "voice" || frame.Format != "pcm24k") return;
        if (Conversation is null || (frame.Header.Str("conversation") is { } c && c != Conversation)) return;
        _device.Play(frame.Payload);
    }

    private void FallBack(string speech, string? reason)
    {
        if (Conversation is null) return;
        if (Engine == VoiceEngine.Api)
        {
            _device.StopStreaming();
            _device.ClearPlayback();
        }
        Engine = VoiceEngine.Keyless;
        EngineLabel = VoiceEngineSelector.Label(Engine, _config);
        Services.Notices.Show(reason is null ? "Switched to Windows speech." : $"Switched to Windows speech: {reason}");
        if (_machine.State is KeylessState.Idle or KeylessState.Paused) _machine.Start();
        if (speech.Length > 0) _machine.Announce(speech);
    }

    private void StartApi(string conversation)
    {
        Phase = "Listening";
        _seq = -1;
        var frames = Services.Frames;
        _device.StartStreaming(pcm => _ = frames?.SendFrameAsync(BinaryFrame.Voice(conversation, Interlocked.Increment(ref _seq), pcm, MicFormat)));
    }

    private void ShowReply(string turn, string text, bool final)
    {
        var role = "assistant:" + turn;
        var b = new Bubble(role, text, final);
        for (var i = Bubbles.Count - 1; i >= 0; i--)
        {
            if (Bubbles[i].Role != role) continue;
            Bubbles[i] = b;
            return;
        }
        Bubbles.Add(b);
    }

    private static string PhaseTitle(KeylessState s) => s switch
    {
        KeylessState.Listening => "Listening",
        KeylessState.Sending => "Thinking",
        KeylessState.Speaking => "Speaking",
        KeylessState.Paused => "Paused",
        _ => "Not talking",
    };

    void IKeylessEffects.StartListening() => _device.StartListening();
    void IKeylessEffects.StopListening() => _device.StopListening();
    void IKeylessEffects.Speak(string text, string utteranceId) => _device.Speak(text, utteranceId);
    void IKeylessEffects.StopSpeaking() => _device.StopSpeaking();
    void IKeylessEffects.StartBargeInWatch() => _device.StartBargeInWatch();
    void IKeylessEffects.StopBargeInWatch() => _device.StopBargeInWatch();

    void IKeylessEffects.Say(string text)
    {
        var conv = Conversation;
        if (conv is null) return;
        _ = SayAsync(conv, text);
    }

    private async Task SayAsync(string conv, string text)
    {
        try
        {
            var turn = await Api.VoiceSayAsync(conv, text);
            if (turn is not null && Conversation == conv) Services.Ui.Post(() => _machine.TurnStarted(turn));
        }
        catch (Exception e)
        {
            if (Conversation == conv) Services.Ui.Post(() => _machine.Announce(e.UserMessage()));
        }
    }

    void IKeylessEffects.Interrupt() => Interrupt();

    private void Interrupt()
    {
        if (Conversation is { } conv) _ = Try(() => Api.VoiceInterruptAsync(conv));
    }

    public override void Dispose()
    {
        End();
        base.Dispose();
    }
}
