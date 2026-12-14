using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Plan;

public sealed partial class TodayItemViewModel(TodayItem item) : ObservableObject
{
    public TodayItem Item { get; } = item;
    public string Text => Item.Text;
    public bool NotRelevant => Item.NotRelevant;
    [ObservableProperty] private bool _done = item.Done;
}

/// <summary>Today: the day's plan, what to decide and the side goal; tick items; run the morning routine.</summary>
public sealed partial class TodayViewModel : PageViewModel
{
    public TodayViewModel(AppServices services) : base(services, "Today") => ReloadOn("index.changed");

    public ObservableCollection<TodayItemViewModel> Today { get; } = [];
    public ObservableCollection<TodayItemViewModel> ToDecide { get; } = [];
    public ObservableCollection<TodayItemViewModel> SideGoal { get; } = [];

    [ObservableProperty] private string _day = "";

    public override bool IsEmpty => Today.Count + ToDecide.Count + SideGoal.Count == 0;
    public override string EmptyText => "No plan for today yet. Run the morning routine to read your mail and calendar and write one.";

    protected override async Task LoadCoreAsync()
    {
        var plan = TodayPlan.Parse(await Api.DataAsync("today.plan"));
        Day = plan.Day;
        Replace(Today, plan.Today.Select(i => new TodayItemViewModel(i)));
        Replace(ToDecide, plan.ToDecide.Select(i => new TodayItemViewModel(i)));
        Replace(SideGoal, plan.SideGoal.Select(i => new TodayItemViewModel(i)));
    }

    [RelayCommand]
    private async Task ToggleAsync(TodayItemViewModel item)
    {
        var done = !item.Done;
        item.Done = done;
        var outcome = await RunActionAsync("today.check", Wire.Of(("item", item.Item.Item), ("done", done)), reload: false, announce: false);
        if (outcome?.Ok != true) item.Done = !done;
    }

    [RelayCommand] private Task MorningAsync() => RunActionAsync("today.morning", reload: false);
    [RelayCommand] private Task SyncCalendarAsync() => RunActionAsync("sync.calendar", reload: false);
    [RelayCommand] private Task SyncMailAsync() => RunActionAsync("sync.email", reload: false);
}

/// <summary>Reminders: open and proposed ones; add, tick, accept, dismiss, move the date.</summary>
public sealed partial class RemindersViewModel : PageViewModel
{
    public RemindersViewModel(AppServices services) : base(services, "Reminders") => ReloadOn("index.changed");

    public ObservableCollection<Reminder> Open { get; } = [];
    public ObservableCollection<Reminder> Proposed { get; } = [];
    public ObservableCollection<Reminder> Done { get; } = [];
    public IReadOnlyList<string> Filters { get; } = ["open", "all"];

    [ObservableProperty] private string _filter = "open";
    [ObservableProperty] private string _newTitle = "";
    [ObservableProperty] private string _newDue = "";

    public override bool IsEmpty => Open.Count + Proposed.Count + Done.Count == 0;
    public override string EmptyText => "No reminders.";

    partial void OnFilterChanged(string value) => _ = LoadAsync();

    protected override async Task LoadCoreAsync()
    {
        var data = await Api.DataAsync("reminders.list", Wire.Of(("status", Filter == "all" ? "all" : null)));
        var all = data.Objects("reminders").Select(Reminder.Parse).ToList();
        Replace(Open, all.Where(r => r.Status == "open"));
        Replace(Proposed, all.Where(r => r.Status == "proposed"));
        Replace(Done, all.Where(r => r.Status is "done" or "dismissed"));
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (NewTitle.Trim().Length == 0) return;
        var o = await RunActionAsync("reminder.create", Wire.Of(("title", NewTitle.Trim()), ("due", NewDue.Trim().Length > 0 ? NewDue.Trim() : null), ("scope", Scope)));
        if (o?.Ok == true)
        {
            NewTitle = "";
            NewDue = "";
        }
    }

    [RelayCommand] private Task CompleteAsync(Reminder r) => RunActionAsync("reminder.update", Wire.Of(("id", r.Id), ("status", "done")));
    [RelayCommand] private Task ReopenAsync(Reminder r) => RunActionAsync("reminder.update", Wire.Of(("id", r.Id), ("status", "open")));
    [RelayCommand] private Task AcceptAsync(Reminder r) => RunActionAsync("reminder.update", Wire.Of(("id", r.Id), ("status", "open")));
    [RelayCommand] private Task DismissAsync(Reminder r) => RunActionAsync("reminder.update", Wire.Of(("id", r.Id), ("status", "dismissed")));
    [RelayCommand] private Task DeleteAsync(Reminder r) => RunActionAsync("reminder.delete", Wire.Of(("id", r.Id)));

    [RelayCommand]
    private async Task MoveAsync(Reminder r)
    {
        var due = await Services.Dialogs.PromptAsync("Move reminder", "New date (YYYY-MM-DD)", r.Due);
        if (!string.IsNullOrWhiteSpace(due)) await RunActionAsync("reminder.update", Wire.Of(("id", r.Id), ("due", due.Trim())));
    }
}

/// <summary>Goals across scopes: progress, status, the coach.</summary>
public sealed partial class GoalsViewModel : PageViewModel
{
    public GoalsViewModel(AppServices services) : base(services, "Goals") => ReloadOn("index.changed");

