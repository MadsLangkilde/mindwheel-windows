using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Connection;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

public sealed record AiTask(string Id, string Title, string Provider, string Model);
public sealed record AiProvider(string Id, string Name, IReadOnlyList<string> Models);
public sealed record Choice(string Id, string Title);

/// <summary>One always-allowed tool: what it lets sessions run, and its pattern.</summary>
public sealed record AlwaysAllowedRow(string Pattern)
{
    public string Label => AllowedTools.Label(Pattern);
}

/// <summary>Keys of the desktop's own settings, kept by the engine through <c>settings.get/set</c>. Not named in engine-host.md yet.</summary>
public static class DesktopKeys
{
    public const string KeepWorkingInBackground = "desktop.keepWorkingInBackground";
    public const string StartAtLogin = "desktop.startAtLogin";
    public const string Toasts = "desktop.toasts";
    public const string OnboardingDone = "desktop.onboardingDone";
    public const string KnowledgeBase = "knowledgeBase.path";
}

/// <summary>Voice providers that take an API key, and the Credential Manager name each key goes under.</summary>
public static class VoiceProviders
{
    public static readonly IReadOnlyList<Choice> All =
    [
        new("openai", "OpenAI Realtime"),
        new("gemini", "Gemini Live"),
        new("grok", "Grok Voice"),
    ];

    public static string SecretName(string provider) => $"MindWheel/voice-api/{provider}";
}

