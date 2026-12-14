using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Build;

/// <summary>Build → Overview: my work (ready to start, waiting on me) beside the overview session's chat.</summary>
public sealed partial class BuildOverviewViewModel : PageViewModel
{
    public BuildOverviewViewModel(AppServices services) : base(services, "Overview")
    {
        MyWork = new MyWorkViewModel(services);
        ReloadOn("factory.changed");
    }

    public MyWorkViewModel MyWork { get; }

    [ObservableProperty] private ChatViewModel? _overview;

    protected override async Task LoadCoreAsync()
    {
        var work = MyWork.LoadAsync();
        var overseer = (await Api.SessionsAsync()).FirstOrDefault(s => s.Role == "overseer" && !s.Archived);
        if (overseer is not null && Overview?.SessionId != overseer.Id)
        {
            Overview?.Dispose();
            Overview = new ChatViewModel(Services, overseer.Id, overseer.Title, "build");
            await Overview.LoadAsync();
        }
        await work;
    }

    public override void Dispose()
    {
        MyWork.Dispose();
        Overview?.Dispose();
        base.Dispose();
    }
}

/// <summary>What can be started now (<c>work.startable</c>), sessions waiting on me, and the factories at a glance.</summary>
public sealed partial class MyWorkViewModel : PageViewModel
{
    private sealed record Remembered(IReadOnlyList<StartableItem> Startable, IReadOnlyList<SessionInfo> Waiting, IReadOnlyList<Factory> Factories, string? Owner, string? Note);

    public MyWorkViewModel(AppServices services) : base(services, "My Work")
    {
        ReloadOn("index.changed");
        if (Services.Memory.Get<Remembered>(MemoryKey) is not { } last) return;
        Replace(Startable, last.Startable);
        Replace(Waiting, last.Waiting);
        Replace(Factories, last.Factories);
#pragma warning disable MVVMTK0034 // what it showed last, not a new choice
        _owner = last.Owner;
        _startableNote = last.Note;
#pragma warning restore MVVMTK0034
        ShowRemembered();
    }

    private string MemoryKey => "mywork|" + Scope;

    /// <summary>New Tasks: engines with <c>quickWork</c>.</summary>
    public bool CanCreateTasks => Services.Has(NewTasksViewModel.Feature);
    [RelayCommand] private void NewTasks() => Services.Navigator.OpenNewTasks();

    public ObservableCollection<StartableItem> Startable { get; } = [];
    public ObservableCollection<SessionInfo> Waiting { get; } = [];
    public ObservableCollection<Factory> Factories { get; } = [];
    public IReadOnlyList<string> Owners { get; } = ["me", "meAndUnassigned", "everyone"];
    /// <summary>How Implement starts: ask (look at the project, then ask how), guided or fast. None picked: the project decides.</summary>
    public IReadOnlyList<string> Modes { get; } = ["ask", "guided", "fast"];

    [ObservableProperty] private string? _owner;
    [ObservableProperty] private string? _mode;

    public override bool IsEmpty => HasLoaded && Startable.Count == 0 && Waiting.Count == 0;
    public override string EmptyText => "Nothing waits for you and nothing is ready to start.";

    partial void OnOwnerChanged(string? value) => _ = LoadAsync();

    /// <summary>Set when the engine has no <c>work.startable</c> and the list is the tracker's open items instead.</summary>
    [ObservableProperty] private string? _startableNote;

    private static readonly HashSet<string> NotStartable = new(StringComparer.OrdinalIgnoreCase)
    {
        "Done", "Closed", "Removed", "Resolved", "Active", "In Progress", "Committed", "Doing",
    };

    protected override async Task LoadCoreAsync()
    {
        await LoadStartableAsync();
        var overview = OverviewData.Parse(await Api.DataAsync("overview", Wire.Of(("scope", Scope))));
        Replace(Waiting, overview.SessionsWaiting);
        Replace(Factories, (await Api.DataAsync("factories.status")).Objects("factories").Select(Factory.Parse));
        Services.Memory.Set(MemoryKey, new Remembered(Startable.ToList(), Waiting.ToList(), Factories.ToList(), Owner, StartableNote));
    }

