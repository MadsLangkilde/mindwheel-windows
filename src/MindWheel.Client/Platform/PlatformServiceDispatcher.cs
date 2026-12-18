using System.Globalization;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Phones;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Structure;

namespace MindWheel.Client.Platform;

/// <summary>
/// Answers the engine's <c>platform.*</c> requests by calling <see cref="IPlatformServices"/>, and turns the
/// services' callbacks into <c>platform.*</c> events. Plug <see cref="HandleAsync"/> into
/// <see cref="RpcChannel.RequestHandler"/>.
/// </summary>
public sealed class PlatformServiceDispatcher : IPlatformEvents
{
    public static readonly IReadOnlyList<string> Methods =
    [
        "platform.speech.start", "platform.speech.stop", "platform.speak", "platform.speak.stop", "platform.voices",
        "platform.audio.capture", "platform.screen.text", "platform.notify", "platform.pickFolder", "platform.open",
        "platform.phones.listen", "platform.phones.stop", "platform.network.addresses",
        "platform.update.check", "platform.update.install",
    ];

    private readonly IPlatformServices _services;
    private readonly Func<string, JsonObject, Task> _sendEvent;
    private readonly IPhoneGateway? _phones;
    private readonly INetworkInfo? _network;
    private readonly AppUpdater? _updater;

    public PlatformServiceDispatcher(IPlatformServices services, Func<string, JsonObject, Task> sendEvent,
        MicrophoneOwner? microphone = null, IPhoneGateway? phones = null, INetworkInfo? network = null, AppUpdater? updater = null)
    {
        _services = services;
        _sendEvent = sendEvent;
        _phones = phones;
        _network = network;
        _updater = updater;
        Microphone = microphone ?? new MicrophoneOwner();
        services.Events = this;
        if (network is not null) network.Changed += (key, up) => Send("platform.network.changed", Wire.Of(("key", key), ("up", up)));
        // Every step of an update, also one started in the window, goes to the engine, which tells the phones.
        if (updater is not null) updater.Progress += p => Send("platform.update.progress", p.ToJson());
    }

    public PlatformServiceDispatcher(IPlatformServices services, RpcChannel rpc,
        MicrophoneOwner? microphone = null, IPhoneGateway? phones = null, INetworkInfo? network = null, AppUpdater? updater = null)
        : this(services, (name, data) => rpc.SendEventAsync(name, data), microphone, phones, network, updater)
    {
        rpc.RequestHandler = HandleAsync;
    }

    /// <summary>Who has the microphone; the Voice screen claims it through the same instance.</summary>
    public MicrophoneOwner Microphone { get; }

    /// <summary>A toast was clicked: tell the engine (the shell navigates itself).</summary>
    public void ToastClicked(string? action) => NotificationClicked(action);

    /// <summary>Services the engine expects (hello's <c>services[]</c>) that this shell doesn't answer.</summary>
    public static IReadOnlyList<string> Missing(IEnumerable<string> expected) =>
        expected.Where(s => !Methods.Contains(s) && !Methods.Contains("platform." + s)).ToList();

