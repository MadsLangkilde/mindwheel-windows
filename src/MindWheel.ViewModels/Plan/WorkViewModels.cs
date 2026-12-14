using System.Text.Json.Nodes;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Plan;

/// <summary>Backlog: the tracker's work items (mine or all), proposals waiting to be created, and starting work.</summary>
/// <summary>An item in MindWheel's own tracker.</summary>
public sealed record LocalTask(int Id, string Kind, string Title, string State, int? Parent)
{
    /// <summary>A task goes To Do, In Progress, Done; a backlog item New, Approved, Committed, Done; any can be removed.</summary>
    public IReadOnlyList<string> States => Kind == "task" ? ["To Do", "In Progress", "Done", "Removed"] : ["New", "Approved", "Committed", "Done", "Removed"];
    public string KindTitle => Kind switch { "pbi" => "Backlog item", "bug" => "Bug", "feature" => "Feature", _ => "Task" };
    public static LocalTask Parse(JsonObject o) => new(o.Int("id") ?? 0, o.Str("kind") ?? "task", o.Str("title") ?? "", o.Str("state") ?? "", o.Int("parent"));
}

public sealed partial class BacklogViewModel : PageViewModel
{
    public BacklogViewModel(AppServices services) : base(services, "Backlog") => ReloadOn("index.changed");

    public ObservableCollection<WorkItem> Items { get; } = [];
    public ObservableCollection<EntrySummary> Proposed { get; } = [];
    /// <summary>MindWheel's own tracker, for a scope tracked nowhere else (<c>tasks.list</c>).</summary>
    public ObservableCollection<LocalTask> LocalTasks { get; } = [];
    [ObservableProperty] private string _newTaskTitle = "";
    [ObservableProperty] private string _newTaskKind = "task";
    public bool HasLocalTracker => LocalTasks.Count > 0 || _localTracker;
    private bool _localTracker;

    [ObservableProperty] private bool _mineOnly = true;
    [ObservableProperty] private string _me = "";
    [ObservableProperty] private WorkItem? _selected;
    [ObservableProperty] private string _newTitle = "";
    [ObservableProperty] private bool _newIsBug;

    public override bool IsEmpty => Items.Count == 0 && Proposed.Count == 0;
    public override string EmptyText => MineOnly ? "Nothing in the tracker is assigned to you." : "The tracker has no open items for this project.";

    partial void OnMineOnlyChanged(bool value) => _ = LoadAsync();

    protected override async Task LoadCoreAsync()
    {
        try
        {
            var (me, items) = await Api.TrackerItemsAsync(Scope, MineOnly);
            Me = me;
            Replace(Items, items);
        }
        catch (RemoteException)
        {
            Replace(Items, []);
        }
        try
        {
            Replace(LocalTasks, (await Api.DataAsync("tasks.list", Wire.Of(("scope", Scope), ("kind", "all")))).Objects("items").Select(LocalTask.Parse));
            _localTracker = true;
        }
        catch (Exception)
        {
            _localTracker = false;
            Replace(LocalTasks, []);
        }
        OnPropertyChanged(nameof(HasLocalTracker));
        try
        {
            Replace(Proposed, EntrySummary.List(await Api.DataAsync("backlog.proposed", Wire.Of(("scope", Scope)))));
        }
        catch (Exception)
        {
            Proposed.Clear();
        }
        OnPropertyChanged(nameof(EmptyText));
    }

    [RelayCommand]
    private async Task ProposeAsync()
    {
        if (NewTitle.Trim().Length == 0) return;
        if ((await RunActionAsync("backlog.propose", Wire.Of(("title", NewTitle.Trim()), ("bug", NewIsBug ? true : null), ("scope", Scope))))?.Ok == true) NewTitle = "";
    }

    [RelayCommand]
    private async Task CreateTaskAsync()
    {
        if (NewTaskTitle.Trim().Length == 0) return;
        if ((await RunActionAsync("task.create", Wire.Of(("title", NewTaskTitle.Trim()), ("kind", NewTaskKind), ("scope", Scope))))?.Ok == true) NewTaskTitle = "";
    }

