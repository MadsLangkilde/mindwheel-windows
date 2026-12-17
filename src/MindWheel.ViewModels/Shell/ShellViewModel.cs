using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Connection;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Actions;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Editors;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Knowledge;
using MindWheel.ViewModels.Plan;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;
using MindWheel.ViewModels.Voice;

namespace MindWheel.ViewModels.Shell;

/// <summary>A sidebar row, or a group heading (Planning, Work, Sessions) when <see cref="IsHeader"/>.</summary>
public sealed record SidebarItem(string Id, string Title, string Glyph, int? Count, int NeedsYou, bool IsHeader = false)
{
    public bool HasBadge => NeedsYou > 0;
    public string CountText => Count is > 0 ? Count.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
}

/// <summary>SF Symbol names from <c>app.structure</c> to Segoe Fluent Icons glyphs.</summary>
public static class IconMap
{
    private static readonly Dictionary<string, string> Map = new()
    {
        ["house"] = "", ["sun.max"] = "", ["bell"] = "", ["target"] = "", ["flag"] = "",
        ["folder"] = "", ["bubble.left.and.text.bubble.right"] = "", ["bubble.left.and.bubble.right"] = "",
        ["tray"] = "", ["tray.full"] = "", ["checkmark.seal"] = "", ["person.2"] = "", ["person.3"] = "",
        ["lightbulb"] = "", ["binoculars"] = "", ["binoculars.fill"] = "", ["doc.text"] = "",
        ["list.bullet"] = "", ["checklist"] = "", ["arrow.triangle.pull"] = "", ["arrow.triangle.branch"] = "",
        ["building.columns"] = "", ["link"] = "", ["books.vertical"] = "", ["gearshape.2"] = "",
        ["gearshape"] = "", ["hammer"] = "", ["testtube.2"] = "", ["calendar"] = "", ["square.grid.2x2"] = "",
        ["archivebox"] = "", ["mic"] = "", ["sparkles"] = "", ["chart.bar"] = "",
    };

    private static readonly Dictionary<string, string> BySection = new()
    {
        ["today"] = "sun.max", ["reminders"] = "bell", ["goals"] = "target", ["project"] = "folder", ["sessions"] = "bubble.left.and.text.bubble.right",
        ["inbox"] = "tray", ["decisions"] = "checkmark.seal", ["meetings"] = "person.2", ["discussions"] = "bubble.left.and.bubble.right",
        ["ideas"] = "lightbulb", ["research"] = "binoculars", ["facts"] = "doc.text", ["followups"] = "checklist", ["references"] = "link",
        ["backlog"] = "list.bullet", ["pullRequests"] = "arrow.triangle.pull", ["architecture"] = "building.columns", ["overview"] = "square.grid.2x2",
        ["factories"] = "gearshape.2", ["testing"] = "testtube.2", ["archived"] = "archivebox", ["strategies"] = "books.vertical",
    };

    public static string Glyph(string? icon, string sectionId)
    {
        if (!string.IsNullOrEmpty(icon) && Map.TryGetValue(icon, out var g)) return g;
        if (sectionId.StartsWith("scope:", StringComparison.Ordinal)) return Map["folder"];
        return BySection.TryGetValue(sectionId, out var name) ? Map[name] : "";
    }
}

