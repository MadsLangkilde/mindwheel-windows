using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Connection;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

public enum OnboardingStep { Brain, KnowledgeBase, Projects, Voice, VoiceApi, Tracker, Phone, Background, Done }

public sealed record StepInfo(OnboardingStep Step, string Title, bool Optional);

/// <summary>
/// First run, important settings first: the AI brain, the knowledge base folder and a project, then voice (on by
/// default with Windows speech, nothing to set up), a clearly shown optional API key step because Windows' own
/// recognition is weaker than a real-time voice API, the tracker, pairing a phone, and working in the background.
/// </summary>
public sealed partial class OnboardingViewModel : PageViewModel
{
    public static readonly IReadOnlyList<StepInfo> Steps =
    [
        new(OnboardingStep.Brain, "Your AI", false),
        new(OnboardingStep.KnowledgeBase, "Knowledge base", false),
        new(OnboardingStep.Projects, "Projects", true),
        new(OnboardingStep.Voice, "Voice", false),
        new(OnboardingStep.VoiceApi, "Better voice (optional)", true),
        new(OnboardingStep.Tracker, "Your tracker", true),
        new(OnboardingStep.Phone, "Your phone", true),
        new(OnboardingStep.Background, "In the background", true),
    ];

    public static readonly IReadOnlyList<Choice> Trackers =
    [
        new("azure", "Azure DevOps"), new("jira", "Jira"), new("github", "GitHub Issues"), new("local", "MindWheel's own tracker"), new("none", "I don't track work"),
    ];

    public OnboardingViewModel(AppServices services) : base(services, "Set Up MindWheel") => Phones = new PhonesViewModel(services);

    public PhonesViewModel Phones { get; }
    public ObservableCollection<ToolCheck> Tools { get; } = [];

    public ObservableCollection<Choice> BrainProviders { get; } = [];
    public IReadOnlyList<Choice> ApiProviders => VoiceProviders.All;
    public event Action? Finished;

    [ObservableProperty] private OnboardingStep _step = OnboardingStep.Brain;
    [ObservableProperty] private string? _brain;
    [ObservableProperty] private string? _knowledgeBasePath;
    [ObservableProperty] private int _projectCount;
    [ObservableProperty] private bool _voiceOn = true;
    [ObservableProperty] private string _apiProvider = "openai";
    [ObservableProperty] private string _apiKey = "";
    [ObservableProperty] private bool _apiKeySaved;
    [ObservableProperty] private string _tracker = "azure";
    [ObservableProperty] private string? _trackerSession;
    [ObservableProperty] private string? _pairingProblem;
    [ObservableProperty] private bool _toolsReady;
    [ObservableProperty] private bool _keepWorkingInBackground = true;
    [ObservableProperty] private bool _startAtLogin = true;

    public int Index => Steps.ToList().FindIndex(s => s.Step == Step);
    public StepInfo Current => Steps[Math.Clamp(Index, 0, Steps.Count - 1)];
    public string Progress => Step == OnboardingStep.Done ? "Done" : $"{Index + 1} of {Steps.Count}: {Current.Title}";
    public bool CanGoBack => Index > 0;
    public bool CanSkip => Current.Optional && Step != OnboardingStep.Done;

    /// <summary>What must be done before Next: a brain, and a knowledge base folder.</summary>
    public bool CanGoNext => Step switch
    {
        OnboardingStep.Brain => !string.IsNullOrEmpty(Brain),
        OnboardingStep.KnowledgeBase => !string.IsNullOrEmpty(KnowledgeBasePath),
        _ => true,
    };

    public string VoiceExplanation =>
        $"Talk to MindWheel on this PC or from your phone. It uses the speech recognition and voices built into Windows, with {Services.Brain} doing the thinking. Nothing to set up.";

    public string ApiExplanation =>
        "Recommended on Windows: Windows' built-in recognition is less accurate than a Mac's, especially for Danish and in noisy rooms. " +
        "A real-time voice API hears better, answers faster and sounds more natural. The key is kept in Windows Credential Manager on this PC; " +
        "your phone talks through this PC. If the key stops working, MindWheel switches back to Windows speech by itself.";

    partial void OnStepChanged(OnboardingStep value) => OnPropertyChanged(string.Empty);
    partial void OnBrainChanged(string? value) => OnPropertyChanged(nameof(CanGoNext));
    partial void OnKnowledgeBasePathChanged(string? value) => OnPropertyChanged(nameof(CanGoNext));

    protected override async Task LoadCoreAsync()
    {
        var s = await Api.DataAsync("settings.get");
        Replace(BrainProviders, s.Obj("ai").Objects("providers").Select(p => new Choice(p.Text("id") ?? "", p.Str("name") ?? "")));
        Brain ??= s.Obj("ai").Str("brain");
        VoiceOn = true;
        try
        {
            ProjectCount = (await Api.ProjectsConfigAsync()).Projects.Count;
            var desk = await Services.Rpc.SettingsGetAsync(DesktopKeys.KnowledgeBase);
            KnowledgeBasePath ??= desk.Str("value") ?? desk.Str(DesktopKeys.KnowledgeBase);

        }
        catch (Exception)
        {
            // Older engines: the user picks the folder.
        }
        ApiKeySaved = Services.Secrets?.Exists(VoiceProviders.SecretName(ApiProvider)) == true;
        await LoadToolsAsync(false);
    }

