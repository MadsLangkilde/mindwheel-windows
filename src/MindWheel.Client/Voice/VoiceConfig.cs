using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Voice;

public enum VoiceEngine { Keyless, Api }

/// <summary>What <c>voice.config</c> says. A key is never part of it.</summary>
public sealed record VoiceConfig(
    VoiceEngine Engine = VoiceEngine.Keyless, string? Provider = null, string? ProviderName = null, string? Model = null,
    double Rate = 1, string? Voice = null, bool ConfirmsRisky = true, string Language = "auto")
{
    public static VoiceConfig Parse(JsonObject? o) => new(
        o.Str("engine") == "api" ? VoiceEngine.Api : VoiceEngine.Keyless,
        o.Str("provider"), o.Str("providerName"), o.Str("model"),
        Math.Clamp(o.Double("rate") ?? 1, 0.5, 2), o.Str("voice"), o.Bool("confirmsRisky") ?? true, o.Str("language") ?? "auto");

    /// <summary>The language to recognise in: the user's choice, else the system's.</summary>
    public string RecognitionLanguage(string systemLanguage) => string.IsNullOrWhiteSpace(Language) || Language == "auto" ? systemLanguage : Language;
}

public sealed record EngineChoice(VoiceEngine Engine, string? Reason);

/// <summary>Which engine a conversation uses, and why it isn't the configured one.</summary>
public static class VoiceEngineSelector
{
    /// <param name="pickedByEngine">What <c>voice.start</c> answered; null when it didn't say.</param>
    /// <param name="micStreamAvailable">The shell can capture microphone audio to stream (needed for the API engine).</param>
    public static EngineChoice Choose(VoiceConfig config, bool forceKeyless, VoiceEngine? pickedByEngine, bool micStreamAvailable)
    {
        if (forceKeyless) return new(VoiceEngine.Keyless, null);
        var wanted = pickedByEngine ?? config.Engine;
        if (wanted == VoiceEngine.Api && !micStreamAvailable)
            return new(VoiceEngine.Keyless, "The microphone can't be streamed, so MindWheel uses Windows' own speech recognition.");
        return new(wanted, null);
    }

    public static VoiceEngine? ParseEngine(string? s) => s switch
    {
        "api" => VoiceEngine.Api,
        "keyless" => VoiceEngine.Keyless,
        _ => null,
    };

    public static string Label(VoiceEngine engine, VoiceConfig config) => engine == VoiceEngine.Keyless
        ? "Windows speech on this PC"
        : $"{config.ProviderName ?? config.Provider ?? "Voice API"} (real-time)";
}
