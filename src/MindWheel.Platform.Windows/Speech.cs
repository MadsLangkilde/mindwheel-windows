using System.Threading.Channels;
using MindWheel.Client.Platform;
using Windows.Globalization;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.SpeechRecognition;
using Windows.Media.SpeechSynthesis;

namespace MindWheel.Platform.Windows;

/// <summary>
/// Continuous dictation with <c>Windows.Media.SpeechRecognition</c>. Listens on the default microphone only (the
/// recogniser takes no other input). Needs "Online speech recognition" on in Settings → Privacy → Speech.
/// </summary>
internal sealed class ContinuousRecognizer : IAsyncDisposable
{
    private const int PrivacyNotAccepted = unchecked((int)0x80045509);
    private SpeechRecognizer? _recognizer;
    private bool _running;

    public event Action<string>? Partial;
    public event Action<string>? Final;
    public event Action<string>? Error;

    public static string LanguageTag(string requested)
    {
        if (string.IsNullOrWhiteSpace(requested) || requested == "auto") return SpeechRecognizer.SystemSpeechLanguage.LanguageTag;
        var supported = SpeechRecognizer.SupportedTopicLanguages.Select(l => l.LanguageTag).ToList();
        return supported.FirstOrDefault(t => t.Equals(requested, StringComparison.OrdinalIgnoreCase))
            ?? supported.FirstOrDefault(t => t.StartsWith(requested.Split('-')[0], StringComparison.OrdinalIgnoreCase))
            ?? SpeechRecognizer.SystemSpeechLanguage.LanguageTag;
    }

    public async Task StartAsync(string language)
    {
        await StopAsync();
        var r = new SpeechRecognizer(new Language(LanguageTag(language)));
        r.Constraints.Add(new SpeechRecognitionTopicConstraint(SpeechRecognitionScenario.Dictation, "dictation"));
        r.Timeouts.EndSilenceTimeout = TimeSpan.FromSeconds(0.9);
        r.ContinuousRecognitionSession.AutoStopSilenceTimeout = TimeSpan.FromHours(1);
        var compiled = await r.CompileConstraintsAsync();
        if (compiled.Status != SpeechRecognitionResultStatus.Success)
        {
            r.Dispose();
            throw new PlatformUnavailableException($"Windows can't recognise speech in {LanguageTag(language)} ({compiled.Status}). Add the language's speech pack in Settings → Time & language → Speech.");
        }
        r.HypothesisGenerated += (_, e) => Partial?.Invoke(e.Hypothesis.Text);
        r.ContinuousRecognitionSession.ResultGenerated += (_, e) =>
        {
            if (e.Result.Status == SpeechRecognitionResultStatus.Success && !string.IsNullOrWhiteSpace(e.Result.Text)) Final?.Invoke(e.Result.Text);
        };
        r.ContinuousRecognitionSession.Completed += (_, e) =>
        {
            if (_running && e.Status != SpeechRecognitionResultStatus.Success && e.Status != SpeechRecognitionResultStatus.UserCanceled)
                Error?.Invoke($"Speech recognition stopped ({e.Status}).");
        };
        _recognizer = r;
        try
        {
            await r.ContinuousRecognitionSession.StartAsync();
            _running = true;
        }
        catch (Exception e) when (e.HResult == PrivacyNotAccepted)
        {
            _recognizer = null;
            r.Dispose();
            throw new PlatformUnavailableException("Turn on Online speech recognition in Windows Settings → Privacy & security → Speech, then try again.");
        }
    }

    public async Task StopAsync()
    {
        var r = _recognizer;
        _recognizer = null;
        if (r is null) return;
        try
        {
            if (_running) await r.ContinuousRecognitionSession.StopAsync();
        }
        catch (Exception)
        {
            // Already stopped.
        }
        _running = false;
        r.Dispose();
    }

    public async ValueTask DisposeAsync() => await StopAsync();
}

/// <summary>
/// Speaks requests one after another with <c>Windows.Media.SpeechSynthesis</c>, sentence by sentence as they arrive.
/// <see cref="StopAll"/> cuts the current one and drops the queue (barge-in); each dropped request reports interrupted.
/// </summary>
internal sealed class Speaker : IDisposable
{
    private readonly SpeechSynthesizer _synth = new();
    private readonly MediaPlayer _player = new() { AudioCategory = MediaPlayerAudioCategory.Speech };
    private readonly Channel<(string Id, string Text, string? Voice, double? Rate)> _queue = Channel.CreateUnbounded<(string, string, string?, double?)>();
    private readonly object _gate = new();
    private TaskCompletionSource<bool>? _current;
    private int _generation;

    public Speaker()
    {
        _player.MediaEnded += (_, _) => _current?.TrySetResult(false);
        _player.MediaFailed += (_, _) => _current?.TrySetResult(false);
        _ = Task.Run(LoopAsync);
    }

    public event Action<string, bool>? Done;

    public static IReadOnlyList<VoiceInfo> Voices() =>
        SpeechSynthesizer.AllVoices.Select(v => new VoiceInfo(v.Id, v.DisplayName, v.Language, v.DisplayName.Contains("Natural", StringComparison.OrdinalIgnoreCase))).ToList();

    public void Enqueue(string id, string text, string? voice, double? rate) => _queue.Writer.TryWrite((id, text, voice, rate));

    public void StopAll()
    {
        lock (_gate) _generation++;
        _player.Pause();
        _current?.TrySetResult(true);
        while (_queue.Reader.TryRead(out var dropped)) Done?.Invoke(dropped.Id, true);
    }

    private async Task LoopAsync()
    {
        await foreach (var (id, text, voice, rate) in _queue.Reader.ReadAllAsync())
        {
            int generation;
            lock (_gate) generation = _generation;
            var interrupted = false;
            try
            {
                var chosen = SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Id == voice || v.DisplayName.Contains(voice ?? "\u0000", StringComparison.OrdinalIgnoreCase));
                if (chosen is not null) _synth.Voice = chosen;
                _synth.Options.SpeakingRate = Math.Clamp(rate ?? 1, 0.5, 3);
                using var stream = await _synth.SynthesizeTextToStreamAsync(text);
                lock (_gate) interrupted = generation != _generation;
                if (!interrupted)
                {
                    var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _current = done;
                    _player.Source = MediaSource.CreateFromStream(stream, stream.ContentType);
                    _player.Play();
                    interrupted = await done.Task;
                }
            }
            catch (Exception)
            {
                interrupted = true;
            }
            Done?.Invoke(id, interrupted);
        }
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _player.Dispose();
        _synth.Dispose();
    }
}