    [RelayCommand] private Task SetTaskStateAsync((LocalTask Task, string State) p) => RunActionAsync("task.update", Wire.Of(("id", p.Task.Id), ("state", p.State), ("scope", Scope)));

    [RelayCommand] private Task CreateAsync(EntrySummary proposal) => RunActionAsync("backlog.create", Wire.Of(("id", proposal.Id), ("sprint", "current")));
    [RelayCommand] private Task RejectAsync(EntrySummary proposal) => RunActionAsync("backlog.reject", Wire.Of(("id", proposal.Id)));
    [RelayCommand] private Task CheckDuplicatesAsync() => RunActionAsync("backlog.duplicates", Wire.Of(("scope", Scope)), reload: false);
    [RelayCommand] private Task ImplementAsync(WorkItem item) => RunActionAsync("workitem.implement", Wire.Of(("id", item.Id), ("scope", Scope)));
    [RelayCommand] private Task SetStateAsync((WorkItem Item, string State) p) => RunActionAsync("workitem.update", Wire.Of(("id", p.Item.Id), ("state", p.State), ("scope", Scope)));
    [RelayCommand] private void OpenInTracker(WorkItem item) { if (item.Url.Length > 0) Services.Navigator.OpenUrl(item.Url); }

    [RelayCommand]
    private async Task CommentAsync(WorkItem item)
    {
        var text = await Services.Dialogs.PromptAsync($"Comment on #{item.Id}", "Comment", multiline: true);
        if (!string.IsNullOrWhiteSpace(text)) await RunActionAsync("workitem.update", Wire.Of(("id", item.Id), ("comment", text), ("scope", Scope)));
    }
}

/// <summary>Pull requests: the user's open ones, what blocks each, and one in full with its threads.</summary>
public sealed partial class PullRequestsViewModel : PageViewModel
{
    public PullRequestsViewModel(AppServices services) : base(services, "Pull Requests") => ReloadOn("index.changed");

    public ObservableCollection<PullRequest> PullRequests { get; } = [];
    public IReadOnlyList<string> Votes { get; } = ["approve", "approve-with-suggestions", "wait-for-author", "reject", "reset"];

    [ObservableProperty] private PullRequest? _selected;
    [ObservableProperty] private PullRequest? _detail;
    [ObservableProperty] private string _comment = "";

    public override bool IsEmpty => PullRequests.Count == 0;
    public override string EmptyText => "No open pull requests.";

    protected override async Task LoadCoreAsync()
    {
        var data = await Api.DataAsync("prs.list");
        Replace(PullRequests, data.Objects("prs").Select(PullRequest.Parse));
        if (Selected is { } s) await LoadDetailAsync(s.Id);
    }

    partial void OnSelectedChanged(PullRequest? value)
    {
        Detail = null;
        if (value is not null) _ = LoadDetailAsync(value.Id);
    }