    public async Task<JsonNode?> HandleAsync(string method, JsonObject p, CancellationToken ct)
    {
        try
        {
            switch (method)
            {
                case "platform.speech.start":
                    if (Microphone.IsBusy && Microphone.Owner != "engine") throw new RemoteException(ErrorCodes.Unavailable, MicrophoneOwner.InUse);
                    var mode = p.Str("mode") switch
                    {
                        null or "dictation" => SpeechMode.Dictation,
                        "conversation" => SpeechMode.Conversation,
                        var m => throw Bad($"mode \"{m}\" isn't dictation or conversation."),
                    };
                    await _services.StartSpeechAsync(new SpeechOptions(p.Str("language") ?? "auto", mode, p.Bool("aec") ?? mode == SpeechMode.Conversation), ct);
                    return new JsonObject();
                case "platform.speech.stop":
                    await _services.StopSpeechAsync(ct);
                    return new JsonObject();
                case "platform.speak":
                    var text = p.Str("text");
                    if (string.IsNullOrWhiteSpace(text)) throw Bad("text is needed.");
                    var id = p.Text("id");
                    if (string.IsNullOrEmpty(id)) throw Bad("id is needed.");
                    var rate = p.Double("rate");
                    if (rate is { } r && (r <= 0 || r > 4)) throw Bad("rate must be between 0 and 4.");
                    await _services.SpeakAsync(new SpeakRequest(id, text, p.Str("voice"), rate), ct);
                    return new JsonObject();
                case "platform.speak.stop":
                    await _services.StopSpeakingAsync(ct);
                    return new JsonObject();
                case "platform.voices":
                    var voices = await _services.GetVoicesAsync(ct);
                    return new JsonObject
                    {
                        ["voices"] = new JsonArray(voices.Select(v => (JsonNode)Wire.Of(("id", v.Id), ("name", v.Name), ("language", v.Language), ("natural", v.Natural))).ToArray()),
                    };
                case "platform.audio.capture":
                    var source = p.Str("source") switch
                    {
                        "system" => CaptureSource.System,
                        "microphone" => CaptureSource.Microphone,
                        "both" or null => CaptureSource.Both,
                        var s => throw Bad($"source \"{s}\" isn't system, microphone or both."),
                    };
                    var on = p.Bool("on") ?? throw Bad("on is needed.");
                    var usesMic = source is CaptureSource.Microphone or CaptureSource.Both;
                    if (usesMic && on && !Microphone.TryClaim("meeting")) throw new RemoteException(ErrorCodes.Unavailable, MicrophoneOwner.InUse);
                    try
                    {
                        await _services.SetAudioCaptureAsync(source, on, ct);
                    }
                    catch
                    {
                        if (usesMic && on) Microphone.Release("meeting");
                        throw;
                    }
                    if (usesMic && !on) Microphone.Release("meeting");
                    return new JsonObject();
                case "platform.screen.text":
                    var display = p.Text("display");
                    DisplaySelection.Parse(display);
                    return Wire.Of(("text", await _services.ReadScreenTextAsync(display, ct)));
                case "platform.notify":
                    var title = p.Str("title");
                    if (string.IsNullOrWhiteSpace(title)) throw Bad("title is needed.");
                    await _services.NotifyAsync(new NotifyRequest(title, p.Str("body") ?? "", p.Str("action")), ct);
                    return new JsonObject();
                case "platform.pickFolder":
                    var path = await _services.PickFolderAsync(p.Str("title") ?? "Choose a folder", ct);
                    return path is null ? Wire.Of(("cancelled", true)) : Wire.Of(("path", path));
                case "platform.open":
                    var target = p.Str("url") ?? p.Str("path");
                    if (string.IsNullOrWhiteSpace(target)) throw Bad("url or path is needed.");
                    await _services.OpenAsync(target, ct);
                    return new JsonObject();
                case "platform.phones.listen":
                    if (_phones is null) throw new RemoteException(ErrorCodes.Unavailable, "Phones can't connect through this window.");
                    var port = p.Int("port") ?? throw Bad("port is needed.");
                    if (port is < 1 or > 65535) throw Bad($"port {port} isn't a port number.");
                    return Wire.Of(("fingerprint", await _phones.ListenAsync(port, ct)));
                case "platform.phones.stop":
                    if (_phones is not null) await _phones.StopAsync();
                    return new JsonObject();
                case "platform.network.addresses":
                    if (_network is null) throw new RemoteException(ErrorCodes.Unavailable, "This window can't list the network addresses.");
                    var now = _network.Current();
                    return Wire.Of(("addresses", now.Addresses), ("tailscaleName", now.TailscaleName));
                case "platform.update.check":
                    if (_updater is null) throw new RemoteException(ErrorCodes.Unavailable, "This MindWheel window can't update itself.");
                    try
                    {
                        return (await _updater.CheckAsync(ct)).ToJson();
                    }
                    catch (UpdateCheckException e)
                    {
                        throw new RemoteException(ErrorCodes.Failed, e.Message);
                    }
                case "platform.update.install":
                    if (_updater is null) throw new RemoteException(ErrorCodes.Unavailable, "This MindWheel window can't update itself.");
                    var version = p.Str("version")?.Trim();
                    if (string.IsNullOrEmpty(version)) throw Bad("version is needed.");
                    var started = _updater.Install(version);
                    return Wire.Of(("started", true), ("version", started ? version : _updater.Last?.Version ?? version));
                default:
                    throw new RemoteException(ErrorCodes.UnknownMethod, $"This MindWheel window doesn't know {method}.");
            }
        }
        catch (PlatformUnavailableException e)
        {
            throw new RemoteException(ErrorCodes.Unavailable, e.Message);
        }
        catch (NotSupportedException e)
        {
            throw new RemoteException(ErrorCodes.Unavailable, e.Message);
        }
        catch (NotImplementedException)
        {
            throw new RemoteException(ErrorCodes.Unavailable, $"{method} isn't available on this PC yet.");
        }
    }

    private static RemoteException Bad(string message) => new(ErrorCodes.BadParams, message);

    private void Send(string name, JsonObject data) => _ = _sendEvent(name, data);

    public void SpeechPartial(string text) => Send("platform.speech.partial", Wire.Of(("text", text)));
    public void SpeechFinal(string text) => Send("platform.speech.final", Wire.Of(("text", text)));
    public void SpeechLevel(double rms) => Send("platform.speech.level", Wire.Of(("rms", Math.Round(rms, 4))));
    public void SpeechError(string message) => Send("platform.speech.error", Wire.Of(("message", message)));
    public void SpeakDone(string id, bool interrupted) => Send("platform.speak.done", Wire.Of(("id", id), ("interrupted", interrupted)));

    public void Transcript(CaptureSource source, string text, bool final, DateTimeOffset at) =>
        Send("platform.transcript", Wire.Of(
            ("source", source == CaptureSource.System ? "system" : source == CaptureSource.Microphone ? "microphone" : "both"),
            ("text", text), ("final", final), ("at", at.ToString("O", CultureInfo.InvariantCulture))));

    public void NotificationClicked(string? action) => Send("platform.notify.clicked", Wire.Of(("action", action)));
}
