using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Sessions;

/// <summary>Which row of a session list is picked: rows share one, so the picked one highlights as soon as it is clicked.</summary>
public sealed partial class RowSelection : ObservableObject
{
    /// <summary>For rows outside a list: nothing is ever picked.</summary>
    public static readonly RowSelection None = new();

    /// <summary>A session's id, or <c>outside:</c> and the id for a session started outside MindWheel.</summary>
    [ObservableProperty] private string? _selectedId;
}

/// <summary>
/// A clean session row: title, a line of state, chips (incognito, a limit, where its code is), and a running
/// shimmer while it works. No actions on the row. The picked one is highlighted.
/// </summary>
public sealed record SessionRowItem(SessionInfo Session, int Indent, string Subtitle)
{
    public RowSelection Selection { get; init; } = RowSelection.None;
    public string Key => Session.Id;
    public bool IsSelected => Selection.SelectedId == Key;
    public string Title => Session.Title;
    public bool NeedsYou => Session.NeedsYou;
    /// <summary>Done and waiting only to be archived or kept: marked "Can be archived" on its row.</summary>
    public bool OffersArchive => Session.OffersArchive && !Session.NeedsYou;
    public bool Busy => Session.Busy || Session.State == "working";
    /// <summary>The running shimmer: a green wave across the row while it works.</summary>
    public bool IsWorking => Busy;
    public bool Incognito => Session.Incognito;
    /// <summary>Why it needs the user; or, quietly, the question its last reply ends with when it gave no options.</summary>
    public string? WaitsFor => Session.NeedsYou ? Session.WaitsFor : Session.Archived || Session.Busy ? null : Session.WaitsForReply;
    public string? LimitText => Session.LimitStopped ? "Limit · carries on " + (Session.ResumesAt is { } r ? UsageState.When(r, DateTimeOffset.Now) : "later") : null;
    public string? LandingTitle => Session.Landing is { IsKnown: true, Title.Length: > 0 } l ? l.Title : null;
    public string? LandingDetail => LandingTitle is null ? null : Session.Landing?.Detail;
    public string? FactoryText => Session.Factory is { } f ? $"Factory “{f.Name}”" + (f.WorkItem is { } w ? $" · #{w}" : "") : null;
    public bool Archived => Session.Archived;
    /// <summary>Its pull request on the web: its context menu offers "Open Pull Request in Browser".</summary>
    public bool HasPrUrl => Session.HasPrUrl;
}

public sealed record SessionGroupItem(string Id, string Title, IReadOnlyList<SessionRowItem> Rows, bool Folded)
{
    public string Header => Folded ? $"{Title} · {Rows.Count}" : Title;
    public int NeedsYou => Rows.Count(r => r.NeedsYou);
}

/// <summary>
/// A list of sessions with the chosen one's chat beside it (or instead of it, when narrow). Rows stay clean: what
/// can be done to a session is in its chat's header.
/// </summary>
public abstract partial class SessionListViewModel : PageViewModel
{
    protected SessionListViewModel(AppServices services, string title) : base(services, title)
    {
        ReloadOn("index.changed");
        On("session.changed", e =>
        {
            if (Groups.SelectMany(g => g.Rows).All(r => r.Session.Id != e.Data.Text("id"))) _ = LoadAsync();
        });
    }

    public ObservableCollection<SessionGroupItem> Groups { get; } = [];

    [ObservableProperty] private ChatViewModel? _chat;
    [ObservableProperty] private string? _selectedLink;

    partial void OnChatChanged(ChatViewModel? value) => ChatShown();

    /// <summary>A chat came on show, or went.</summary>
    protected virtual void ChatShown() { }

    public override bool IsEmpty => HasLoaded && Groups.Count == 0;

    /// <summary>Where the list is kept between visits (<see cref="AppServices.Memory"/>): which list, in which scope.</summary>
    protected abstract string MemoryKey { get; }

    /// <summary>The rows it showed last time, at once; the load that follows replaces them.</summary>
    protected void Recall()
    {
        if (Services.Memory.Get<IReadOnlyList<SessionGroupItem>>(MemoryKey) is not { } last) return;
        Replace(Groups, Picked(last));
        ShowRemembered();
    }