    private async Task LoadDetailAsync(int id)
    {
        try
        {
            Detail = PullRequest.Parse(await Api.DataAsync("pr.get", Wire.Of(("id", id))));
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    private int? Id => Selected?.Id;

    [RelayCommand] private Task ApproveAsync() => Id is { } id ? RunActionAsync("pr.approve", Wire.Of(("id", id))) : Task.CompletedTask;
    [RelayCommand] private Task VoteAsync(string vote) => Id is { } id ? RunActionAsync("pr.vote", Wire.Of(("id", id), ("vote", vote))) : Task.CompletedTask;
    [RelayCommand] private Task CompleteAsync() => Id is { } id ? RunActionAsync("pr.complete", Wire.Of(("id", id))) : Task.CompletedTask;
    [RelayCommand] private Task AutoCompleteAsync() => Id is { } id ? RunActionAsync("pr.complete", Wire.Of(("id", id), ("auto", true))) : Task.CompletedTask;
    [RelayCommand] private Task HandleCommentsAsync() => Id is { } id ? RunActionAsync("pr.comments.handle", Wire.Of(("id", id), ("mode", "withMe")), reload: false) : Task.CompletedTask;
    [RelayCommand] private Task FixConflictsAsync() => Id is { } id ? RunActionAsync("pr.conflicts", Wire.Of(("id", id)), reload: false) : Task.CompletedTask;
    [RelayCommand] private Task FixBuildAsync() => Id is { } id ? RunActionAsync("pr.build.fix", Wire.Of(("id", id)), reload: false) : Task.CompletedTask;
    [RelayCommand] private Task RerunBuildAsync() => Id is { } id ? RunActionAsync("pr.build.rerun", Wire.Of(("id", id)), reload: false) : Task.CompletedTask;
    [RelayCommand] private Task ResolveThreadAsync(PrThread t) => Id is { } id ? RunActionAsync("pr.thread", Wire.Of(("id", id), ("thread", t.Id), ("status", "fixed"))) : Task.CompletedTask;

    [RelayCommand]
    private async Task PostCommentAsync()
    {
        if (Id is not { } id || Comment.Trim().Length == 0) return;
        if ((await RunActionAsync("pr.comment", Wire.Of(("id", id), ("text", Comment.Trim()))))?.Ok == true) Comment = "";
    }

    [RelayCommand]
    private async Task ReplyAsync(PrThread t)
    {
        if (Id is not { } id) return;
        var text = await Services.Dialogs.PromptAsync("Reply", "Your reply", multiline: true);
        if (!string.IsNullOrWhiteSpace(text)) await RunActionAsync("pr.reply", Wire.Of(("id", id), ("thread", t.Id), ("text", text)));
    }

    [RelayCommand] private void OpenInBrowser() { if (Selected?.Url is { Length: > 0 } u) Services.Navigator.OpenUrl(u); }
}

/// <summary>Meetings: what's coming up from the calendar and the day's meetings; starting one opens the companion.</summary>
public sealed partial class MeetingsViewModel : PageViewModel
{
    public MeetingsViewModel(AppServices services) : base(services, "Meetings")
    {
        ReloadOn("index.changed", "meeting.changed");
        NotesPage = new MeetingNotesViewModel(services);
    }

    /// <summary>The Calendar/Notes switch at the top: Notes lists every meeting's notes and summary.</summary>
    [ObservableProperty] private bool _showsNotes;
    public MeetingNotesViewModel NotesPage { get; }

    partial void OnShowsNotesChanged(bool value)
    {
        if (value) _ = NotesPage.LoadAsync();
    }

    public override void Dispose()
    {
        NotesPage.Dispose();
        base.Dispose();
    }

    public ObservableCollection<CalendarEvent> Upcoming { get; } = [];
    public ObservableCollection<EntrySummary> Notes { get; } = [];

    [ObservableProperty] private string _day = "";
    [ObservableProperty] private string? _next;
    [ObservableProperty] private string _newTitle = "";
    [ObservableProperty] private string _newDate = "";

    public override bool IsEmpty => Upcoming.Count == 0 && Notes.Count == 0;
    public override string EmptyText => "No meetings coming up.";

    protected override async Task LoadCoreAsync()
    {
        var cal = await Api.DataAsync("calendar.upcoming", Wire.Of(("days", 7), ("scope", Scope)));
        Replace(Upcoming, cal.Objects("events").Select(CalendarEvent.Parse));
        Next = cal.Text("next");
        Replace(Notes, EntrySummary.List(await Api.DataAsync("meetings.list", Wire.Of(("day", Day.Length > 0 ? Day : null), ("scope", Scope)))));
    }

    [RelayCommand]
    private async Task StartAsync(CalendarEvent? ev)
    {
        var o = await RunActionAsync("meeting.mac.start", Wire.Of(("event", ev?.Id), ("scope", Scope)), reload: false);
        if (o?.Ok == true) Services.Navigator.OpenMeeting(o.Data.Text("meeting"));
    }

    [RelayCommand] private Task PrepareAsync(CalendarEvent ev) => RunActionAsync("meeting.prepare", Wire.Of(("meeting", ev.Id)), reload: false);
    [RelayCommand] private void OpenNotes(EntrySummary e) => Services.Navigator.OpenEntry(e.Id);
    [RelayCommand] private void OpenLive(CalendarEvent ev) => Services.Navigator.OpenMeeting(ev.Id);

    [RelayCommand]
    private async Task PlanAsync()
    {
        if (NewTitle.Trim().Length == 0 || NewDate.Trim().Length == 0) return;
        if ((await RunActionAsync("meeting.create", Wire.Of(("title", NewTitle.Trim()), ("date", NewDate.Trim()), ("scope", Scope))))?.Ok == true) NewTitle = NewDate = "";
    }
}

/// <summary>
/// The meeting companion: the meeting the engine runs on this PC (<c>meeting.mac.*</c>). The engine captures audio
/// through the shell's <c>platform.audio.capture</c>; this screen shows the live transcript, takes notes, and files
/// the summary and proposals at the end.
/// </summary>
public sealed partial class MeetingCompanionViewModel : PageViewModel
{
    public MeetingCompanionViewModel(AppServices services, string? meeting) : base(services, "Meeting")
    {
        Meeting = meeting;
        On("meeting.changed", e =>
        {
            if (Meeting is null || e.Data.Text("meeting") == Meeting) _ = LoadAsync();
        });
    }

    [ObservableProperty] private string? _meeting;
    [ObservableProperty] private string _stage = "";
    [ObservableProperty] private bool _transcribing;
    [ObservableProperty] private string _notes = "";
    [ObservableProperty] private string _note = "";
    [ObservableProperty] private string? _started;

    public ObservableCollection<TranscriptLine> Transcript { get; } = [];
    public ObservableCollection<EntrySummary> Proposals { get; } = [];

    public bool IsLive => Stage == "live";
    public bool IsReview => Stage == "review";
    public bool IsOpen => Meeting is not null && Stage.Length > 0;
    public string StageTitle => Stage switch
    {
        "prepare" => "Preparing",
        "live" => Transcribing ? "Live · transcribing" : "Live",
        "summarizing" => $"{Services.Brain} is writing the summary…",
        "review" => "Review the summary and proposals, then file them",
        "filed" => "Filed",
        _ => "No meeting open",
    };
    public override bool IsEmpty => !IsOpen;
    public override string EmptyText => "No meeting is running. Start one from Meetings, or start a quick one here.";

    partial void OnStageChanged(string value)
    {
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsReview));
        OnPropertyChanged(nameof(IsOpen));
        OnPropertyChanged(nameof(StageTitle));
    }