    private async Task LoadStartableAsync()
    {
        try
        {
            var startable = await Api.DataAsync("work.startable", Wire.Of(("owner", Owner), ("scope", Scope)));
#pragma warning disable MVVMTK0034 // set quietly: the filter the engine used last, not a new choice
            if (Owner is null && startable.Str("owner") is { } o) _owner = o;
#pragma warning restore MVVMTK0034
            OnPropertyChanged(nameof(Owner));
            StartableNote = null;
            Replace(Startable, startable.Objects("items").Select(StartableItem.Parse));
        }
        catch (RemoteException)
        {
            // An engine without work.startable: the tracker's items nobody has started, mine first.
            var (_, items) = await Api.TrackerItemsAsync(Scope, mine: Owner == "me");
            StartableNote = "Open work items from the tracker.";
            Replace(Startable, items.Where(i => !NotStartable.Contains(i.State))
                .OrderByDescending(i => i.Mine)
                .Select(i => new StartableItem(i.Id, i.Type.ToLowerInvariant().Contains("bug") ? "bug" : "pbi", i.Title, i.State, i.Assignee, i.Mine, Scope ?? "", i.Sprint, null)));
        }
    }

    [RelayCommand] private Task StartAsync(StartableItem item) => RunActionAsync("workitem.implement", Wire.Of(("id", item.Id), ("mode", Mode), ("scope", Scope)));

    /// <summary>A Build session on the item with nothing sent yet, for the user to start it their own way.</summary>
    [RelayCommand]
    private async Task OpenItemAsync(StartableItem item)
    {
        var r = await RunActionAsync("workitem.session", Wire.Of(("id", item.Id), ("scope", Scope)), announce: false);
        if (r is { Ok: true } && r.Data.Str("session") is { } id) Services.Navigator.OpenSession(id);
    }
    [RelayCommand] private void OpenSession(SessionInfo s) => Services.Navigator.OpenSession(s.Id);
}

public sealed partial class FactoryQuestionViewModel(Factory factory, FactoryQuestion question) : ObservableObject
{
    public Factory Factory { get; } = factory;
    public FactoryQuestion Question { get; } = question;
    [ObservableProperty] private string _answer = "";
}

/// <summary>A factory on the list: its lanes in numbers, what's in main, and the sessions the user started about it.</summary>
public sealed record FactoryRow(Factory Factory, IReadOnlyList<SessionInfo> About)
{
    public string Name => Factory.Name;
    public string StatusTitle => Factory.StatusTitle;
    public bool IsWindingDown => Factory.IsWindingDown;
    public string LanesText => string.Join(" · ", new[] { ("working", "working"), ("needsYou", "need you"), ("review", "in review"), ("done", "done") }
        .Select(l => Factory.Lanes.TryGetValue(l.Item1, out var n) && n > 0 ? $"{n} {l.Item2}" : null).OfType<string>());
    public bool HasAbout => About.Count > 0;
}

/// <summary>
/// The software factories: status, progress, lanes, questions to answer; start, pause, stop, keep running while it
/// finishes up; its board; Ask MindWheel about one.
/// </summary>
public sealed partial class FactoriesViewModel : PageViewModel
{
    /// <summary>What the page showed last in a scope: back from a card's session, it is there at once, its board open.</summary>
    private sealed record Remembered(IReadOnlyList<Factory> Factories, IReadOnlyList<FactoryRow> Rows, string? OpenBoard);

    public FactoriesViewModel(AppServices services) : base(services, "Software Factories")
    {
        ReloadOn("factory.changed", "index.changed");
        if (Services.Memory.Get<Remembered>(MemoryKey) is not { } last) return;
        Show(last.Factories, last.Rows);
        if (last.OpenBoard is { } id && last.Factories.FirstOrDefault(f => f.Id == id) is { } open)
        {
            BoardFactory = open;
            if (Services.Memory.Get<FactoryBoard>(BoardKey(id)) is { } board)
            {
                Board = board;
                ShowLanes(id, board.Lanes);
            }
        }
        ShowRemembered();
    }

    private string MemoryKey => "factories|" + Scope;
    private static string BoardKey(string factory) => "factory.board|" + factory;