/// <summary>
/// Settings: the AI brain and models per task, voice, meetings, general and remote (all from the <c>settings.get</c>
/// action, changed with <c>settings.*</c> actions), plus this PC's own: keep working in the background, start at
/// sign-in, toasts.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(AppServices services) : base(services, "Settings")
    {
        Phones = new PhonesViewModel(services);
        Notifications = new NotificationSettingsViewModel(services, () => Toasts);
    }

    public PhonesViewModel Phones { get; }
    /// <summary>Settings → Notifications (<c>notifications.rules</c>); hidden with an engine from before it.</summary>
    public NotificationSettingsViewModel Notifications { get; }

    /// <summary>Restart MindWheel (<c>app.restart</c>): only with an engine that can.</summary>
    public bool CanRestart => Services.Has("restart");
    [RelayCommand] private Task RestartMindWheelAsync() => RestartMindWheel.RunAsync(Services);
    [RelayCommand] private void OpenSkills() => Services.Navigator.OpenSection("skills");
    [RelayCommand] private void OpenInstances() => Services.Navigator.OpenSection("instances");
    [RelayCommand] private void OpenSharing() => Services.Navigator.OpenSection("sharing");
    [RelayCommand] private void OpenNetwork() => Services.Navigator.OpenSection("network");

    public ObservableCollection<AiTask> Tasks { get; } = [];
    public ObservableCollection<AiProvider> Providers { get; } = [];
    public ObservableCollection<Choice> MeetingLanguages { get; } = [];
    public IReadOnlyList<Choice> VoiceLanguages { get; } = [new("auto", "Same as Windows"), new("da-DK", "Danish"), new("en-US", "English")];
    public IReadOnlyList<Choice> Appearances { get; } = [new("system", "Same as Windows"), new("light", "Light"), new("dark", "Dark")];
    public IReadOnlyList<Choice> OpenIn { get; } = [new("", "Where I left off"), new("plan", "Plan"), new("build", "Build")];
    public IReadOnlyList<Choice> ApiProviders => VoiceProviders.All;

    [ObservableProperty] private string _brain = "";
    [ObservableProperty] private string _voiceEngine = "keyless";
    [ObservableProperty] private string? _voiceProvider;
    [ObservableProperty] private double _voiceRate = 1;
    [ObservableProperty] private string _voiceLanguage = "auto";
    [ObservableProperty] private bool _bargeIn = true;
    [ObservableProperty] private bool _confirmsRisky = true;
    [ObservableProperty] private string _meetingLanguage = "";
    [ObservableProperty] private bool _meetingMicrophone = true;
    [ObservableProperty] private bool _meetingComputerAudio = true;
    [ObservableProperty] private string _appearance = "system";
    [ObservableProperty] private string _openInMode = "";
    [ObservableProperty] private bool _morning;

    /// <summary>Which places' sessions show in Build beside MindWheel's own (<c>outside.source</c>); saved at once.</summary>
    [ObservableProperty] private bool _outsideTerminal = true;
    [ObservableProperty] private bool _outsideDesktop = true;
    [ObservableProperty] private bool _outsideOther;
    /// <summary>The engine knows outside sessions (<c>outside.list</c> answered).</summary>
    [ObservableProperty] private bool _hasOutsideSources;
    private bool _loadingSources;

    partial void OnOutsideTerminalChanged(bool value) => SetSource("terminal", value);
    partial void OnOutsideDesktopChanged(bool value) => SetSource("desktop", value);
    partial void OnOutsideOtherChanged(bool value) => SetSource("other", value);

    private void SetSource(string origin, bool shown)
    {
        if (_loadingSources) return;
        _ = RunActionAsync("outside.source", Wire.Of(("origin", origin), ("shown", shown)), reload: false);
    }

    private async Task LoadOutsideSourcesAsync()
    {
        try
        {
            var r = await Api.RunAsync("outside.list");
            if (!r.Ok) return;
            var on = r.Data.Strings("sources");
            _loadingSources = true;
            OutsideTerminal = on.Contains("terminal");
            OutsideDesktop = on.Contains("desktop");
            OutsideOther = on.Contains("other");
            HasOutsideSources = true;
        }
        catch (Exception)
        {
            // An engine from before outside sessions: the switches stay hidden.
        }
        finally
        {
            _loadingSources = false;
        }
    }
    /// <summary>What every session may run without asking, added with "Always Allow" on a refusal (<c>tools.always_allowed</c>).</summary>
    public ObservableCollection<AlwaysAllowedRow> AlwaysAllowed { get; } = [];
    /// <summary>The engine knows Always Allow; the section stays hidden with one from before it.</summary>
    [ObservableProperty] private bool _hasAlwaysAllowed;
    public bool AlwaysAllowedIsEmpty => AlwaysAllowed.Count == 0;
    public const string AlwaysAllowedEmpty = "Nothing yet. When Claude is refused a command, “Always Allow” lets every session run it from then on.";
    public const string AlwaysAllowedNote = "A team's policy still decides: what it denies stays denied.";

    private async Task LoadAlwaysAllowedAsync()
    {
        try
        {
            var r = await Api.RunAsync("tools.always_allowed");
            if (!r.Ok) return;
            ShowAlwaysAllowed(r.Data.Strings("tools"));
            HasAlwaysAllowed = true;
        }
        catch (Exception)
        {
            // An engine from before Always Allow: the section stays hidden.
        }
    }

    private void ShowAlwaysAllowed(IEnumerable<string> tools)
    {
        Replace(AlwaysAllowed, tools.Select(t => new AlwaysAllowedRow(t)));
        OnPropertyChanged(nameof(AlwaysAllowedIsEmpty));
    }

    /// <summary>Takes one off the list: <c>set</c> with the ones that remain.</summary>
    [RelayCommand]
    private async Task RemoveAlwaysAllowedAsync(AlwaysAllowedRow row)
    {
        var remaining = AlwaysAllowed.Where(r => r.Pattern != row.Pattern).Select(r => r.Pattern).ToList();
        var r = await RunActionAsync("tools.always_allowed", Wire.Of(("set", remaining)), reload: false, announce: false);
        if (r?.Ok != true) return;
        ShowAlwaysAllowed(r.Data["tools"] is JsonArray ? r.Data.Strings("tools") : remaining);
        Services.Notices.Show($"Removed {row.Label}: sessions ask again before running it.", NoticeKind.Success);
    }

    [RelayCommand] private void OpenWorkItemStates() => Services.Navigator.OpenSection("workItemStates");

    [ObservableProperty] private int _calendarMinutes = 15;
    [ObservableProperty] private bool _remoteEnabled;
    [ObservableProperty] private int _remotePort = 7878;
    [ObservableProperty] private bool _keepWorkingInBackground;
    [ObservableProperty] private bool _startAtLogin;
    [ObservableProperty] private bool _toasts = true;
    [ObservableProperty] private string _apiKey = "";
    [ObservableProperty] private string _apiProvider = "openai";
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _pluginPath = "";

    public bool HasApiKey => Services.Secrets?.Exists(VoiceProviders.SecretName(ApiProvider)) == true;
    partial void OnApiProviderChanged(string value) => OnPropertyChanged(nameof(HasApiKey));

    protected override async Task LoadCoreAsync()
    {
        var s = await Api.DataAsync("settings.get");
        var ai = s.Obj("ai");
        Brain = ai.Str("brain") ?? "";
        var tasks = ai.Obj("tasks");
        Replace(Tasks, tasks is null ? [] : tasks.Select(kv => kv.Value as JsonObject is { } t ? new AiTask(kv.Key, t.Str("title") ?? Wire.Humanize(kv.Key), t.Str("provider") ?? "", t.Str("model") ?? "") : null).OfType<AiTask>());
        Replace(Providers, ai.Objects("providers").Select(p => new AiProvider(p.Text("id") ?? "", p.Str("name") ?? "", p.Strings("models"))));
        var voice = s.Obj("voice");
        VoiceEngine = voice.Str("engine") ?? "keyless";
        VoiceProvider = voice.Str("provider");
        VoiceRate = voice.Double("rate") ?? 1;
        VoiceLanguage = voice.Str("language") ?? "auto";
        BargeIn = voice.Bool("bargeIn") ?? true;
        ConfirmsRisky = voice.Bool("confirmsRisky") ?? true;
        var meetings = s.Obj("meetings");
        MeetingLanguage = meetings.Str("language") ?? "";
        Replace(MeetingLanguages, meetings.Objects("languages").Select(l => new Choice(l.Text("id") ?? "", l.Str("name") ?? "")));
        MeetingMicrophone = meetings.Bool("microphone") ?? true;
        MeetingComputerAudio = meetings.Bool("computerAudio") ?? true;
        var general = s.Obj("general");
        Appearance = general.Str("appearance") ?? "system";
        OpenInMode = general.Str("openIn") ?? "";
        Morning = general.Bool("morning") ?? false;
        CalendarMinutes = general.Int("calendarMinutes") ?? 15;
        var remote = s.Obj("remote");
        RemoteEnabled = remote.Bool("enabled") ?? false;
        RemotePort = remote.Int("port") ?? 7878;
        try
        {
            var desk = await Services.Rpc.SettingsGetAsync();
            KeepWorkingInBackground = desk.Bool(DesktopKeys.KeepWorkingInBackground) ?? false;
            StartAtLogin = desk.Bool(DesktopKeys.StartAtLogin) ?? false;
            Toasts = desk.Bool(DesktopKeys.Toasts) ?? true;
            UserName = desk.Str("user.name") ?? "";
            PluginPath = desk.Str("plugin.path") ?? "";
        }
        catch (Exception)
        {
            // An engine without settings.get keeps the defaults.
        }
        await LoadOutsideSourcesAsync();
        await LoadAlwaysAllowedAsync();
        OnPropertyChanged(string.Empty);
        await Notifications.LoadAsync();
        await Phones.LoadAsync();
    }

    [RelayCommand]
    private async Task PickPluginAsync()
    {
        var path = await Services.Dialogs.PickFolderAsync("Choose your own kb plugin folder (with scripts/kb.py)");
        if (!string.IsNullOrWhiteSpace(path)) PluginPath = path;
    }

    public override void Dispose()
    {
        Phones.Dispose();
        Notifications.Dispose();
        base.Dispose();
    }

    [RelayCommand] private Task SetModelAsync((string Task, string Model) p) => RunActionAsync("settings.ai", Wire.Of(("task", p.Task), ("model", p.Model)));
    [RelayCommand] private Task SetBrainAsync(string provider) => RunActionAsync("settings.ai", Wire.Of(("task", "brain"), ("provider", provider)));

    [RelayCommand]
    private Task SaveVoiceAsync() => RunActionAsync("settings.voice", Wire.Of(("engine", VoiceEngine), ("rate", VoiceRate), ("language", VoiceLanguage), ("barge_in", BargeIn)));

    [RelayCommand]
    private Task SaveMeetingsAsync() => RunActionAsync("settings.meetings", Wire.Of(("language", MeetingLanguage.Length > 0 ? MeetingLanguage : null), ("microphone", MeetingMicrophone), ("computer_audio", MeetingComputerAudio)));

    [RelayCommand]
    private Task SaveGeneralAsync() => RunActionAsync("settings.general", Wire.Of(("appearance", Appearance), ("open_in", OpenInMode), ("morning", Morning), ("calendar_minutes", CalendarMinutes)));

    [RelayCommand]
    private async Task SaveDesktopAsync()
    {
        await Try(async () =>
        {
            await Services.Rpc.SettingsSetAsync(DesktopKeys.KeepWorkingInBackground, KeepWorkingInBackground);
            await Services.Rpc.SettingsSetAsync(DesktopKeys.StartAtLogin, StartAtLogin);
            await Services.Rpc.SettingsSetAsync(DesktopKeys.Toasts, Toasts);
            await Services.Rpc.SettingsSetAsync("user.name", UserName.Trim().Length > 0 ? UserName.Trim() : null);
            await Services.Rpc.SettingsSetAsync("plugin.path", PluginPath.Trim().Length > 0 ? PluginPath.Trim() : null);
            Services.Desktop?.Apply(KeepWorkingInBackground, StartAtLogin, Toasts);
        }, "Saved.");
    }

    /// <summary>Stores the key in Credential Manager (never sent to the engine), then switches voice to the API engine.</summary>
    [RelayCommand]
    private async Task SaveApiKeyAsync()
    {
        var key = ApiKey.Trim();
        if (key.Length == 0) return;
        if (Services.Secrets is null)
        {
            Services.Notices.Show("This PC can't store keys.", NoticeKind.Problem);
            return;
        }
        Services.Secrets.Write(VoiceProviders.SecretName(ApiProvider), key);
        ApiKey = "";
        OnPropertyChanged(nameof(HasApiKey));
        VoiceEngine = "api";
        await RunActionAsync("settings.voice", Wire.Of(("engine", "api")));
        await RunActionAsync("settings.ai", Wire.Of(("task", "voice"), ("provider", ApiProvider)));
    }

    [RelayCommand]
    private async Task RemoveApiKeyAsync()
    {
        Services.Secrets?.Delete(VoiceProviders.SecretName(ApiProvider));
        OnPropertyChanged(nameof(HasApiKey));
        VoiceEngine = "keyless";
        await RunActionAsync("settings.voice", Wire.Of(("engine", "keyless")));
    }
}
