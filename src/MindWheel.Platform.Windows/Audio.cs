using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace MindWheel.Platform.Windows;

/// <summary>
/// Captures a WASAPI device (the microphone, or the computer's output as loopback) and hands out PCM16 mono frames at
/// <see cref="TargetRate"/>, plus each frame's RMS level for barge-in.
/// </summary>
internal sealed class PcmCapture : IDisposable
{
    private readonly IWaveIn _capture;
    private readonly BufferedWaveProvider _buffer;
    private readonly ISampleProvider _resampled;
    private readonly int _frameSamples;
    private readonly float[] _floats;
    private int _filled;

    public PcmCapture(bool loopback, int targetRate, int frameMs = 40)
    {
        TargetRate = targetRate;
        _capture = loopback ? new WasapiLoopbackCapture() : new WasapiCapture(new MMDeviceEnumerator().GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications), true, 20);
        _buffer = new BufferedWaveProvider(_capture.WaveFormat) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(2), ReadFully = false };
        ISampleProvider samples = _buffer.ToSampleProvider();
        if (samples.WaveFormat.Channels > 1) samples = new DownmixToMono(samples);
        _resampled = samples.WaveFormat.SampleRate == targetRate ? samples : new WdlResamplingSampleProvider(samples, targetRate);
        _frameSamples = targetRate * frameMs / 1000;
        _floats = new float[_frameSamples];
        _capture.DataAvailable += (_, e) =>
        {
            _buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
            Pump();
        };
    }

    public int TargetRate { get; }
    public event Action<byte[], double>? Frame;

    public void Start() => _capture.StartRecording();
    public void Stop() => _capture.StopRecording();

    private void Pump()
    {
        while (true)
        {
            var read = _resampled.Read(_floats, _filled, _frameSamples - _filled);
            if (read <= 0) return;
            _filled += read;
            if (_filled < _frameSamples) continue;
            _filled = 0;
            var pcm = new byte[_frameSamples * 2];
            double sum = 0;
            for (var i = 0; i < _frameSamples; i++)
            {
                var s = Math.Clamp(_floats[i], -1f, 1f);
                sum += s * s;
                var v = (short)(s * short.MaxValue);
                pcm[2 * i] = (byte)v;
                pcm[2 * i + 1] = (byte)(v >> 8);
            }
            Frame?.Invoke(pcm, Math.Sqrt(sum / _frameSamples));
        }
    }

    public void Dispose()
    {
        try
        {
            _capture.StopRecording();
        }
        catch (Exception)
        {
            // Already stopped.
        }
        _capture.Dispose();
    }

    private sealed class DownmixToMono(ISampleProvider source) : ISampleProvider
    {
        private float[] _buffer = [];
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            var channels = source.WaveFormat.Channels;
            var needed = count * channels;
            if (_buffer.Length < needed) _buffer = new float[needed];
            var read = source.Read(_buffer, 0, needed);
            var frames = read / channels;
            for (var f = 0; f < frames; f++)
            {
                float sum = 0;
                for (var c = 0; c < channels; c++) sum += _buffer[f * channels + c];
                buffer[offset + f] = sum / channels;
            }
            return frames;
        }
    }
}

/// <summary>Plays the API voice engine's PCM16 mono 24 kHz audio; <see cref="Clear"/> drops what's queued (barge-in).</summary>
internal sealed class PcmPlayer : IDisposable
{
    private readonly BufferedWaveProvider _buffer = new(new WaveFormat(24000, 16, 1)) { DiscardOnBufferOverflow = true, BufferDuration = TimeSpan.FromSeconds(30) };
    private readonly WasapiOut _out = new(AudioClientShareMode.Shared, 60);

    public PcmPlayer()
    {
        _out.Init(_buffer);
        _out.Play();
    }

    public void Add(byte[] pcm) => _buffer.AddSamples(pcm, 0, pcm.Length);
    public void Clear() => _buffer.ClearBuffer();

    public void Dispose()
    {
        _out.Stop();
        _out.Dispose();
    }
}