    public ObservableCollection<Factory> Factories { get; } = [];
    public ObservableCollection<FactoryRow> Rows { get; } = [];
    public ObservableCollection<FactoryQuestionViewModel> Questions { get; } = [];
    public ObservableCollection<BoardLaneViewModel> Lanes { get; } = [];

    [ObservableProperty] private Factory? _boardFactory;
    [ObservableProperty] private FactoryBoard? _board;
    [ObservableProperty] private bool _boardLoading;
    [ObservableProperty] private string _askText = "";

    public override bool IsEmpty => HasLoaded && Factories.Count == 0;
    /// <summary>New Tasks and Queue First: engines with <c>quickWork</c>.</summary>
    public bool CanQueue => Services.Has(NewTasksViewModel.Feature);
    public override string EmptyText => "No factories yet. A factory takes work items from the tracker and builds them with sessions, asking you where you want it to.";
    public const string QuestionsIntro = "The factory asks where you want it to. Answer, or let it decide.";
    public bool ShowsBoard => BoardFactory is not null;

    partial void OnBoardFactoryChanged(Factory? value) => OnPropertyChanged(nameof(ShowsBoard));

    /// <summary>
    /// The board that is open loads beside the list rather than after it: <c>factory.board</c> can take seconds, and
    /// what the page showed stays until the new data is there.
    /// </summary>
    protected override async Task LoadCoreAsync()
    {
        var board = BoardFactory is { } showing ? ShowBoardAsync(showing, false) : Task.CompletedTask;
        List<Factory> factories;
        try
        {
            factories = (await Api.FactoriesAsync(Scope)).ToList();
        }
        catch (RemoteException)
        {
            factories = (await Api.DataAsync("factories.status")).Objects("factories").Select(Factory.Parse).ToList();
        }
        IReadOnlyList<SessionInfo> sessions = [];
        try
        {
            sessions = await Api.SessionsAsync(null);
        }
        catch (Exception)
        {
            // The rows go without the sessions about them.
        }
        Show(factories, factories.Select(f => new FactoryRow(f, MindWheel.Client.Structure.SessionGroups.AboutFactory(sessions, f.Id))).ToList());
        if (BoardFactory is { } open)
        {
            if (factories.FirstOrDefault(f => f.Id == open.Id) is { } again) BoardFactory = again;
            else BoardFactory = null;
        }
        Remember();
        await board;
    }

    private bool _listed;

    private void Show(IReadOnlyList<Factory> factories, IReadOnlyList<FactoryRow> rows)
    {
        _listed = true;
        Replace(Factories, factories);
        Replace(Rows, rows);
        Replace(Questions, factories.SelectMany(f => f.Questions.Select(q => new FactoryQuestionViewModel(f, q))));
    }

    private void Remember()
    {
        if (_listed) Services.Memory.Set(MemoryKey, new Remembered(Factories.ToList(), Rows.ToList(), BoardFactory?.Id));
    }

    public static string StatusTitle(string status) => status switch
    {
        "running" => "Running",
        "paused" => "Paused",
        "windingDown" => "Finishing what it started",
        "stopped" => "Stopped",
        _ => "Not started",
    };

    [RelayCommand] private void New() => Services.Navigator.OpenFactoryEditor(null);
    [RelayCommand] private void Edit(Factory f) => Services.Navigator.OpenFactoryEditor(f.Id);
    [RelayCommand] private Task StartAsync(Factory f) => RunActionAsync("factory.start", Wire.Of(("factory", f.Id)));
    [RelayCommand] private Task PauseAsync(Factory f) => RunActionAsync("factory.pause", Wire.Of(("factory", f.Id)));
    [RelayCommand] private Task ResumeAsync(Factory f) => RunActionAsync("factory.resume", Wire.Of(("factory", f.Id)));
    [RelayCommand] private Task StopAsync(Factory f) => RunActionAsync("factory.stop", Wire.Of(("factory", f.Id)));
    /// <summary>While it finishes up: the run goes on.</summary>
    [RelayCommand] private Task KeepRunningAsync(Factory f) => RunActionAsync("factory.start", Wire.Of(("factory", f.Id)));
    /// <summary>While it finishes up: stop at once, sessions where they are.</summary>
    [RelayCommand] private Task StopNowAsync(Factory f) => RunActionAsync("factory.stop", Wire.Of(("factory", f.Id)));
    [RelayCommand] private Task DuplicateAsync(Factory f) => RunActionAsync("factory.duplicate", Wire.Of(("factory", f.Id), ("name", f.Name + " copy")));
    [RelayCommand] private Task SkipItemAsync((Factory Factory, int WorkItem) p) => RunActionAsync("factory.item.skip", Wire.Of(("factory", p.Factory.Id), ("work_item", p.WorkItem)));
    [RelayCommand] private void OpenTaskSession(FactoryTask t) { if (t.Session is { } s) Services.Navigator.OpenSession(s); }
    [RelayCommand] private void OpenSession(SessionInfo s) => Services.Navigator.OpenSession(s.Id);