    /// <summary><c>desktop.tools</c>: Claude Code (and signed in), Git for Windows, Python, the plugin, the knowledge base.</summary>
    private async Task LoadToolsAsync(bool refresh)
    {
        try
        {
            var tools = DesktopTools.Parse(await Services.Rpc.CallAsync("desktop.tools", refresh ? Wire.Of(("refresh", true)) : null));
            Replace(Tools, tools.All);
            ToolsReady = tools.Ready;
            if (tools.KnowledgeBase.Ok && tools.KnowledgeBase.Path is { Length: > 0 } kb) KnowledgeBasePath ??= kb;
        }
        catch (Exception e) when (e is RemoteException { IsUnknownMethod: true })
        {
            Tools.Clear();
        }
    }

    /// <summary>After installing something: look again.</summary>
    [RelayCommand] private Task CheckToolsAgainAsync() => LoadToolsAsync(true);

    [RelayCommand]
    private async Task NextAsync()
    {
        if (!CanGoNext) return;
        if (!await SaveStepAsync()) return;
        Step = Index + 1 < Steps.Count ? Steps[Index + 1].Step : OnboardingStep.Done;
        if (Step == OnboardingStep.Phone && Phones.PairingCode is null) await ShowPairingAsync();
        if (Step == OnboardingStep.Done) await FinishAsync();
    }

    [RelayCommand]
    private async Task SkipAsync()
    {
        if (!CanSkip) return;
        Step = Index + 1 < Steps.Count ? Steps[Index + 1].Step : OnboardingStep.Done;
        if (Step == OnboardingStep.Phone && Phones.PairingCode is null) await ShowPairingAsync();
        if (Step == OnboardingStep.Done) await FinishAsync();
    }

    [RelayCommand]
    private void Back()
    {
        if (CanGoBack) Step = Steps[Index - 1].Step;
    }

    private async Task<bool> SaveStepAsync()
    {
        switch (Step)
        {
            case OnboardingStep.Brain:
                return (await RunActionAsync("settings.ai", Wire.Of(("task", "brain"), ("provider", Brain)), reload: false, announce: false))?.Ok == true;
            case OnboardingStep.KnowledgeBase:
                return await Try(() => Services.Rpc.SettingsSetAsync(DesktopKeys.KnowledgeBase, KnowledgeBasePath));
            case OnboardingStep.Voice:
                return (await RunActionAsync("settings.voice", Wire.Of(("engine", "keyless")), reload: false, announce: false))?.Ok == true || !VoiceOn;
            case OnboardingStep.VoiceApi:
                if (ApiKey.Trim().Length > 0) await SaveApiKeyAsync();
                return true;
            case OnboardingStep.Background:
                return await Try(async () =>
                {
                    await Services.Rpc.SettingsSetAsync(DesktopKeys.KeepWorkingInBackground, KeepWorkingInBackground);
                    await Services.Rpc.SettingsSetAsync(DesktopKeys.StartAtLogin, StartAtLogin);
                    Services.Desktop?.Apply(KeepWorkingInBackground, StartAtLogin, true);
                });
            default:
                return true;
        }
    }

    [RelayCommand]
    private async Task PickKnowledgeBaseAsync()
    {
        var path = await Services.Dialogs.PickFolderAsync("Choose the knowledge base folder");
        if (!string.IsNullOrWhiteSpace(path)) KnowledgeBasePath = path;
    }

    [RelayCommand] private void OpenProjects() => Services.Navigator.OpenProjectsEditor(null);

    [RelayCommand]
    private async Task SaveApiKeyAsync()
    {
        var key = ApiKey.Trim();
        if (key.Length == 0 || Services.Secrets is null) return;
        Services.Secrets.Write(VoiceProviders.SecretName(ApiProvider), key);
        ApiKey = "";
        ApiKeySaved = true;
        await RunActionAsync("settings.voice", Wire.Of(("engine", "api")), reload: false, announce: false);
        await RunActionAsync("settings.ai", Wire.Of(("task", "voice"), ("provider", ApiProvider)), reload: false, announce: false);
    }

    /// <summary>Starts a Plan session that checks the tracker connection and walks the user through what's missing.</summary>
    [RelayCommand]
    private async Task ConnectTrackerAsync()
    {
        if (Tracker == "none") return;
        var name = Trackers.First(t => t.Id == Tracker).Title;
        var message = $"Set up MindWheel's tracker connection for {name}: check that it works, walk me through connecting what's missing, and save MindWheel's settings.";
        await Try(async () => TrackerSession = await Api.SessionNewAsync("plan", $"Connect {name}", Scope, message));
    }

    [RelayCommand] private void OpenTrackerSession() { if (TrackerSession is { } id) Services.Navigator.OpenSession(id); }

    /// <summary>A pairing code (<c>remote.pairing.show</c>, which turns phone access on); the QR follows by <c>remote.changed</c>.</summary>
    [RelayCommand]
    private async Task ShowPairingAsync()
    {
        try
        {
            Phones.Apply(RemoteStatus.Parse(await Services.Rpc.CallAsync("remote.pairing.show")));
            PairingProblem = Phones.Status?.Status == "failed" ? Phones.Status.StatusTitle : null;
        }
        catch (Exception e)
        {
            PairingProblem = e.UserMessage();
        }
    }

    public override void Dispose()
    {
        Phones.Dispose();
        base.Dispose();
    }

    private async Task FinishAsync()
    {
        await Try(() => Services.Rpc.SettingsSetAsync(DesktopKeys.OnboardingDone, true));
        if (Phones.IsPairing) await Try(() => Services.Rpc.CallAsync("remote.pairing.hide"));
        Finished?.Invoke();
    }
}
