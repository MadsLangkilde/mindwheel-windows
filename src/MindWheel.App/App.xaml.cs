using H.NotifyIcon;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppNotifications;
using MindWheel.App.Services;
using MindWheel.Client.Connection;
using MindWheel.Client.Engine;
using MindWheel.Client.Json;
using MindWheel.Client.Phones;
using MindWheel.Client.Platform;
using MindWheel.Client.Rpc;
using MindWheel.Client.Structure;
using MindWheel.Client.Transport;
using MindWheel.Platform.Windows;
using MindWheel.ViewModels.Settings;
using MindWheel.ViewModels.Shell;

namespace MindWheel.App;

/// <summary>
/// Starts the engine connection, gives the engine this PC's platform services, and shows the window. Closing the
/// window keeps MindWheel in the notification area when "Keep working in the background" is on.
/// </summary>
public partial class App : Application, MindWheel.ViewModels.Infrastructure.IDesktopIntegration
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
    /// <summary>For the setup file of an update: tens of megabytes on a slow line.</summary>
    private static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    private AppUpdater? _updater;
    public static bool KeepWorkingInBackground { get; set; }
    /// <summary>Whether a toast shows now: This PC's switch, and Settings → Notifications' "only when MindWheel isn't in front".</summary>
    public static ToastGate Toasts { get; } = new();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        var ui = new WinUiDispatcher(_window.DispatcherQueue);
        var host = new WindowHost(_window);
        var rpc = new RpcChannel();
        var updateHost = new WindowsUpdateHost(QuitForUpdateAsync);
        var version = RunningVersion();
        // The engine says which MindWheel runs (hello.appVersion), so a phone can offer an update: only for an installed copy.
        var engineArguments = version is not null && updateHost.CannotUpdate() is null ? new[] { "--app-version", version } : Array.Empty<string>();
        _connection = new EngineConnection(new EngineLocator(new SystemEngineEnvironment(extraArguments: engineArguments)), new WebSocketConnector(), rpc);
        _updater = new AppUpdater(version, updateHost, FetchAsync, AppUpdater.HttpDownload(DownloadHttp, version));
        _services = new WindowsPlatformServices(host, Toasts.Allows, f => rpc.SendFrameAsync(f));
        _window.Activated += (_, e) => Toasts.WindowInFront = e.WindowActivationState != WindowActivationState.Deactivated;
        var microphone = new MicrophoneOwner();
        var connection = _connection;
        _phones = new PhoneFront(() => connection.CurrentEngine, new StoreCertificateSource());
        _network = new SystemNetworkInfo();
        _dispatcher = new PlatformServiceDispatcher(_services, rpc, microphone, _phones, _network, _updater);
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
        Shell.Services.Layout = new MindWheel.ViewModels.Infrastructure.FileLayoutStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindWheel", "layout.json"));
        Shell.BringToFront += ShowWindow;
        _connection.StateChanged += s =>
        {
            if (s is ConnectionState.Connected) ui.Post(() => _ = LoadDesktopSettingsAsync(rpc));
        };

        _window.Attach(Shell);
        Updates = new UpdateCheckViewModel(Shell.Services, version, FetchAsync, _updater);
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
        Toasts.ToastsOn = toasts;
        try
        {
            StartupEntry.Set(startAtLogin, Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MindWheel.exe"));
        }
        catch (Exception e)
        {
            Shell?.Notices.Show($"Couldn't change starting at sign-in: {e.Message}", MindWheel.ViewModels.Infrastructure.NoticeKind.Problem);
        }
    }

    private static async Task LoadDesktopSettingsAsync(IRpc rpc)
    {
        try
        {
            var s = await rpc.SettingsGetAsync();
            KeepWorkingInBackground = s.Bool(DesktopKeys.KeepWorkingInBackground) ?? false;
            Toasts.ToastsOn = s.Bool(DesktopKeys.Toasts) ?? true;
        }
        catch (Exception)
        {
            // An engine without settings.get: closing the window quits.
        }
        try
        {
            var rules = await new MindWheel.Client.Actions.ActionRunner(rpc, _ => Task.FromResult(false)).RunAsync("notifications.rules");
            Toasts.OnlyInBackground = rules.Ok && rules.Data.Bool("onlyInBackground") != false && rules.Data["kinds"] is not null;
        }
        catch (Exception)
        {
            // An engine from before notification rules: toasts show while the window is in front too.
            Toasts.OnlyInBackground = false;
        }
    }

    public void NotificationRulesChanged(bool onlyInBackground) => Toasts.OnlyInBackground = onlyInBackground;

    public void ExpectTestNotification() => Toasts.ExpectTest();

    private void CreateTray()
    {
        var menu = new MenuFlyout();
        var open = new MenuFlyoutItem { Text = "Open MindWheel" };
        open.Click += (_, _) => ShowWindow();
        var voice = new MenuFlyoutItem { Text = "Talk to MindWheel" };
        voice.Click += (_, _) =>
        {
            ShowWindow();
            Shell?.Navigate("voice");
        };
        var quit = new MenuFlyoutItem { Text = "Quit MindWheel" };
        quit.Click += (_, _) => Quit();
        menu.Items.Add(open);
        menu.Items.Add(voice);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(quit);
        _tray = new TaskbarIcon
        {
            ToolTipText = "MindWheel",
            IconSource = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "MindWheel.png"))),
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

    /// <summary>The setup file of an update runs and waits for MindWheel to go: quit, whatever "keep working in the background" says.</summary>
    private Task QuitForUpdateAsync()
    {
        _window?.DispatcherQueue.TryEnqueue(Quit);
        return Task.CompletedTask;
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
