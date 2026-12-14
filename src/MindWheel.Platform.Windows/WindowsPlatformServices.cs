using System.Diagnostics;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;
using Windows.Storage.Pickers;

namespace MindWheel.Platform.Windows;

/// <summary>The window the services belong to: for pickers (which need its handle) and running on its UI thread.</summary>
public interface IWindowHost
{
    IntPtr WindowHandle { get; }
    Task<T> RunOnUiAsync<T>(Func<Task<T>> work);
}

/// <summary>
/// engine-host.md's platform services, with WinRT and WASAPI. Kept thin: the protocol side (parameters, errors,
/// events) is in <see cref="PlatformServiceDispatcher"/>, which is tested on its own.
/// </summary>
public sealed class WindowsPlatformServices : IPlatformServices, IAsyncDisposable
{
    private readonly IWindowHost _host;
    private readonly Func<bool> _toastsOn;
    private readonly Func<BinaryFrame, Task<bool>> _sendFrame;
    private readonly ContinuousRecognizer _speech = new();
    private readonly ContinuousRecognizer _meetingMic = new();
    private readonly Speaker _speaker = new();
    private PcmCapture? _levels;
    private PcmCapture? _system;
    private long _systemSeq;

    /// <param name="sendFrame">Sends computer audio to the engine while a meeting captures it (see BinaryFrame.MeetingAudio).</param>
    public WindowsPlatformServices(IWindowHost host, Func<bool> toastsOn, Func<BinaryFrame, Task<bool>> sendFrame)
    {
        _host = host;
        _toastsOn = toastsOn;
        _sendFrame = sendFrame;
        _speech.Partial += t => Events?.SpeechPartial(t);
        _speech.Final += t => Events?.SpeechFinal(t);
        _speech.Error += m => Events?.SpeechError(m);
        _meetingMic.Partial += t => Events?.Transcript(CaptureSource.Microphone, t, false, DateTimeOffset.Now);
        _meetingMic.Final += t => Events?.Transcript(CaptureSource.Microphone, t, true, DateTimeOffset.Now);
        _meetingMic.Error += m => Events?.SpeechError(m);
        _speaker.Done += (id, interrupted) => Events?.SpeakDone(id, interrupted);
    }

    public IPlatformEvents? Events { get; set; }

    public async Task StartSpeechAsync(SpeechOptions options, CancellationToken ct = default)
    {
        await _speech.StartAsync(options.Language);
        if (options.Mode == SpeechMode.Conversation)
        {
            _levels?.Dispose();
            _levels = new PcmCapture(loopback: false, targetRate: 16000, frameMs: 20);
            _levels.Frame += (_, rms) => Events?.SpeechLevel(rms);
            _levels.Start();
        }
    }

    public async Task StopSpeechAsync(CancellationToken ct = default)
    {
        _levels?.Dispose();
        _levels = null;
        await _speech.StopAsync();
    }

    public Task SpeakAsync(SpeakRequest request, CancellationToken ct = default)
    {
        _speaker.Enqueue(request.Id, request.Text, request.Voice, request.Rate);
        return Task.CompletedTask;
    }

    public Task StopSpeakingAsync(CancellationToken ct = default)
    {
        _speaker.StopAll();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync(CancellationToken ct = default) => Task.FromResult(Speaker.Voices());

    /// <summary>
    /// The microphone is transcribed here with the Windows recogniser. Computer audio can't be: the recogniser only
    /// listens to the default microphone, so it goes to the engine as audio frames for it to transcribe.
    /// </summary>
    public async Task SetAudioCaptureAsync(CaptureSource source, bool on, CancellationToken ct = default)
    {
        var mic = source is CaptureSource.Microphone or CaptureSource.Both;
        var system = source is CaptureSource.System or CaptureSource.Both;
        if (mic)
        {
            if (on) await _meetingMic.StartAsync("auto");
            else await _meetingMic.StopAsync();
        }
        if (system)
        {
            _system?.Dispose();
            _system = null;
            if (on)
            {
                _systemSeq = -1;
                _system = new PcmCapture(loopback: true, targetRate: 16000);
                _system.Frame += (pcm, rms) => _ = _sendFrame(BinaryFrame.MeetingAudio("system", Interlocked.Increment(ref _systemSeq), pcm));
                _system.Start();
            }
        }
    }

    public Task<string> ReadScreenTextAsync(string? display, CancellationToken ct = default) => ScreenText.ReadAsync(display);

    public Task NotifyAsync(NotifyRequest request, CancellationToken ct = default)
    {
        if (!_toastsOn()) return Task.CompletedTask;
        var builder = new AppNotificationBuilder().AddText(request.Title);
        if (request.Body.Length > 0) builder.AddText(request.Body);
        builder.AddArgument("action", request.Action ?? "");
        AppNotificationManager.Default.Show(builder.BuildNotification());
        return Task.CompletedTask;
    }

    /// <summary>A toast's action (<c>&lt;screen&gt;[:&lt;id&gt;]</c>) from its click; the app navigates and tells the engine.</summary>
    public static string? ToastAction(AppNotificationActivatedEventArgs args) =>
        args.Arguments.TryGetValue("action", out var action) && !string.IsNullOrEmpty(action) ? action : null;

    public Task<string?> PickFolderAsync(string title, CancellationToken ct = default) => _host.RunOnUiAsync(async () =>
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, CommitButtonText = "Choose" };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _host.WindowHandle);
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    });

    public Task OpenAsync(string target, CancellationToken ct = default)
    {
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        _levels?.Dispose();
        _system?.Dispose();
        await _speech.DisposeAsync();
        await _meetingMic.DisposeAsync();
        _speaker.Dispose();
    }
}