    protected void ShowGroups(IReadOnlyList<SessionGroupItem> groups)
    {
        var picked = Picked(groups);
        Replace(Groups, picked);
        Services.Memory.Set(MemoryKey, picked);
    }

    /// <summary>Which row is picked, shared by every row of this list.</summary>
    public RowSelection Selection { get; } = new();

    partial void OnSelectedIdChanged(string? value) => Selection.SelectedId = value;

    private IReadOnlyList<SessionGroupItem> Picked(IReadOnlyList<SessionGroupItem> groups) =>
        groups.Select(g => g with { Rows = g.Rows.Select(r => r with { Selection = Selection }).ToList() }).ToList();

    public void Open(SessionInfo s)
    {
        if (s.IsLink)
        {
            SelectedLink = s.LinkScreen;
            switch (s.LinkScreen)
            {
                case "meeting": Services.Navigator.OpenMeeting(s.LinkId); break;
                case "goals": Services.Navigator.OpenSection("goals"); break;
                default: Services.Navigator.OpenSection("assistant"); break;
            }
            return;
        }
        if (s.Archived)
        {
            _ = RestoreAndOpenAsync(s);
            return;
        }
        Show(s);
    }

    private void Show(SessionInfo s)
    {
        SelectedId = s.Id;
        Panes.Picked(s);
    }