/// <summary>
/// The window: connection state, Plan/Build switch, project switcher, sidebar from <c>app.structure</c>, the notice
/// bar, and the page on show. It is also the navigator every page uses.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, INavigator, IDisposable
{
    private readonly IConnectionStatus _connection;
    private readonly IVoiceDevice? _voiceDevice;
    private readonly Func<string, Task>? _openExternal;
    private readonly List<IDisposable> _subscriptions = [];
    private AppStructure _structure = AppStructure.Default();
    private bool _onboardingChecked;

    public ShellViewModel(
        IRpc rpc, IEventSource events, IUiDispatcher ui, IDialogs dialogs, IConnectionStatus connection,
        IVoiceDevice? voiceDevice = null, Func<string, Task>? openExternal = null, TimeProvider? time = null,
        IBinaryChannel? frames = null, ISecretStore? secrets = null, MindWheel.Client.Platform.MicrophoneOwner? microphone = null)
    {
        Services = new AppServices(rpc, events, ui, dialogs, this, time, frames, secrets, microphone);
        _connection = connection;
        _voiceDevice = voiceDevice;
        _openExternal = openExternal;
        connection.StateChanged += s => ui.Post(() => OnConnection(s));
        _subscriptions.Add(events.Subscribe("index.changed", ev => ui.Post(() => _ = RefreshStructureAsync())));
        _subscriptions.Add(events.Subscribe("factory.changed", ev => ui.Post(() => _ = RefreshStructureAsync())));
        _subscriptions.Add(events.Subscribe("projects.changed", ev => ui.Post(() => _ = ProjectsChangedAsync())));
        _subscriptions.Add(events.Subscribe("desktop.notice", e => ui.Post(() =>
        {
            if (e.Data.Str("text") is { Length: > 0 } t) Notices.Show(t);
        })));
        _subscriptions.Add(events.Subscribe("desktop.needsYou", e => ui.Post(() => ApplyNeedsYou(NeedsYou.Parse(e.Data)))));
        _subscriptions.Add(events.Subscribe("desktop.state", e => ui.Post(() => ApplyState(DesktopState.Parse(e.Data), fromEvent: true))));
        _subscriptions.Add(events.Subscribe("desktop.show", e => ui.Post(() => Show(e.Data.Str("screen") ?? "", e.Data.Text("id")))));
        _subscriptions.Add(events.Subscribe("usage.changed", e => ui.Post(() => Services.Usage.Usage = MindWheel.Client.Protocol.Usage.Parse(e.Data))));
        OnConnection(connection.State);
    }

    public AppServices Services { get; }
    public NoticeBarViewModel Notices => Services.Notices;
    public ObservableCollection<SidebarItem> Sidebar { get; } = [];
    public ObservableCollection<ScopeGroup> ScopeGroups { get; } = [];
    /// <summary>The toolbar's project picker: scopes by project, combined scopes, and the project commands.</summary>
    public ObservableCollection<ScopeMenuItem> ScopeMenu { get; } = [];

    /// <summary>Sessions waiting for the user (<c>desktop.state</c> / <c>desktop.needsYou</c>).</summary>
    public ObservableCollection<SessionInfo> NeedsYouItems { get; } = [];

    [ObservableProperty] private Mode _mode = Mode.Plan;
    [ObservableProperty] private string? _selectedSection;
    [ObservableProperty] private PageViewModel? _page;
    [ObservableProperty] private Scope? _currentScope;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private string? _connectionText;
    [ObservableProperty] private string? _connectionTips;
    [ObservableProperty] private bool _canRetry;
    [ObservableProperty] private int _needsYouTotal;
    [ObservableProperty] private string _engineName = "MindWheel";
    [ObservableProperty] private int _factoryQuestions;
    [ObservableProperty] private string? _loadError;
    /// <summary>The instance open, when it isn't the main one: shown beside the MindWheel picker.</summary>
    [ObservableProperty] private string? _instanceName;

    public UsageState Usage => Services.Usage;

    public bool IsPlan => Mode == Mode.Plan;
    public bool IsBuild => Mode == Mode.Build;
    public int PlanNeedsYou => _structure.NeedsYou(Mode.Plan);
    public int BuildNeedsYou => _structure.NeedsYou(Mode.Build);
    public string ScopeTitle => CurrentScope?.Label ?? "No project";

    partial void OnModeChanged(Mode value)
    {
        OnPropertyChanged(nameof(IsPlan));
        OnPropertyChanged(nameof(IsBuild));
    }

    partial void OnCurrentScopeChanged(Scope? value) => OnPropertyChanged(nameof(ScopeTitle));

    private void OnConnection(ConnectionState s)
    {
        IsConnected = s.IsConnected;
        switch (s)
        {
            case ConnectionState.Connected c:
                ConnectionText = null;
                ConnectionTips = null;
                CanRetry = false;
                ApplyHello(c.Hello);
                _ = AfterConnectAsync();
                break;
            case ConnectionState.Starting st:
                ConnectionText = st.StartingEngine ? "Starting MindWheel's engine…" : "Connecting to MindWheel's engine…";
                CanRetry = false;
                break;
            case ConnectionState.Connecting:
                ConnectionText = "Connecting to MindWheel's engine…";
                CanRetry = false;
                break;
            case ConnectionState.Reconnecting r:
                ConnectionText = $"{r.Problem.Message} Trying again…";
                ConnectionTips = null;
                CanRetry = true;
                break;
            case ConnectionState.Unreachable u:
                ConnectionText = u.Problem.Message;
                ConnectionTips = string.Join("\n", u.Problem.Tips);
                CanRetry = true;
                break;
            case ConnectionState.Stopped:
                ConnectionText = "Not connected.";
                CanRetry = true;
                break;
        }
    }

    private void ApplyHello(HelloInfo hello)
    {
        Services.Hello = hello;
        EngineName = hello.Name;
        InstanceName = hello.Instance is { Id: not "main" } i ? i.Name : null;
        Services.Brain = hello.Brain;
        Services.KbSections = hello.Sections;
        Replace(ScopeGroups, Scopes.Grouped(hello.Scopes));
        var id = Scopes.Resolve(Services.Scope, hello.Scope, hello.Scopes);
        Services.Scope = id;
        CurrentScope = hello.Scopes.FirstOrDefault(x => x.Id == id);
        _ = RefreshScopeMenuAsync(hello);
    }

    private async Task RefreshScopeMenuAsync(HelloInfo hello)
    {
        MindWheel.Client.Config.ProjectsConfig? config = null;
        try
        {
            config = await Services.Api.ProjectsConfigAsync();
        }
        catch (Exception)
        {
            // Without the projects' configuration, combined scopes show by their own title.
        }
        Replace(ScopeMenu, MindWheel.Client.Structure.ScopeMenu.Build(hello.Scopes, config, Services.Scope));
    }

    [RelayCommand]
    private async Task PickScopeMenuAsync(ScopeMenuItem item)
    {
        switch (item.Kind, item.Command)
        {
            case (ScopeMenuKind.Scope, _) when _connection.LastHello?.Scopes.FirstOrDefault(s => s.Id == item.Scope) is { } scope:
                await SelectScopeAsync(scope);
                if (_connection.LastHello is { } h) _ = RefreshScopeMenuAsync(h);
                break;
            case (ScopeMenuKind.Command, "newProject"):
                Show(new ProjectsEditorViewModel(Services, null, startNew: true), "projects");
                break;
            case (ScopeMenuKind.Command, "newScope"):
                Show(new ProjectsEditorViewModel(Services, item.Project, addScope: true), "projects");
                break;
            case (ScopeMenuKind.Command, "projectSettings"):
                OpenProjectsEditor(item.Project);
                break;
            case (ScopeMenuKind.Command, "editProjects"):
                OpenProjectsEditor(null);
                break;
        }
    }

    private async Task AfterConnectAsync()
    {
        string? notice = null;
        try
        {
            var state = await Services.Rpc.DesktopStateAsync();
            ApplyState(state, fromEvent: false);
            notice = state.Notice;
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            // An engine without desktop.state: keep the mode the window has.
        }
        catch (Exception e)
        {
            Notices.Problem(e);
        }
        await RefreshStructureAsync();
        _ = RefreshUsageAsync();
        if (!_onboardingChecked)
        {
            _onboardingChecked = true;
            if (await NeedsOnboardingAsync())
            {
                OpenOnboarding();
                return;
            }
        }
        if (Page is null) Navigate(Sidebar.FirstOrDefault(i => !i.IsHeader)?.Id ?? "today");
        else _ = Page.LoadAsync();
        if (!string.IsNullOrWhiteSpace(notice)) Notices.Show(notice);
    }

    private async Task RefreshUsageAsync()
    {
        try
        {
            Services.Usage.Usage = await Services.Api.UsageAsync();
        }
        catch (Exception)
        {
            // An engine without usage.get shows no usage button figures.
        }
    }

    private void ApplyNeedsYou(NeedsYou n)
    {
        NeedsYouTotal = n.Count;
        Replace(NeedsYouItems, n.Items);
    }

    /// <summary>The window's chrome from <c>desktop.state</c>: mode, what needs you, factories, a knowledge base that didn't load.</summary>
    private void ApplyState(DesktopState state, bool fromEvent)
    {
        var mode = Modes.Parse(state.Mode);
        if (Mode != mode)
        {
            Mode = mode;
            BuildSidebar();
            if (fromEvent) Navigate(Sidebar.FirstOrDefault(i => !i.IsHeader)?.Id ?? (mode == Mode.Plan ? "today" : "overview"));
        }
        ApplyNeedsYou(state.NeedsYou);
        FactoryQuestions = state.FactoryQuestions;
        LoadError = state.LoadError;
        if (state.LoadError is { } problem)
            Notices.Show(problem, NoticeKind.Problem, "Choose another folder", () => _ = PickKnowledgeBaseAsync());
        else if (fromEvent && !string.IsNullOrWhiteSpace(state.Notice))
            Notices.Show(state.Notice);
    }

    /// <summary>The knowledge base didn't load: pick another folder (<c>settings.set knowledgeBase.path</c>).</summary>
    [RelayCommand]
    private async Task PickKnowledgeBaseAsync()
    {
        var path = await Services.Dialogs.PickFolderAsync("Choose the knowledge base folder");
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            await Services.Rpc.SettingsSetAsync(DesktopKeys.KnowledgeBase, path);
            LoadError = null;
            Notices.Show("Knowledge base changed.", NoticeKind.Success);
        }
        catch (Exception e)
        {
            Notices.Problem(e);
        }
    }

    /// <summary>A toast was clicked: its action is <c>&lt;screen&gt;[:&lt;id&gt;]</c>, shown as for <c>desktop.show</c>.</summary>
    public void ToastClicked(string? action)
    {
        if (MindWheel.Client.Platform.ToastAction.Parse(action) is { } a) Show(a.Screen, a.Id);
        else BringToFront?.Invoke();
    }

    private async Task<bool> NeedsOnboardingAsync()
    {
        try
        {
            var r = await Services.Rpc.SettingsGetAsync(DesktopKeys.OnboardingDone);
            return (r.Bool("value") ?? r.Bool(DesktopKeys.OnboardingDone)) != true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private async Task ProjectsChangedAsync()
    {
        try
        {
            if (await _connection.RefreshHelloAsync() is { } hello) ApplyHello(hello);
        }
        catch (Exception e)
        {
            Notices.Problem(e);
        }
        await RefreshStructureAsync();
    }

    public async Task RefreshStructureAsync()
    {
        try
        {
            var kb = _connection.LastHello?.Sections ?? [];
            _structure = ((await Services.Api.StructureAsync(Services.Scope)) ?? AppStructure.Default(kb)).WithDefaults(kb);
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            _structure = AppStructure.Default(_connection.LastHello?.Sections);
        }
        catch (Exception)
        {
            return;
        }
        try
        {
            var all = await Services.Api.SessionsAsync(null);
            _questions = SessionGroups.BuildQuestions(all).Count;
        }
        catch (Exception)
        {
            _questions = 0;
        }
        _ = RefreshProposedFactsAsync();
        BuildSidebar();
    }

    private int _questions;

    /// <summary>Facts waiting for the user's yes, in every scope: the toolbar's place beside "Waiting on you".</summary>
    [ObservableProperty] private int _proposedFacts;

    private async Task RefreshProposedFactsAsync()
    {
        try
        {
            ProposedFacts = (await Services.Api.FactsPendingAsync()).Count;
        }
        catch (Exception)
        {
            ProposedFacts = 0;
        }
    }

    [RelayCommand] private void OpenNeedsYou() => Navigate("needsYou");
    [RelayCommand] private void OpenProposedFacts() => Navigate("proposedFacts");
    [RelayCommand] private void RestartMindWheel() => _ = Settings.RestartMindWheel.RunAsync(Services);

    private void BuildSidebar()
    {
        var items = new List<SidebarItem>();
        foreach (var (group, rows) in _structure.Grouped(Mode))
        {
            if (group is not null) items.Add(new SidebarItem("header:" + group, group, "", null, 0, true));
            items.AddRange(rows.Select(r => new SidebarItem(r.Id, r.Title, IconMap.Glyph(r.Icon, r.Id), r.Count, r.NeedsYou)));
            if (Mode == Mode.Build && group == "Sessions" && _questions > 0 && rows.All(r => r.Id != "questions"))
                items.Add(new SidebarItem("questions", "Questions", IconMap.Glyph("questionmark.bubble", "questions"), _questions, 0));
        }
        Replace(Sidebar, items);
        OnPropertyChanged(nameof(PlanNeedsYou));
        OnPropertyChanged(nameof(BuildNeedsYou));
    }

    [RelayCommand]
    private async Task SwitchModeAsync(Mode mode)
    {
        if (Mode == mode) return;
        Mode = mode;
        BuildSidebar();
        Navigate(Sidebar.FirstOrDefault(i => !i.IsHeader)?.Id ?? (mode == Mode.Plan ? "today" : "overview"));
        try
        {
            await Services.Rpc.DesktopModeAsync(mode.Wire());
        }
        catch (Exception)
        {
            // The engine remembers the mode for next time; the window has switched either way.
        }
    }

    [RelayCommand]
    private async Task SelectScopeAsync(Scope scope)
    {
        if (CurrentScope?.Id == scope.Id) return;
        Services.Scope = scope.Id;
        CurrentScope = scope;
        try
        {
            await Services.Rpc.CallAsync("desktop.scope", Wire.Of(("scope", scope.Id)));
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            await Services.Api.RunAsync("project.select", Wire.Of(("scope", scope.Id)));
        }
        catch (Exception e)
        {
            Notices.Problem(e);
        }
        await RefreshStructureAsync();
        if (SelectedSection is { } id) Navigate(id.StartsWith("scope:", StringComparison.Ordinal) ? Sidebar.FirstOrDefault(i => !i.IsHeader)?.Id ?? "today" : id);
    }

    [RelayCommand] private void Retry() => _connection.RetryNow();

    /// <summary>The section a session or the New Tasks form was opened over, and its title: where Back goes.</summary>
    private (string Section, string Title)? _back;

    [RelayCommand]
    public void Navigate(string sectionId)
    {
        if (sectionId.StartsWith("header:", StringComparison.Ordinal)) return;
        _back = null;
        var title = Sidebar.FirstOrDefault(i => i.Id == sectionId)?.Title ?? NavSection.DefaultTitle(sectionId);
        Show(PageFactory.Create(sectionId, title, Mode, Services, _voiceDevice), sectionId);
    }

    /// <summary>Shows a page over the section on show; Back returns to that section, showing what it showed (<see cref="AppServices.Memory"/>).</summary>
    private void ShowOver(PageViewModel page, string? section)
    {
        if (SelectedSection is { } current && Page is not null) _back = (current, Page.Title);
        if (page is ChatViewModel chat) chat.BackTitle = _back is { } b ? $"Back to {b.Title}" : chat.BackTitle;
        Show(page, section);
    }

    /// <summary>Back to the section the page was opened over, else to Sessions.</summary>
    public void GoBack() => Navigate(_back?.Section ?? "sessions");

    private void Show(PageViewModel page, string? section)
    {
        Page?.Dispose();
        Notices.PageChanged();
        SelectedSection = section;
        Page = page;
        _ = page.LoadAsync();
    }

    /// <summary>Asks the window to come to the front (the engine's <c>desktop.show</c>, a toast click).</summary>
    public event Action? BringToFront;

    /// <summary>
    /// The engine's <c>desktop.show</c> (<c>app.show</c> said to voice or a phone): a screen of remote-api.md's
    /// Navigation list, with an id where it takes one.
    /// </summary>
    public void Show(string screen, string? id)
    {
        BringToFront?.Invoke();
        switch (screen)
        {
            case "entry" when id is not null: OpenEntry(id); return;
            case "session" when id is not null: OpenSession(id); return;
            case "meeting": OpenMeeting(id); return;
            case "factory":
                Mode = Mode.Build;
                BuildSidebar();
                Navigate("factories");
                return;
            case "settings": Navigate("settings"); return;
            case "assistant": Navigate("assistant"); return;
            case "review": screen = "testing"; break;
            case "ask": Navigate("assistant"); return;
            case "build" or "ready":
                if (Mode != Mode.Build) _ = SwitchModeAsync(Mode.Build);
                else Navigate("overview");
                return;
        }
        var section = screen switch
        {
            "prs" => "pullRequests",
            "test" => "testing",
            "timeline" => "today",
            _ => screen,
        };
        var mode = section is "factories" or "testing" or "strategies" ? Mode.Build : Mode.Plan;
        if (Mode != mode)
        {
            Mode = mode;
            BuildSidebar();
            _ = Services.Rpc.DesktopModeAsync(mode.Wire());
        }
        if (section.Length > 0) Navigate(section);
    }

    [RelayCommand] private void OpenVoice() => Navigate("voice");
    [RelayCommand] private void OpenAssistant() => Navigate("assistant");
    [RelayCommand] private void OpenSettings() => Navigate("settings");
    [RelayCommand] private void OpenActions() => Navigate("actions");

    [RelayCommand]
    public void OpenOnboarding()
    {
        var page = new OnboardingViewModel(Services);
        page.Finished += () => Services.Ui.Post(() => Navigate(Mode == Mode.Plan ? "today" : "overview"));
        Show(page, "onboarding");
    }

    public void OpenSection(string sectionId) => Navigate(sectionId);

    public void OpenEntry(string id) => Show(new EntryDetailViewModel(Services, id), null);

    public void OpenSession(string id)
    {
        ShowOver(new ChatViewModel(Services, id), null);
    }

    public void OpenNewTasks(string? factoryId = null) => ShowOver(new NewTasksViewModel(Services, factoryId), SelectedSection);

    public void OpenFactoryEditor(string? id)
    {
        if (Mode != Mode.Build) Mode = Mode.Build;
        Show(new FactoryEditorViewModel(Services, id), "factories");
    }

    public void OpenProjectsEditor(string? projectId) => Show(new ProjectsEditorViewModel(Services, projectId), "projects");

    public void OpenMeeting(string? meetingId) => Show(new MeetingCompanionViewModel(Services, meetingId), "meeting");

    public void OpenWorkItem(int id)
    {
        Navigate("backlog");
        Notices.Show($"Work item #{id}");
    }

    /// <summary>The window opens a preview window (WebView2 fetching through <c>preview.get</c>).</summary>
    public event Action<string, string, string>? PreviewRequested;
    /// <summary>The window opens a diagram window.</summary>
    public event Action<string, string>? DiagramRequested;
    /// <summary>The window opens a page to share with a session (session, url).</summary>
    public event Action<string, string>? CaptureRequested;

    public void OpenPreview(string delivery, string path, string title) => PreviewRequested?.Invoke(delivery, path, title);
    public void OpenDiagram(string source, string title) => DiagramRequested?.Invoke(source, title);
    public void OpenCapture(string session, string url) => CaptureRequested?.Invoke(session, url);

    public void OpenUrl(string url)
    {
        if (_openExternal is null) return;
        _ = _openExternal(url);
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    public void Dispose()
    {
        Page?.Dispose();
        foreach (var s in _subscriptions) s.Dispose();
    }
}

/// <summary>Which view model shows a sidebar section, from <c>app.structure</c>'s ids.</summary>
public static class PageFactory
{
    private static readonly HashSet<string> EntrySections = ["inbox", "decisions", "discussions", "ideas", "research", "references", "architecture", "overview"];

    public static PageViewModel Create(string id, string title, Mode mode, AppServices services, IVoiceDevice? voice) => id switch
    {
        "today" => new TodayViewModel(services),
        "needsYou" => new NeedsYouViewModel(services),
        "proposedFacts" or "factsToApprove" => new ProposedFactsViewModel(services),
        "questions" => new BuildSessionsViewModel(services, "Questions", null, questions: true),
        "notes" => new NotesViewModel(services),
        "architecture" => new ArchitectureViewModel(services),
        "meetingNotes" => new MeetingNotesViewModel(services),
        "skills" => new SkillsSettingsViewModel(services),
        "instances" => new InstancesViewModel(services),
        "sharing" => new SharingViewModel(services),
        "workItemStates" => new TrackerRulesViewModel(services),
        "network" => new NetworkViewModel(services),
        "reminders" => new RemindersViewModel(services),
        "goals" => new GoalsViewModel(services),
        "project" => new ProjectViewModel(services),
        "projects" => new ProjectsEditorViewModel(services),
        "sessions" when mode == Mode.Plan => new PlanSessionsViewModel(services),
        "sessions" => new BuildSessionsViewModel(services, title, null),
        "overview" when mode == Mode.Build => new BuildOverviewViewModel(services),
        "myWork" => new MyWorkViewModel(services),
        "facts" => new FactsViewModel(services),
        "followups" => new FollowupsViewModel(services),
        "meetings" => new MeetingsViewModel(services),
        "meeting" => new MeetingCompanionViewModel(services, null),
        "backlog" => new BacklogViewModel(services),
        "pullRequests" or "prs" => new PullRequestsViewModel(services),
        "factories" => new FactoriesViewModel(services),
        "testing" or "test" => new TestViewModel(services),
        "strategies" => new StrategiesViewModel(services),
        "archived" => new BuildSessionsViewModel(services, "Archived", null, archived: true),
        "assistant" => new AssistantViewModel(services),
        "settings" => new SettingsViewModel(services),
        "onboarding" => new OnboardingViewModel(services),
        "actions" => new ActionBrowserViewModel(services),
        "voice" when voice is not null => new VoiceViewModel(services, voice),
        _ when id.StartsWith("scope:", StringComparison.Ordinal) => new BuildSessionsViewModel(services, title, id["scope:".Length..]),
        _ when EntrySections.Contains(id) || services.KbSections.Contains(id) => new EntryListViewModel(services, id, title),
        _ => new ActionBrowserViewModel(services, title),
    };
}