    [RelayCommand] private Task OpenBoardAsync(Factory f) => ShowBoardAsync(f, false);
    [RelayCommand] private Task RefreshBoardAsync() => BoardFactory is { } f ? ShowBoardAsync(f, true) : Task.CompletedTask;

    [RelayCommand]
    private void CloseBoard()
    {
        BoardFactory = null;
        Remember();
    }

    private int _boardLoads;

    /// <summary>
    /// Shows a factory's board: the one it showed last at once, if any, then <c>factory.board</c>'s answer over it.
    /// An answer for a board no longer open, or older than one already shown, is dropped.
    /// </summary>
    private async Task ShowBoardAsync(Factory f, bool refresh)
    {
        if (BoardFactory?.Id != f.Id)
        {
            Board = Services.Memory.Get<FactoryBoard>(BoardKey(f.Id));
            ShowLanes(f.Id, Board?.Lanes ?? []);
        }
        BoardFactory = f;
        Remember();
        var n = ++_boardLoads;
        BoardLoading = true;
        try
        {
            var board = await Api.FactoryBoardAsync(f.Id, refresh);
            if (n != _boardLoads || BoardFactory?.Id != f.Id) return;
            Board = board;
            ShowLanes(f.Id, board.Lanes);
            Services.Memory.Set(BoardKey(f.Id), board);
        }
        catch (Exception e)
        {
            if (n == _boardLoads) Services.Notices.Problem(e);
        }
        finally
        {
            if (n == _boardLoads) BoardLoading = false;
        }
    }

    private void ShowLanes(string factory, IReadOnlyList<BoardLane> lanes) =>
        Replace(Lanes, lanes.Select(l => new BoardLaneViewModel(l, l.Cards.Select(c => new BoardCardViewModel(Services, factory, c, ReloadBoardAsync)).ToList())));

    private Task ReloadBoardAsync() => BoardFactory is { } f ? ShowBoardAsync(f, false) : Task.CompletedTask;

    /// <summary>New Tasks with this factory picked to queue them in.</summary>
    [RelayCommand] private void AddTasks() => Services.Navigator.OpenNewTasks(BoardFactory?.Id);

    /// <summary>An Up next item the factory takes first, whatever its rules pick.</summary>
    [RelayCommand] private Task QueueFirstAsync(BoardCardViewModel card) => QueueAsync(card.Card, false);

    [RelayCommand] private Task UnqueueAsync(BoardCardViewModel card) => QueueAsync(card.Card, true);

    private async Task QueueAsync(BoardCard card, bool remove)
    {
        if (BoardFactory is not { } f) return;
        if ((await RunActionAsync(FactoryQueue.Action, FactoryQueue.Params(f.Id, [card.WorkItem], remove), reload: false))?.Ok == true) await ShowBoardAsync(f, false);
    }

    /// <summary>Back to Up next: an item the factory worked on goes back in the queue.</summary>
    [RelayCommand]
    private async Task RequeueAsync(BoardCardViewModel card)
    {
        if (BoardFactory is not { } f) return;
        if ((await RunActionAsync("factory.item.requeue", Wire.Of(("factory", f.Id), ("work_item", card.Card.WorkItem)), reload: false))?.Ok == true) await ShowBoardAsync(f, false);
    }

