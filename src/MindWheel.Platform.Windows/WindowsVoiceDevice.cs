using MindWheel.Client.Voice;
using MindWheel.ViewModels.Voice;

namespace MindWheel.Platform.Windows;

/// <summary>
/// The voice screen's speech on this PC: Windows recognition and synthesis for the keyless engine, with barge-in from
/// the microphone's level; microphone frames out and PCM playback for the API engine.
/// </summary>
public sealed class WindowsVoiceDevice : IVoiceDevice, IDisposable
{
    private readonly ContinuousRecognizer _recognizer = new();
    private readonly Speaker _speaker = new();
    private readonly EnergyVad _vad = new();
    private PcmCapture? _watch;
    private PcmCapture? _stream;
    private PcmPlayer? _player;
    private string _language = "auto";
    private double _rate = 1;
    private string? _voice;

    public WindowsVoiceDevice()
    {
        _recognizer.Partial += t => Partial?.Invoke(t);
        _recognizer.Final += t =>
        {
            _ = _recognizer.StopAsync();
            Heard?.Invoke(t);
        };
        _recognizer.Error += m => Problem?.Invoke(m);
        _speaker.Done += (id, _) => UtteranceDone?.Invoke(id);
    }

    public bool CanStreamMicrophone => true;
    public event Action<string>? Partial;
    public event Action<string>? Heard;
    public event Action<string>? UtteranceDone;
    public event Action? UserStartedTalking;
    public event Action<string>? Problem;

    public void Configure(double rate, string language, string? voice)
    {
        _rate = rate;
        _language = language;
        _voice = voice;
    }

    public void StartListening() => _ = Run(() => _recognizer.StartAsync(_language));
    public void StopListening() => _ = Run(_recognizer.StopAsync);
    public void Speak(string text, string utteranceId) => _speaker.Enqueue(utteranceId, text, _voice, _rate);
    public void StopSpeaking() => _speaker.StopAll();

    public void StartBargeInWatch()
    {
        StopBargeInWatch();
        _vad.Reset();
        _watch = new PcmCapture(loopback: false, targetRate: 16000, frameMs: 20);
        _watch.Frame += (_, rms) =>
        {
            if (_vad.FeedRms(rms)) UserStartedTalking?.Invoke();
        };
        _watch.Start();
    }

    public void StopBargeInWatch()
    {
        _watch?.Dispose();
        _watch = null;
    }

    public void StartStreaming(Action<byte[]> onFrame)
    {
        StopStreaming();
        _stream = new PcmCapture(loopback: false, targetRate: 24000, frameMs: 40);
        _stream.Frame += (pcm, _) => onFrame(pcm);
        _stream.Start();
    }

    public void StopStreaming()
    {
        _stream?.Dispose();
        _stream = null;
    }

    public void Play(byte[] pcm24k) => (_player ??= new PcmPlayer()).Add(pcm24k);
    public void ClearPlayback() => _player?.Clear();

    private async Task Run(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception e)
        {
            Problem?.Invoke(e.Message);
        }
    }

    public void Dispose()
    {
        StopBargeInWatch();
        StopStreaming();
        _player?.Dispose();
        _speaker.Dispose();
        _ = _recognizer.DisposeAsync();
    }
}
