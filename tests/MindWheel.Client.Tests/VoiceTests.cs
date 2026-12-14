using MindWheel.Client.Json;
using MindWheel.Client.Voice;

namespace MindWheel.Client.Tests;

internal sealed class RecordingEffects : IKeylessEffects
{
    public List<string> Log { get; } = [];
    public void StartListening() => Log.Add("listen");
    public void StopListening() => Log.Add("stop-listen");
    public void Speak(string text, string utteranceId) => Log.Add($"speak:{utteranceId}:{text}");
    public void StopSpeaking() => Log.Add("stop-speak");
    public void StartBargeInWatch() => Log.Add("watch");
    public void StopBargeInWatch() => Log.Add("unwatch");
    public void Say(string text) => Log.Add($"say:{text}");
    public void Interrupt() => Log.Add("interrupt");
}

public class KeylessVoiceMachineTests
{
    [Fact]
    public void ATurnSpeaksSentencesInOrderAndListensAgain()
    {
        var fx = new RecordingEffects();
        var m = new KeylessVoiceMachine(fx);
        m.Start();
        m.Heard("What's on today?");
        Assert.Equal(KeylessState.Sending, m.State);
        m.TurnStarted("t1");
        m.Sentence("t1", 1, "Second.");
        m.Sentence("t1", 0, "First.");
        Assert.Equal(KeylessState.Speaking, m.State);
        m.Done("t1", "First. Second.");
        m.UtteranceDone("t1:0");
        Assert.Equal(KeylessState.Speaking, m.State);
        m.UtteranceDone("t1:1");
        Assert.Equal(KeylessState.Listening, m.State);
        Assert.Equal(["listen", "say:What's on today?", "watch", "speak:t1:0:First.", "speak:t1:1:Second.", "unwatch", "listen"], fx.Log);
    }

    [Fact]
    public void DoneWithoutSentencesSpeaksTheWholeReply()
    {
        var fx = new RecordingEffects();
        var m = new KeylessVoiceMachine(fx);
        m.Start();
        m.Heard("Hi");
        m.Done("t1", "Hello there.");
        Assert.Contains("speak:t1:all:Hello there.", fx.Log);
    }

    [Fact]
    public void BargeInStopsSpeechAndIgnoresTheRestOfTheTurn()
    {
        var fx = new RecordingEffects();
        var m = new KeylessVoiceMachine(fx);
        m.Start();
        m.Heard("Tell me everything");
        m.TurnStarted("t1");
        m.Sentence("t1", 0, "Well.");
        m.BargeIn();
        Assert.Equal(KeylessState.Listening, m.State);
        Assert.Contains("interrupt", fx.Log);
        fx.Log.Clear();
        m.Sentence("t1", 1, "Late.");
        m.Done("t1", "Well. Late.");
        Assert.Empty(fx.Log);
    }

    [Fact]
    public void BargeInBeforeTheTurnIsKnownDropsItWhenItArrives()
    {
        var fx = new RecordingEffects();
        var m = new KeylessVoiceMachine(fx);
        m.Start();
        m.Heard("One");
        m.BargeIn();
        m.Heard("Two");
        m.Sentence("t-old", 0, "Old reply.");
        m.TurnStarted("t-new");
        m.Sentence("t-new", 0, "New reply.");
        Assert.DoesNotContain(fx.Log, l => l.Contains("Old reply."));
        Assert.Contains("speak:t-new:0:New reply.", fx.Log);
    }

    [Fact]
    public void AnnounceAndPause()
    {
        var fx = new RecordingEffects();
        var m = new KeylessVoiceMachine(fx);
        m.Start();
        m.Announce("The API key stopped working.");
        Assert.Equal(KeylessState.Speaking, m.State);
        m.UtteranceDone("note:0");
        Assert.Equal(KeylessState.Listening, m.State);
        m.Pause();
        Assert.Equal(KeylessState.Paused, m.State);
        m.Heard("ignored");
        Assert.DoesNotContain("say:ignored", fx.Log);
        m.Resume();
        Assert.Equal(KeylessState.Listening, m.State);
        m.End();
        Assert.Equal(KeylessState.Idle, m.State);
    }
}

public class VoiceSelectionTests
{
    [Fact]
    public void ConfigNeverCarriesAKeyAndDefaultsToKeyless()
    {
        var c = VoiceConfig.Parse(Wire.ParseObject("""{"rate":9,"apiKey":"sk-123"}"""));
        Assert.Equal(VoiceEngine.Keyless, c.Engine);
        Assert.Equal(2, c.Rate);
        Assert.DoesNotContain("sk-123", c.ToString());
        Assert.Equal("da-DK", c.RecognitionLanguage("da-DK"));
        Assert.Equal("en-US", (c with { Language = "en-US" }).RecognitionLanguage("da-DK"));
    }

    [Fact]
    public void ChoosesTheEngine()
    {
        var api = new VoiceConfig(VoiceEngine.Api, "openai", "OpenAI Realtime");
        Assert.Equal(VoiceEngine.Api, VoiceEngineSelector.Choose(api, false, null, true).Engine);
        Assert.Equal(VoiceEngine.Keyless, VoiceEngineSelector.Choose(api, true, VoiceEngine.Api, true).Engine);
        Assert.Equal(VoiceEngine.Keyless, VoiceEngineSelector.Choose(api, false, VoiceEngine.Keyless, true).Engine);
        var noMic = VoiceEngineSelector.Choose(api, false, VoiceEngine.Api, false);
        Assert.Equal(VoiceEngine.Keyless, noMic.Engine);
        Assert.NotNull(noMic.Reason);
        Assert.Equal("OpenAI Realtime (real-time)", VoiceEngineSelector.Label(VoiceEngine.Api, api));
    }

    [Fact]
    public void EnergyVadNeedsSustainedSpeech()
    {
        var vad = new EnergyVad();
        for (var i = 0; i < 30; i++) Assert.False(vad.FeedRms(0.001));
        Assert.False(vad.FeedRms(0.3));
        var talking = false;
        for (var i = 0; i < 10; i++) talking |= vad.FeedRms(0.3);
        Assert.True(talking);
        Assert.Equal(0.5, EnergyVad.Rms([16384, -16384]), 3);
    }
}