    /// <summary>An archived row asks before it brings the session back, then opens it.</summary>
    private async Task RestoreAndOpenAsync(SessionInfo s)
    {
        if (!await Services.Dialogs.ConfirmAsync($"Bring “{s.Title}” back?", "Bring Back")) return;
        try
        {
            var r = await SessionRestore.RestoreAsync(Api, s.Id, s.Title);
            Services.Notices.Show(r.Message, r.Gone ? NoticeKind.Problem : NoticeKind.Success);
            await LoadAsync();
            if (!r.Gone) Show(r.Session ?? s with { Archived = false });
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    /// <summary>The row clicked last: it highlights at once, the chat follows a moment later (click first).</summary>
    [ObservableProperty] private string? _selectedId;

    [RelayCommand] private void OpenRow(SessionRowItem row)
    {
        SelectedId = row.Session.Id;
        Services.Ui.Post(() => Open(row.Session));
    }

    /// <summary>Opens the row beside the one on show, or below it (panes).</summary>
    [RelayCommand] private void OpenBeside(SessionRowItem row) => Panes.Open(row.Session, PaneEdge.Trailing);
    [RelayCommand] private void OpenBelow(SessionRowItem row) => Panes.Open(row.Session, PaneEdge.Bottom);
    [RelayCommand] private void OpenPullRequest(SessionRowItem row) { if (row.Session.PrUrl is { } url) Services.Navigator.OpenUrl(url); }

    /// <summary>Sessions shown side by side and one below the other; the chosen one is the active pane.</summary>
    public SessionPanesViewModel Panes => _panes ??= new SessionPanesViewModel(Services, (chat, id) =>
    {
        Chat = chat;
        if (id is not null) SelectedId = id;
    }, titleOf: id => Groups.SelectMany(g => g.Rows).FirstOrDefault(r => r.Session.Id == id)?.Title);
    private SessionPanesViewModel? _panes;

    public static string Subtitle(SessionInfo s, DateTimeOffset now)
    {
        var parts = new List<string>();
        var state = SessionGroups.StateTitle(s);
        if (state.Length > 0) parts.Add(state);
        if (SessionGroups.OriginTitle(s.Origin) is { } o) parts.Add(o);
        if (s.UpdatedAt is { } at) parts.Add(Ago(now - at));
        return string.Join(" · ", parts);
    }

    public static string Ago(TimeSpan t) => t.TotalMinutes < 1 ? "just now"
        : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min ago"
        : t.TotalDays < 1 ? $"{(int)t.TotalHours} h ago"
        : $"{(int)t.TotalDays} d ago";

    public override void Dispose()
    {
        if (_panes is null) Chat?.Dispose();
        else _panes.Dispose();
        base.Dispose();
    }
}

/// <summary>Plan → Sessions: every Plan conversation by kind, then folded Older and Archived.</summary>
public sealed partial class PlanSessionsViewModel : SessionListViewModel
{
    public PlanSessionsViewModel(AppServices services) : base(services, "Sessions") => Recall();

    protected override string MemoryKey => "sessions.plan|" + Scope;

    [ObservableProperty] private string _newMessage = "";
    /// <summary>Start it incognito: never saved, nothing from it goes into the knowledge base.</summary>
    [ObservableProperty] private bool _incognito;

    public string IncognitoCaption => Incognito
        ? "Not saved, nothing from it goes into the knowledge base, and it's gone when you close MindWheel."
        : "Saved with the first message.";

    partial void OnIncognitoChanged(bool value) => OnPropertyChanged(nameof(IncognitoCaption));

    public override string EmptyText => "No Plan sessions yet. Ask something below to start one.";

    protected override async Task LoadCoreAsync()
    {
        var all = await Api.SessionsAsync(Scope, archived: true);
        var now = Services.Time.GetUtcNow();
        var g = SessionGroups.Plan(all, now);
        var groups = g.Groups.Select(x => new SessionGroupItem(x.Id, x.Title, x.Rows.Select(r => new SessionRowItem(r.Session, r.Indent, Subtitle(r.Session, now))).ToList(), false)).ToList();
        if (g.Older.Count > 0) groups.Add(new SessionGroupItem("older", "Older", g.Older.Select(s => new SessionRowItem(s, 0, Subtitle(s, now))).ToList(), true));
        if (g.Archived.Count > 0) groups.Add(new SessionGroupItem("archived", "Archived", g.Archived.Select(s => new SessionRowItem(s, 0, Subtitle(s, now))).ToList(), true));
        ShowGroups(groups);
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        var text = NewMessage.Trim();
        if (text.Length == 0) return;
        if (Services.Usage.Limited)
        {
            Services.Notices.Show(Services.Usage.ComposerLine(false), NoticeKind.Problem);
            return;
        }
        await Try(async () =>
        {
            var id = await Api.SessionNewAsync(new MindWheel.Client.Api.NewSession("plan", null, Scope, text) { Incognito = Incognito });
            NewMessage = "";
            var incognito = Incognito;
            Incognito = false;
            await LoadAsync();
            Open(new SessionInfo(id, text.Length > 40 ? text[..40] + "…" : text, "plan", "solo", "working", true, 0, 1, Scope) { Keeping = incognito ? "incognito" : null });
        });
    }
}

/// <summary>Build → one scope's sessions (<c>scope:&lt;id&gt;</c>), leads with their helpers under them; or the archived ones.</summary>
public sealed partial class BuildSessionsViewModel : SessionListViewModel
{
    private readonly string? _scopeId;
    private readonly bool _archived;
    private readonly bool _questions;

    public BuildSessionsViewModel(AppServices services, string title, string? scopeId, bool archived = false, bool questions = false) : base(services, title)
    {
        _scopeId = scopeId;
        _archived = archived;
        _questions = questions;
        Recall();
        if (CanStart) On("outside.changed", e => _ = LoadOutsideAsync());
    }

    /// <summary>Sessions started in a terminal, Claude desktop or another app in this scope's folders.</summary>
    public ObservableCollection<OutsideRowItem> Outside { get; } = [];
    /// <summary>Of those, the ones the user ignored: listed apart, under Ignored, to bring back.</summary>
    public ObservableCollection<OutsideRowItem> Ignored { get; } = [];
    public bool HasOutside => Outside.Count > 0;
    public bool HasIgnored => Ignored.Count > 0;
    public string OutsideHeader => $"Started outside MindWheel · {Outside.Count}";
    public string IgnoredHeader => $"Ignored · {Ignored.Count}";

    /// <summary>
    /// The list's filter: which places' sessions show beside MindWheel's own (<c>outside.source</c>), the same choice
    /// as in Settings. Offered once the engine answered <c>outside.list</c> with its sources.
    /// </summary>
    [ObservableProperty] private bool _showsTerminal = true;
    [ObservableProperty] private bool _showsDesktop = true;
    [ObservableProperty] private bool _showsOther = true;
    [ObservableProperty] private bool _offersSourceFilter;
    /// <summary>Some place's sessions are hidden: the filter button is filled.</summary>
    public bool HidesASource => !(ShowsTerminal && ShowsDesktop && ShowsOther);
    private bool _readingSources;

    partial void OnShowsTerminalChanged(bool value) => SourceChanged("terminal", value);
    partial void OnShowsDesktopChanged(bool value) => SourceChanged("desktop", value);
    partial void OnShowsOtherChanged(bool value) => SourceChanged("other", value);

    private void SourceChanged(string origin, bool shown)
    {
        OnPropertyChanged(nameof(HidesASource));
        if (_readingSources) return;
        if (!shown)
        {
            Replace(Outside, Outside.Where(r => r.Session.Origin != origin).ToList());
            Replace(Ignored, Ignored.Where(r => r.Session.Origin != origin).ToList());
            OutsideListChanged();
        }
        _ = WriteSourceAsync(origin, shown);
    }

    private int _sourceWrites;

    private async Task WriteSourceAsync(string origin, bool shown)
    {
        _sourceWrites++;
        try
        {
            await RunActionAsync("outside.source", Wire.Of(("origin", origin), ("shown", shown)), reload: false, announce: false);
        }
        finally
        {
            _sourceWrites--;
        }
    }

    private bool Shows(string origin) => origin switch
    {
        "terminal" => ShowsTerminal,
        "desktop" => ShowsDesktop,
        _ => ShowsOther,
    };

    /// <summary>The outside session on show beside the list, instead of a chat.</summary>
    [ObservableProperty] private OutsideSessionViewModel? _outsideDetail;
    public bool HasDetail => Chat is not null || OutsideDetail is not null;
    public bool ShowsOutside => OutsideDetail is not null && Chat is null;

    partial void OnOutsideDetailChanged(OutsideSessionViewModel? oldValue, OutsideSessionViewModel? newValue)
    {
        if (oldValue is not null && !ReferenceEquals(oldValue, newValue)) oldValue.Dispose();
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(ShowsOutside));
    }

    protected override void ChatShown()
    {
        if (Chat is not null) OutsideDetail = null;
        OnPropertyChanged(nameof(HasDetail));
        OnPropertyChanged(nameof(ShowsOutside));
    }

    /// <summary>A Mac from before outside sessions doesn't know <c>outside.list</c>: then there are none.</summary>
    private async Task LoadOutsideAsync()
    {
        IReadOnlyList<OutsideSession> found;
        try
        {
            var r = await Api.RunAsync("outside.list");
            found = r.Ok ? OutsideSession.ParseList(r.Data) : [];
            if (r.Ok && r.Data.ContainsKey("sources") && _sourceWrites == 0) ReadSources(r.Data.Strings("sources"));
        }
        catch
        {
            found = [];
        }
        var now = Services.Time.GetUtcNow();
        // The engine looks again after a source changes; until then its list may still hold the hidden place's.
        var mine = found.Where(o => (string.IsNullOrEmpty(_scopeId) || o.Scope == _scopeId) && (!OffersSourceFilter || Shows(o.Origin))).ToList();
        Replace(Outside, mine.Where(o => !o.Ignored).Select(o => OutsideRowItem.Of(o, now) with { Selection = Selection }).ToList());
        Replace(Ignored, mine.Where(o => o.Ignored).Select(o => OutsideRowItem.Of(o, now) with { Selection = Selection }).ToList());
        OutsideListChanged();
    }

    private void ReadSources(IReadOnlyList<string> on)
    {
        _readingSources = true;
        try
        {
            ShowsTerminal = on.Contains("terminal");
            ShowsDesktop = on.Contains("desktop");
            ShowsOther = on.Contains("other");
            OffersSourceFilter = true;
        }
        finally
        {
            _readingSources = false;
        }
    }

    private void OutsideListChanged()
    {
        OnPropertyChanged(nameof(HasOutside));
        OnPropertyChanged(nameof(HasIgnored));
        OnPropertyChanged(nameof(OutsideHeader));
        OnPropertyChanged(nameof(IgnoredHeader));
    }

    [RelayCommand]
    private async Task OpenOutsideAsync(OutsideRowItem row)
    {
        SelectedId = "outside:" + row.Session.Id;
        Chat = null;
        OutsideDetail = new OutsideSessionViewModel(Services, row.Session, opened: s =>
        {
            OutsideDetail = null;
            Open(s);
            _ = LoadAsync();
        }, changed: () => _ = LoadOutsideAsync());
        await OutsideDetail.LoadAsync();
        OutsideDetail?.Follow();
    }

    protected override string MemoryKey => $"sessions.build|{_scopeId}|{_archived}|{_questions}";

    /// <summary>New Tasks beside starting a session: engines with <c>quickWork</c>.</summary>
    public bool CanCreateTasks => CanStart && Services.Has(Build.NewTasksViewModel.Feature);
    [RelayCommand] private void NewTasks() => Services.Navigator.OpenNewTasks();

    [ObservableProperty] private string _brief = "";
    [ObservableProperty] private bool _asLead;
    [ObservableProperty] private int _helpers = 2;
    [ObservableProperty] private string _strategy = "";

    public bool CanStart => !_archived && !_questions;

    /// <summary><see cref="Helpers"/> for a number box.</summary>
    public double HelpersValue
    {
        get => Helpers;
        set => Helpers = Math.Clamp((int)Math.Round(value), 1, 8);
    }

    partial void OnHelpersChanged(int value) => OnPropertyChanged(nameof(HelpersValue));
    public override string EmptyText => _archived ? "Nothing archived." : _questions ? "No questions. Ask MindWheel starts one." : "No Build sessions here. Describe the work below to start one.";

    protected override async Task LoadCoreAsync()
    {
        var all = await Api.SessionsAsync(null, archived: _archived);
        var now = Services.Time.GetUtcNow();
        IReadOnlyList<SessionRow> rows = _archived
            ? all.Where(s => s.Space == "build" && s.Archived).OrderByDescending(s => s.Updated).Select(s => new SessionRow(s)).ToList()
            : _questions ? SessionGroups.BuildQuestions(all).Select(s => new SessionRow(s)).ToList()
            : SessionGroups.BuildRows(all, _scopeId ?? "");
        ShowGroups(rows.Count == 0 ? [] : [new SessionGroupItem(_scopeId ?? "-", Title, rows.Select(r => new SessionRowItem(r.Session, r.Indent, Subtitle(r.Session, now))).ToList(), false)]);
        if (CanStart) await LoadOutsideAsync();
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        var text = Brief.Trim();
        if (text.Length == 0) return;
        var scope = string.IsNullOrEmpty(_scopeId) ? null : _scopeId;
        var outcome = AsLead
            ? await RunActionAsync("session.lead", Wire.Of(("brief", text), ("helpers", Helpers), ("strategy", Strategy.Length > 0 ? Strategy : null), ("scope", scope)))
            : await RunActionAsync("session.start", Wire.Of(("space", "build"), ("message", text), ("strategy", Strategy.Length > 0 ? Strategy : null), ("scope", scope)));
        if (outcome?.Ok == true)
        {
            Brief = "";
            if (outcome.Data.Text("id") is { } id) Open(new SessionInfo(id, text, "build", AsLead ? "lead" : "solo", "working", true, 0, 1, scope));
        }
    }

    public override void Dispose()
    {
        OutsideDetail?.Dispose();
        base.Dispose();
    }
}

/// <summary>The assistant: a Plan session that can do anything MindWheel can (<c>assistant.open</c>).</summary>
public sealed partial class AssistantViewModel(AppServices services) : PageViewModel(services, "Assistant")
{
    [ObservableProperty] private ChatViewModel? _chat;

    protected override async Task LoadCoreAsync() => await OpenAsync(false);

    [RelayCommand] private Task NewConversationAsync() => OpenAsync(true);

    private async Task OpenAsync(bool fresh)
    {
        var (session, _) = await Api.AssistantAsync(Scope, fresh);
        Chat?.Dispose();
        Chat = new ChatViewModel(Services, session.Id, session.Title, "plan");
        await Chat.LoadAsync();
    }

    public override void Dispose()
    {
        Chat?.Dispose();
        base.Dispose();
    }
}
