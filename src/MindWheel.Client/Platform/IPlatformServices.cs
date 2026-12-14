namespace MindWheel.Client.Platform;

public enum SpeechMode { Dictation, Conversation }

public enum CaptureSource { System, Microphone, Both }

public sealed record SpeechOptions(string Language, SpeechMode Mode, bool EchoCancellation);

public sealed record SpeakRequest(string Id, string Text, string? Voice = null, double? Rate = null);

public sealed record VoiceInfo(string Id, string Name, string Language, bool Natural);

public sealed record NotifyRequest(string Title, string Body, string? Action = null);

/// <summary>
/// What the shell gives the engine (engine-host.md, Platform services). Each call answers once the thing has started;
/// what follows comes back through <see cref="IPlatformEvents"/>. A service the machine can't give throws
/// <see cref="PlatformUnavailableException"/>.
/// </summary>
public interface IPlatformServices
{
    /// <summary>Where the services report what they hear and do. Set by the dispatcher before the first call.</summary>
    IPlatformEvents? Events { get; set; }

    Task StartSpeechAsync(SpeechOptions options, CancellationToken ct = default);
    Task StopSpeechAsync(CancellationToken ct = default);
    Task SpeakAsync(SpeakRequest request, CancellationToken ct = default);
    /// <summary>Stops speaking now and drops what is queued (barge-in). Every dropped request reports done with interrupted.</summary>
    Task StopSpeakingAsync(CancellationToken ct = default);
    Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync(CancellationToken ct = default);
    Task SetAudioCaptureAsync(CaptureSource source, bool on, CancellationToken ct = default);
    Task<string> ReadScreenTextAsync(string? display, CancellationToken ct = default);
    Task NotifyAsync(NotifyRequest request, CancellationToken ct = default);
    /// <summary>The chosen folder, or null when the user cancelled.</summary>
    Task<string?> PickFolderAsync(string title, CancellationToken ct = default);
    Task OpenAsync(string target, CancellationToken ct = default);
}

/// <summary>Events from the services, sent to the engine as protocol events.</summary>
public interface IPlatformEvents
{
    void SpeechPartial(string text);
    void SpeechFinal(string text);
    void SpeechLevel(double rms);
    void SpeechError(string message);
    void SpeakDone(string id, bool interrupted);
    void Transcript(CaptureSource source, string text, bool final, DateTimeOffset at);
    void NotificationClicked(string? action);
}

public sealed class PlatformUnavailableException(string message) : Exception(message);