    partial void OnTranscribingChanged(bool value) => OnPropertyChanged(nameof(StageTitle));

    protected override async Task LoadCoreAsync()
    {
        var s = HostMeetingStatus.Parse(await Api.DataAsync("meeting.mac.status", Wire.Of(("meeting", Meeting))));
        if (!s.IsOpen)
        {
            Stage = "";
            Transcript.Clear();
            Proposals.Clear();
            return;
        }
        Meeting = s.Meeting;
        Title = s.Title.Length > 0 ? s.Title : "Meeting";
        Stage = s.Stage;
        Transcribing = s.Transcribing;
        Notes = s.Notes;
        Started = s.Started;
        Replace(Transcript, s.Transcript);
        Replace(Proposals, s.Proposals);
    }

    [RelayCommand]
    private async Task QuickStartAsync()
    {
        var o = await RunActionAsync("meeting.mac.start", Wire.Of(("scope", Scope)), reload: false);
        if (o?.Ok == true)
        {
            Meeting = o.Data.Text("meeting");
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task AddNoteAsync()
    {
        if (Note.Trim().Length == 0) return;
        if ((await RunActionAsync("meeting.mac.note", Wire.Of(("text", Note.Trim()), ("meeting", Meeting)), announce: false))?.Ok == true) Note = "";
    }

    [RelayCommand] private Task ToggleTranscriptionAsync() => RunActionAsync("meeting.mac.transcribe", Wire.Of(("on", !Transcribing), ("meeting", Meeting)));
    [RelayCommand] private Task StopAsync() => RunActionAsync("meeting.mac.stop", Wire.Of(("meeting", Meeting)));
    [RelayCommand] private Task FileAsync() => RunActionAsync("meeting.mac.file", Wire.Of(("meeting", Meeting)));
}