    public ObservableCollection<Goal> Goals { get; } = [];
    public IReadOnlyList<string> Statuses { get; } = ["active", "paused", "achieved", "dropped"];

    [ObservableProperty] private Goal? _selected;
    [ObservableProperty] private string _newTitle = "";
    [ObservableProperty] private string _newHorizon = "";
    [ObservableProperty] private string _newWhy = "";
    [ObservableProperty] private string _progressText = "";
    [ObservableProperty] private string _coachText = "";

    public override bool IsEmpty => Goals.Count == 0;
    public override string EmptyText => "No goals yet. Add one: what you want, by when, and why it matters.";

    protected override async Task LoadCoreAsync()
    {
        var data = await Api.DataAsync("goals.list");
        var keep = Selected?.Id;
        Replace(Goals, data.Objects("goals").Select(Goal.Parse));
        Selected = Goals.FirstOrDefault(g => g.Id == keep);
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        if (NewTitle.Trim().Length == 0) return;
        var o = await RunActionAsync("goal.create", Wire.Of(("title", NewTitle.Trim()), ("horizon", NewHorizon.Trim().Length > 0 ? NewHorizon.Trim() : null), ("why", NewWhy.Trim().Length > 0 ? NewWhy.Trim() : null)));
        if (o?.Ok == true) NewTitle = NewHorizon = NewWhy = "";
    }

    [RelayCommand]
    private async Task LogProgressAsync()
    {
        if (Selected is null || ProgressText.Trim().Length == 0) return;
        if ((await RunActionAsync("goal.progress", Wire.Of(("id", Selected.Id), ("text", ProgressText.Trim()))))?.Ok == true) ProgressText = "";
    }

    [RelayCommand]
    private async Task AskCoachAsync()
    {
        if (Selected is null || CoachText.Trim().Length == 0) return;
        if ((await RunActionAsync("goal.coach", Wire.Of(("id", Selected.Id), ("text", CoachText.Trim())), reload: false))?.Ok == true) CoachText = "";
    }

    [RelayCommand] private Task SetStatusAsync(string status) => Selected is null ? Task.CompletedTask : RunActionAsync("goal.status", Wire.Of(("id", Selected.Id), ("status", status)));
    [RelayCommand] private Task DeleteAsync() => Selected is null ? Task.CompletedTask : RunActionAsync("goal.delete", Wire.Of(("id", Selected.Id)));
}

public sealed record CountTile(string Title, int Count, string Section);

/// <summary>Project: what needs you in the current scope, its projects, and the way into the projects editor and scans.</summary>
public sealed partial class ProjectViewModel : PageViewModel
{
    public ProjectViewModel(AppServices services) : base(services, "Project") => ReloadOn("index.changed", "projects.changed");

    public ObservableCollection<CountTile> Tiles { get; } = [];
    public ObservableCollection<SessionInfo> Waiting { get; } = [];
    public ObservableCollection<Scan> Scans { get; } = [];

    [ObservableProperty] private string _projectTitle = "";
    [ObservableProperty] private string? _projectId;

    protected override async Task LoadCoreAsync()
    {
        var overview = OverviewData.Parse(await Api.DataAsync("overview", Wire.Of(("scope", Scope))));
        Replace(Tiles,
        [
            new("Facts to approve", overview.ProposedFacts, "facts"),
            new("Follow-ups on you", overview.FollowupsMine, "followups"),
            new("Waiting on others", overview.FollowupsWaiting, "followups"),
            new("Your work items", overview.WorkItems, "backlog"),
            new("Factories running", overview.FactoriesRunning, "factories"),
            new("Factory questions", overview.FactoryQuestions, "factories"),
        ]);
        Replace(Waiting, overview.SessionsWaiting);
        var config = await Api.ProjectsConfigAsync();
        var project = config.Projects.FirstOrDefault(p => p.Scopes.Any(s => s.Id == Scope));
        ProjectTitle = project?.Title ?? "No project";
        ProjectId = project?.Id;
        try
        {
            Replace(Scans, (await Api.DataAsync("scans.list")).Objects("scans").Select(Scan.Parse).Where(s => s.Scope == Scope || project?.Scopes.Any(x => x.Id == s.Scope) == true));
        }
        catch (Exception)
        {
            Scans.Clear();
        }
    }

    [RelayCommand] private void Open(CountTile tile) => Services.Navigator.OpenSection(tile.Section);
    [RelayCommand] private void OpenSession(SessionInfo s) => Services.Navigator.OpenSession(s.Id);
    [RelayCommand] private void EditProjects() => Services.Navigator.OpenProjectsEditor(ProjectId);
    [RelayCommand] private Task ScanAsync() => RunActionAsync("scan.start", Wire.Of(("scopes", Scope is null ? null : new[] { Scope })));
    [RelayCommand] private Task ApplyScanAsync(Scan s) => RunActionAsync("scan.apply", Wire.Of(("id", s.Id)));
    [RelayCommand] private Task PullAsync() => RunActionAsync("repos.pull", Wire.Of(("scope", Scope)), reload: false);
    [RelayCommand] private Task SyncAllAsync() => RunActionAsync("sync.all", reload: false);
}