    /// <summary>Move All Back to Up Next: every item of a lane goes back in the queue, after asking.</summary>
    [RelayCommand]
    private async Task RequeueLaneAsync(BoardLaneViewModel lane)
    {
        if (BoardFactory is not { } f || lane.Cards.Count == 0) return;
        if (!await Services.Dialogs.ConfirmAsync($"Move {lane.Cards.Count} items back to Up next?", "Move Back")) return;
        foreach (var c in lane.Lane.Cards) await RunActionAsync("factory.item.requeue", Wire.Of(("factory", f.Id), ("work_item", c.WorkItem)), reload: false, announce: false);
        await ShowBoardAsync(f, false);
    }

    [RelayCommand]
    private void OpenCard(BoardCardViewModel row)
    {
        var card = row.Card;
        if (card.Session is { } s) Services.Navigator.OpenSession(s);
        else if (card.Url is { } url) Services.Navigator.OpenUrl(url);
    }

    /// <summary>Ask MindWheel about a factory: a Build session that knows the factory, listed under it.</summary>
    [RelayCommand]
    private async Task AskAsync(Factory f)
    {
        var text = AskText.Trim();
        if (text.Length == 0) return;
        try
        {
            var id = await Api.SessionNewAsync(new MindWheel.Client.Api.NewSession("build", null, Scope, text) { Factory = f.Id, Ask = true });
            AskText = "";
            Services.Navigator.OpenSession(id);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task AnswerAsync(FactoryQuestionViewModel q)
    {
        if (q.Answer.Trim().Length == 0) return;
        await RunActionAsync("factory.answer", Wire.Of(("question", q.Question.Id), ("answer", q.Answer.Trim())));
    }

    [RelayCommand]
    private async Task PickOptionAsync((FactoryQuestionViewModel Question, string Option) p)
    {
        p.Question.Answer = p.Option;
        await AnswerAsync(p.Question);
    }

    [RelayCommand] private Task LetItDecideAsync(FactoryQuestionViewModel q) => RunActionAsync("factory.question.skip", Wire.Of(("question", q.Question.Id)));
}

/// <summary>Strategies: built-in, the user's own, and changed built-ins; read, write, delete, draft one with the brain.</summary>
public sealed partial class StrategiesViewModel : PageViewModel
{
    public StrategiesViewModel(AppServices services) : base(services, "Strategies") => ReloadOn("index.changed");

    public ObservableCollection<Strategy> Strategies { get; } = [];

    [ObservableProperty] private Strategy? _selected;
    [ObservableProperty] private string _editTitle = "";
    [ObservableProperty] private string _editSummary = "";
    [ObservableProperty] private string _editInstructions = "";
    [ObservableProperty] private string _editModel = "";
    [ObservableProperty] private bool _isNew;

    public bool CanDelete => Selected is { IsBuiltIn: false } && !IsNew;
    public override bool IsEmpty => Strategies.Count == 0;
    public override string EmptyText => "No strategies.";

    partial void OnSelectedChanged(Strategy? value)
    {
        OnPropertyChanged(nameof(CanDelete));
        if (value is null) return;
        IsNew = false;
        _ = LoadOneAsync(value.Slug);
    }

    protected override async Task LoadCoreAsync()
    {
        var keep = Selected?.Slug;
        Replace(Strategies, (await Api.DataAsync("strategies.list")).Objects("strategies").Select(Strategy.Parse));
        if (keep is not null) Selected = Strategies.FirstOrDefault(s => s.Slug == keep);
    }

    private async Task LoadOneAsync(string slug)
    {
        try
        {
            var s = Strategy.Parse(await Api.DataAsync("strategy.get", Wire.Of(("slug", slug))));
            EditTitle = s.Title;
            EditSummary = s.Summary;
            EditInstructions = s.Instructions ?? "";
            EditModel = s.Model;
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        IsNew = true;
        EditTitle = EditSummary = EditInstructions = EditModel = "";
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (EditTitle.Trim().Length == 0 || EditInstructions.Trim().Length == 0)
        {
            Services.Notices.Show("A strategy needs a title and instructions.", NoticeKind.Problem);
            return;
        }
        var o = await RunActionAsync("strategy.save", Wire.Of(("slug", IsNew ? null : Selected?.Slug), ("title", EditTitle.Trim()),
            ("summary", EditSummary.Trim()), ("instructions", EditInstructions), ("model", EditModel.Trim().Length > 0 ? EditModel.Trim() : null)));
        if (o?.Ok == true) IsNew = false;
    }

    [RelayCommand] private Task DeleteAsync() => Selected is { } s ? RunActionAsync("strategy.delete", Wire.Of(("slug", s.Slug))) : Task.CompletedTask;
    [RelayCommand] private Task DraftWithBrainAsync() => RunActionAsync("strategy.draft", reload: false);
}

public sealed record BuildSource(string? Session, string Title);

/// <summary>One thing to try for a failed build: <c>retry</c>, <c>repair</c> or <c>restart</c>.</summary>
public sealed record DeliveryFix(DeliveryRow Row, string Fix, string Title);

/// <summary>A build in the list: its label, version, why it failed and what to try, and how a fix goes.</summary>
public sealed partial class DeliveryRow(Delivery delivery, DateTimeOffset now) : ObservableObject
{
    public Delivery Delivery { get; } = delivery;
    public string Title => Delivery.Title;
    public string Label => Delivery.Label(now);
    public string? Version => Delivery.VersionLabel;
    public bool IsBuilding => Delivery.IsBuilding;
    public bool IsFailed => Delivery.IsFailed;
    public string? Step => Delivery.Step;
    public string? Message => Delivery.Message;
    public string? DiagnosisTitle => Delivery.Diagnosis?.Title;
    public string? DiagnosisDetail => Delivery.Diagnosis?.Detail;
    public IReadOnlyList<DeliveryFix> Fixes => Delivery.Diagnosis?.Fixes.Select(f => new DeliveryFix(this, f, Diagnosis.FixTitle(f))).ToList() ?? [];
    public bool CanFix => Delivery.WentWrong && Delivery.Fix is null;
    public bool HasLog => Delivery.HasLog;
    public bool CanOpen => !Delivery.IsForPhone && Delivery.Url is { Length: > 0 } && !IsBuilding && !IsFailed;
    public bool CanSendToPhone => Delivery.IsForPhone && !IsBuilding && !IsFailed;

    /// <summary>How the session asked to fix it is getting on.</summary>
    public string? FixStatus => Delivery.Fix switch
    {
        null => null,
        { State: "working" } f => $"“{f.Title ?? "A session"}” is fixing it.",
        { State: "needsYou" } f => $"“{f.Title ?? "The session"}” asks you something before it goes on.",
        { State: "stopped" } f => $"“{f.Title ?? "The session"}” stopped before it finished. Tell it to go on to get the build.",
        { State: "building" } => "Fixed. Building the new version…",
        { State: "fixed" } => "Fixed: the new build is below.",
        { State: "failed" } => "The fixed version failed too.",
        _ => null,
    };

    // "Fix It": what's wrong, in the user's words
    [ObservableProperty] private bool _isFixing;
    [ObservableProperty] private string _fixText = "";
    public const string FixPlaceholder = "Anything to add (optional)";
}

/// <summary>
/// Testing: what a build without a session builds and the sessions to build from, targets with their checklists, a
/// target that builds (its step, Stop, its output), what this PC can't do, and builds: why one failed and what to
/// try, a session to fix it, its log; troubleshooting.
/// </summary>
public sealed partial class TestViewModel : PageViewModel
{
    public TestViewModel(AppServices services) : base(services, "Testing")
    {
        ReloadOn("index.changed");
        On("test.delivery", e =>
        {
            var d = Delivery.Parse(e.Data);
            var i = Deliveries.ToList().FindIndex(r => r.Delivery.Id == d.Id);
            var row = new DeliveryRow(d, Services.Time.GetUtcNow());
            if (i >= 0) Deliveries[i] = row; else Deliveries.Insert(0, row);
            Notify();
        });
        On("test.removed", e =>
        {
            if (Deliveries.FirstOrDefault(r => r.Delivery.Id == e.Data.Text("id")) is { } row) Deliveries.Remove(row);
            Notify();
        });
    }

    public const string Intro = "How builds from sessions and factories reach you to try, on this PC and on your phone.";
    public const string TroubleshootingText = "When builds hang or tools seem missing: stop what hangs, read this PC's settings again and look at its tools again.";

    public ObservableCollection<TestTarget> Targets { get; } = [];
    public ObservableCollection<CompatibilityFinding> Findings { get; } = [];
    public ObservableCollection<DeliveryRow> Deliveries { get; } = [];
    public ObservableCollection<BuildSource> Sources { get; } = [];

    [ObservableProperty] private bool _compatibilityChecked;
    [ObservableProperty] private bool _compatibilityGood = true;
    [ObservableProperty] private bool _checking;
    [ObservableProperty] private string? _note;
    [ObservableProperty] private BuildSource? _source;
    [ObservableProperty] private string? _logTitle;
    [ObservableProperty] private string? _log;
    [ObservableProperty] private string? _logFirstError;
    [ObservableProperty] private bool _logLive;

    public override bool IsEmpty => Targets.Count == 0 && Deliveries.Count == 0;
    public override string EmptyText => "Nothing to test found in this project yet. Look again, or check this PC's tools.";

    /// <summary>The newest builds; older ones fold into Earlier builds (at most eight).</summary>
    public IReadOnlyList<DeliveryRow> Recent => Deliveries.Take(4).ToList();
    public IReadOnlyList<DeliveryRow> Earlier => Deliveries.Skip(4).Take(8).ToList();
    public bool HasEarlier => Deliveries.Count > 4;
    public bool ShowsLog => Log is not null;
    public bool CanRepair => Services.Has("testStop");

    partial void OnLogChanged(string? value) => OnPropertyChanged(nameof(ShowsLog));

    private void Notify()
    {
        OnPropertyChanged(nameof(Recent));
        OnPropertyChanged(nameof(Earlier));
        OnPropertyChanged(nameof(HasEarlier));
        OnPropertyChanged(nameof(IsEmpty));
    }

    protected override async Task LoadCoreAsync()
    {
        var status = await Api.TestStatusAsync(Scope);
        Replace(Targets, status.Targets);
        Replace(Findings, status.Compatibility.Findings);
        CompatibilityChecked = status.Compatibility.Checked;
        CompatibilityGood = status.Compatibility.Good;
        Checking = status.Checking;
        Note = status.Note;
        var now = Services.Time.GetUtcNow();
        Replace(Deliveries, status.Deliveries.Select(d => new DeliveryRow(d, now)));
        Notify();
        if (Sources.Count == 0) _ = LoadSourcesAsync();
    }

    private async Task LoadSourcesAsync()
    {
        try
        {
            var s = await Api.TestSourcesAsync(Scope);
            var list = new List<BuildSource> { new(null, s.LocalTitle) };
            list.AddRange(s.Sessions.Select(x => new BuildSource(x.Id, x.Branch is { } b ? $"“{x.Title}” ({b.Split('/').Last()})" : $"“{x.Title}”")));
            Replace(Sources, list);
        }
        catch (Exception)
        {
            Replace(Sources, [new BuildSource(null, "The project's own copy")]);
        }
        Source ??= Sources.FirstOrDefault();
    }

    public static string ChecklistMark(string status) => status switch
    {
        "ok" => "Ready",
        "missing" => "Missing",
        _ => "Not checked",
    };

    /// <summary>"Building the APK… · 1:42" for a target that builds.</summary>
    public string WorkingText(TestTarget t)
    {
        if (!t.IsBuilding) return "";
        var since = t.WorkingSince is { } s ? Services.Time.GetUtcNow() - s : TimeSpan.Zero;
        var time = since > TimeSpan.Zero ? $" · {(int)since.TotalMinutes}:{since.Seconds:00}" : "";
        return (t.WorkingStep ?? "Building…") + time;
    }

    [RelayCommand] private Task DetectAsync() => RunActionAsync("test.detect", Wire.Of(("scope", Scope)));
    [RelayCommand] private Task CheckAsync() => RunActionAsync("test.check", Wire.Of(("scope", Scope)));

    [RelayCommand]
    private Task DeliverAsync(TestTarget t)
    {
        if (t.Unavailable is { } why)
        {
            Services.Notices.Show(why, NoticeKind.Problem);
            return Task.CompletedTask;
        }
        return RunActionAsync("test.deliver", Wire.Of(("target", t.Id), ("scope", Scope), ("session", Source?.Session)));
    }

    [RelayCommand] private Task StopAsync(TestTarget t) => RunActionAsync("test.stop", Wire.Of(("target", t.Id), ("scope", Scope)));

    /// <summary>Fix Testing: stops what hangs and looks at the tools again; says what it did.</summary>
    [RelayCommand]
    private async Task RepairAsync()
    {
        var o = await RunActionAsync("test.repair", Wire.Of(("scope", Scope)), announce: false);
        if (o is null) return;
        var done = o.Data.Strings("done");
        Services.Notices.Show(done.Count > 0 ? string.Join(" ", done) : o.Speech.Length > 0 ? o.Speech : "Nothing needed fixing.", NoticeKind.Success);
    }

    [RelayCommand] private Task RestartMindWheelAsync() => Settings.RestartMindWheel.RunAsync(Services);

    /// <summary>A diagnosis's fix: build again, fix testing, or restart MindWheel.</summary>
    [RelayCommand]
    private Task ApplyFixAsync(DeliveryFix p) => p.Fix switch
    {
        "retry" => RunActionAsync("test.deliver", Wire.Of(("target", p.Row.Delivery.Target), ("scope", p.Row.Delivery.Scope), ("session", p.Row.Delivery.Session))),
        "repair" => RepairAsync(),
        "restart" => RestartMindWheelAsync(),
        _ => Task.CompletedTask,
    };

    [RelayCommand] private void StartFix(DeliveryRow row) => row.IsFixing = !row.IsFixing;

    [RelayCommand] private Task FixAsync(DeliveryRow row) => FixCoreAsync(row, false);
    [RelayCommand] private Task FixInNewSessionAsync(DeliveryRow row) => FixCoreAsync(row, true);

    private async Task FixCoreAsync(DeliveryRow row, bool fresh)
    {
        try
        {
            var r = await Api.TestFixAsync(row.Delivery.Id, row.FixText, fresh);
            row.IsFixing = false;
            row.FixText = "";
            Services.Notices.Show(r.Speech.Length > 0 ? r.Speech : $"“{r.Title}” is fixing it.", NoticeKind.Success, "Open Session", () => Services.Navigator.OpenSession(r.Session));
            await LoadAsync();
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task ShowLogAsync(DeliveryRow row)
    {
        LogTitle = row.Label.Length > 0 ? $"{row.Title} · {row.Label}" : row.Title;
        try
        {
            var log = await Api.TestLogAsync(row.Delivery.Id);
            Log = log.Log.Length > 0 ? log.Log : "Nothing printed yet.";
            LogFirstError = log.FirstError;
            LogLive = log.Live;
        }
        catch (RemoteException e) when (e.Code == ErrorCodes.NotFound)
        {
            Log = "Nothing printed yet.";
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    /// <summary>Show Output of a target that builds: the log of its building delivery.</summary>
    [RelayCommand]
    private Task ShowOutputAsync(TestTarget t) =>
        Deliveries.FirstOrDefault(r => r.Delivery.Target == t.Id && r.IsBuilding) is { } row ? ShowLogAsync(row) : Task.CompletedTask;

    [RelayCommand] private void CloseLog() => Log = null;

    [RelayCommand]
    private async Task RemoveAsync(DeliveryRow row)
    {
        if (await Try(() => Api.TestRemoveAsync(row.Delivery.Id)))
        {
            Deliveries.Remove(row);
            Notify();
        }
    }

    /// <summary>
    /// A desktop never installs an apk or TestFlight build (engine-host.md, Deliveries): <c>test.send</c> sends the
    /// delivery to the phones of its platform again, with a push to those not connected.
    /// </summary>
    [RelayCommand]
    private Task SendToPhoneAsync(Delivery d) => Try(async () =>
    {
        var platform = await Api.SendToPhoneAsync(d.Id);
        Services.Notices.Show(platform switch
        {
            "android" => "Sent to your Android phone.",
            "ios" => "Sent to your iPhone.",
            _ => "Sent to your phones.",
        }, NoticeKind.Success);
    });

    [RelayCommand]
    private void OpenDelivery(Delivery d)
    {
        if (d.IsForPhone) return;
        if (d.Kind == "preview") Services.Navigator.OpenPreview(d.Id, "index.html", d.Title);
        else if (d.Url is { Length: > 0 } url) Services.Navigator.OpenUrl(url);
    }
}
