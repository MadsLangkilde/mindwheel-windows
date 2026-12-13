using H.NotifyIcon;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppNotifications;
using Mindmill.App.Services;
using Mindmill.Client.Connection;
using Mindmill.Client.Engine;
using Mindmill.Client.Json;
using Mindmill.Client.Phones;
using Mindmill.Client.Platform;
using Mindmill.Client.Rpc;
using Mindmill.Client.Transport;
using Mindmill.Platform.Windows;
using Mindmill.ViewModels.Settings;
using Mindmill.ViewModels.Shell;

namespace Mindmill.App;

/// <summary>
/// Starts the engine connection, gives the engine this PC's platform services, and shows the window. Closing the
/// window keeps Mindmill in the notification area when "Keep working in the background" is on.
/// </summary>
public partial class App : Application, Mindmill.ViewModels.Infrastructure.IDesktopIntegration
{
    private MainWindow? _window;
    private EngineConnection? _connection;
    private WindowsPlatformServices? _services;
    private WindowsVoiceDevice? _voice;
    private TaskbarIcon? _tray;
    private PhoneFront? _phones;
    private SystemNetworkInfo? _network;
    private PlatformServiceDispatcher? _dispatcher;
    private bool _quitting;
    private static App? _current;

    public App()
    {
        InitializeComponent();
        _current = this;
    }

    /// <summary>A second launch was redirected here (Program.Main): show the window.</summary>
    public static void ActivatedAgain() => _current?._window?.DispatcherQueue.TryEnqueue(() => _current.ShowWindow());

    public static ShellViewModel? Shell { get; private set; }
    public static UpdateCheckViewModel? Updates { get; private set; }
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    public static bool KeepWorkingInBackground { get; set; }
    public static bool ToastsOn { get; set; } = true;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        var ui = new WinUiDispatcher(_window.DispatcherQueue);
        var host = new WindowHost(_window);
        var rpc = new RpcChannel();
        _connection = new EngineConnection(new EngineLocator(new SystemEngineEnvironment()), new WebSocketConnector(), rpc);
        _services = new WindowsPlatformServices(host, () => ToastsOn, f => rpc.SendFrameAsync(f));
        var microphone = new MicrophoneOwner();
        var connection = _connection;
        _phones = new PhoneFront(() => connection.CurrentEngine, new StoreCertificateSource());
        _network = new SystemNetworkInfo();
        _dispatcher = new PlatformServiceDispatcher(_services, rpc, microphone, _phones, _network);
        _voice = new WindowsVoiceDevice();

        AppNotificationManager.Default.NotificationInvoked += (_, e) =>
        {
            var action = WindowsPlatformServices.ToastAction(e);
            _dispatcher?.ToastClicked(action);
            ui.Post(() =>
            {
                ShowWindow();
                Shell?.ToastClicked(action);
            });
        };
        AppNotificationManager.Default.Register();

        var services = _services;
        Shell = new ShellViewModel(rpc, rpc.Events, ui, new ContentDialogs(_window), _connection, _voice,
            target => services.OpenAsync(target), frames: rpc, secrets: new CredentialSecretStore(), microphone: microphone);
        Shell.Services.Desktop = this;
        Shell.Services.Terminal = new WindowsTerminal();
        Shell.Services.Layout = new Mindmill.ViewModels.Infrastructure.FileLayoutStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mindmill", "layout.json"));
        Shell.BringToFront += ShowWindow;
        _connection.StateChanged += s =>
        {
            if (s is ConnectionState.Connected) ui.Post(() => _ = LoadDesktopSettingsAsync(rpc));
        };

        _window.Attach(Shell);
        Updates = new UpdateCheckViewModel(Shell.Services, RunningVersion(), FetchAsync);
        _window.Attach(Updates);
        _ = Updates.CheckAsync(quiet: true);
        _window.AppWindow.Closing += (_, e) =>
        {
            if (_quitting || !KeepWorkingInBackground) return;
            e.Cancel = true;
            _window.AppWindow.Hide();
        };
        _window.Closed += async (_, _) => await ShutDownAsync();
        CreateTray();
        _connection.Start();
        if (!Environment.GetCommandLineArgs().Contains("--background")) _window.Activate();
    }

    /// <summary>The version this build carries (InformationalVersion without the commit suffix).</summary>
    private static string? RunningVersion()
    {
        var info = typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
        return info?.Split('+')[0];
    }

    private static async Task<string> FetchAsync(Uri url, string userAgent, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(userAgent);
        using var response = await Http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct);
    }

    /// <summary>Settings → This PC, and onboarding's last step.</summary>
    public void Apply(bool keepWorkingInBackground, bool startAtLogin, bool toasts)
    {
        KeepWorkingInBackground = keepWorkingInBackground;
        ToastsOn = toasts;
        try
        {
            StartupEntry.Set(startAtLogin, Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Mindmill.exe"));
        }
        catch (Exception e)
        {
            Shell?.Notices.Show($"Couldn't change starting at sign-in: {e.Message}", Mindmill.ViewModels.Infrastructure.NoticeKind.Problem);
        }
    }

    private static async Task LoadDesktopSettingsAsync(IRpc rpc)
    {
        try
        {
            var s = await rpc.SettingsGetAsync();
            KeepWorkingInBackground = s.Bool(DesktopKeys.KeepWorkingInBackground) ?? false;
            ToastsOn = s.Bool(DesktopKeys.Toasts) ?? true;
        }
        catch (Exception)
        {
            // An engine without settings.get: closing the window quits.
        }
    }

    private void CreateTray()
    {
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open Mindmill" };
        open.Click += (_, _) => ShowWindow();
        var voice = new MenuFlyoutItem { Text = "Talk to Mindmill" };
        voice.Click += (_, _) =>
        {
            ShowWindow();
            Shell?.Navigate("voice");
        };
        var quit = new MenuFlyoutItem { Text = "Quit Mindmill" };
        quit.Click += (_, _) => Quit();
        menu.Items.Add(open);
        menu.Items.Add(voice);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(quit);
        _tray = new TaskbarIcon
        {
            ToolTipText = "Mindmill",
            IconSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "Mindmill.png"))),
            ContextFlyout = menu,
            LeftClickCommand = new CommunityToolkit.Mvvm.Input.RelayCommand(ShowWindow),
        };
        _tray.ForceCreate();
    }

    private void ShowWindow()
    {
        if (_window is null) return;
        _window.AppWindow.Show();
        _window.Activate();
    }

    private void Quit()
    {
        _quitting = true;
        _window?.Close();
    }

    private async Task ShutDownAsync()
    {
        _tray?.Dispose();
        AppNotificationManager.Default.Unregister();
        Shell?.Dispose();
        _voice?.Dispose();
        if (_phones is not null) await _phones.DisposeAsync();
        _network?.Dispose();
        if (_services is not null) await _services.DisposeAsync();
        if (_connection is not null) await _connection.DisposeAsync();
        Exit();
    }
}
