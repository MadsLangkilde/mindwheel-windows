using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

/// <summary>One rule's row: its sentence (Markdown) with Edit and Remove.</summary>
public sealed record TrackerRuleRow(TrackerRule Rule)
{
    public IReadOnlyList<TextPiece> Pieces => MarkdownText.Pieces(Rule.Sentence);
    public string PlainSentence => Rule.Sentence.Replace("**", "");
}

/// <summary>The rules of one project, or of all projects.</summary>
public sealed record TrackerRuleGroup(string Title, IReadOnlyList<TrackerRuleRow> Rules);

/// <summary>
/// Settings → Work Item States (<c>tracker.rules</c>): the rules for moving work items on the board as work starts,
/// gets a pull request and is merged, grouped by project with All projects first, and the editor for one.
/// </summary>
public sealed partial class TrackerRulesViewModel : PageViewModel
{
    public TrackerRulesViewModel(AppServices services) : base(services, "Work Item States") { }

    public const string Intro = "MindWheel moves work items on your board as work starts, gets a pull request and is merged. When no rule says what to do, it asks, and can remember your answer.";
    public const string BackwardsNote = "A rule never moves an item backwards: one already there or further along stays where it is.";
    public static readonly IReadOnlyList<string> CommonTypes = ["Product Backlog Item", "Bug", "User Story", "Task"];
    public static IReadOnlyList<Choice> ActionChoices { get; } = [new("set", "Move to a state"), new("ask", "Ask me"), new("leave", "Leave it")];

    private TrackerRuleSet _set = new([], TrackerRuleSet.StandardEvents, []);

    public ObservableCollection<TrackerRuleGroup> Groups { get; } = [];
    public ObservableCollection<Choice> Events { get; } = [];
    public ObservableCollection<Choice> Projects { get; } = [];
    public ObservableCollection<Choice> Types { get; } = [];
    public ObservableCollection<string> States { get; } = [];

    public override bool IsEmpty => _set.Rules.Count == 0;
    public override string EmptyText => "No rules yet. Answer “Every time…” when a session asks, or add one here.";

    // The editor: shown in the page above the rules while a rule is added or changed.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing))] private TrackerRule? _editing;
    [ObservableProperty] private bool _isNewRule;
    [ObservableProperty] private string _editEvent = "start";
    [ObservableProperty] private string _editScope = "";
    [ObservableProperty] private string _editType = "";
    [ObservableProperty] private string _editTag = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MovesToState), nameof(CanSave))] private string _editAction = "ask";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave))] private string _editState = "";
    [ObservableProperty] private bool _isLoadingTypes;

    public bool IsEditing => Editing is not null;
    public string EditorTitle => IsNewRule ? "New Rule" : "Change Rule";
    public string SaveTitle => IsNewRule ? "Add Rule" : "Save";
    public bool MovesToState => EditAction == "set";
    public bool HasStates => States.Count > 0;
    public bool PicksState => MovesToState && HasStates;
    public bool TypesState => MovesToState && !HasStates;
    public bool CanSave => !MovesToState || EditState.Trim().Length > 0;

    protected override async Task LoadCoreAsync() => Show(TrackerRuleSet.Parse(await Api.DataAsync("tracker.rules")));

    private void Show(TrackerRuleSet set)
    {
        _set = set;
        Replace(Events, set.Events.Select(e => new Choice(e.Id, e.Title)));
        var order = set.Events.Select(e => e.Id).ToList();
        int Rank(TrackerRule r) => order.IndexOf(r.Event) is var i and >= 0 ? i : order.Count;
        var scopes = new List<string?> { null };
        scopes.AddRange(set.Rules.Select(r => r.Scope).OfType<string>().Distinct().OrderBy(ScopeTitle, StringComparer.CurrentCultureIgnoreCase));
        Replace(Groups, scopes.Select(sc => (sc, rules: set.Rules.Where(r => r.Scope == sc).OrderBy(Rank).ThenBy(r => r.Created).ToList()))
            .Where(g => g.rules.Count > 0)
            .Select(g => new TrackerRuleGroup(g.sc is null ? "All Projects" : ScopeTitle(g.sc), g.rules.Select(r => new TrackerRuleRow(r)).ToList())));
        var projects = set.Projects.Select(p => new Choice(p.Scope, p.Title)).ToList();
        foreach (var sc in set.Rules.Select(r => r.Scope).OfType<string>().Distinct())
            if (projects.All(p => p.Id != sc)) projects.Add(new Choice(sc, ScopeTitle(sc)));
        Replace(Projects, new[] { new Choice("", "All projects") }.Concat(projects));
        UpdateTypes();
        OnPropertyChanged(nameof(IsEmpty));
    }

    public string ScopeTitle(string scope) =>
        _set.Projects.FirstOrDefault(p => p.Scope == scope)?.Title
        ?? Services.Hello?.Scopes.FirstOrDefault(s => s.Id == scope)?.Title
        ?? scope;

    private IEnumerable<TrackerType> KnownTypes =>
        EditScope.Length == 0 ? _set.Projects.SelectMany(p => p.Types) : _set.Projects.FirstOrDefault(p => p.Scope == EditScope)?.Types ?? [];

    private static bool SameType(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>The types known for the chosen project (all projects' for All projects), else the common ones; and the chosen type's states.</summary>
    private void UpdateTypes()
    {
        var known = KnownTypes.ToList();
        var names = new List<string>();
        foreach (var n in known.Select(t => t.Name).Concat(known.Count == 0 ? CommonTypes : []).Concat(EditType.Length > 0 ? [EditType] : Array.Empty<string>()))
            if (!names.Any(x => SameType(x, n))) names.Add(n);
        Replace(Types, new[] { new Choice("", "Any type") }.Concat(names.Select(n => new Choice(n, n))));
        OnPropertyChanged(nameof(EditType));
        UpdateStates();
    }

    private void UpdateStates()
    {
        var names = new List<string>();
        foreach (var s in KnownTypes.Where(t => EditType.Length == 0 || SameType(t.Name, EditType)).SelectMany(t => t.States))
            if (s.Category != "Removed" && s.Name != "Removed" && !names.Contains(s.Name)) names.Add(s.Name);
        Replace(States, names);
        OnPropertyChanged(nameof(EditState));
        Notify(nameof(HasStates), nameof(PicksState), nameof(TypesState));
    }

    // A list's selection goes empty while its items are replaced, and its two-way binding writes that back: keep the value.
    partial void OnEditEventChanged(string? oldValue, string newValue) { if (newValue is null) EditEvent = oldValue ?? "start"; }
    partial void OnEditStateChanged(string? oldValue, string newValue) { if (newValue is null) EditState = oldValue ?? ""; }

    partial void OnEditActionChanged(string? oldValue, string newValue)
    {
        if (newValue is null) EditAction = oldValue ?? "ask";
        else Notify(nameof(PicksState), nameof(TypesState));
    }

    partial void OnEditTypeChanged(string? oldValue, string newValue)
    {
        if (newValue is null) EditType = oldValue ?? "";
        else if (IsEditing && oldValue != newValue) UpdateStates();
    }

    partial void OnEditScopeChanged(string? oldValue, string newValue)
    {
        if (newValue is null) EditScope = oldValue ?? "";
        else if (IsEditing && oldValue != newValue)
        {
            UpdateTypes();
            _ = LoadTypesAsync(newValue);
        }
    }

    partial void OnIsNewRuleChanged(bool value) => Notify(nameof(EditorTitle), nameof(SaveTitle));

    private void Notify(params string[] names)
    {
        foreach (var n in names) OnPropertyChanged(n);
    }

    /// <summary>Reads a project's work item types and states from its board (<c>tracker.rules</c> with <c>scope</c>).</summary>
    private async Task LoadTypesAsync(string scope)
    {
        if (scope.Length == 0) return;
        IsLoadingTypes = true;
        try
        {
            var r = await Api.RunAsync("tracker.rules", Wire.Of(("scope", scope)));
            if (r.Ok)
            {
                var set = TrackerRuleSet.Parse(r.Data);
                _set = _set with { Projects = set.Projects };
                if (EditScope == scope) UpdateTypes();
            }
        }
        catch (Exception)
        {
            // The types typed or known so far still do.
        }
        finally
        {
            IsLoadingTypes = false;
        }
    }

    [RelayCommand]
    private void Add()
    {
        IsNewRule = true;
        Begin(new TrackerRule("", "start", null, null, null, "ask", null, "", 0));
    }

    [RelayCommand]
    private void Edit(TrackerRuleRow row)
    {
        IsNewRule = false;
        Begin(row.Rule);
    }

    private void Begin(TrackerRule rule)
    {
        Editing = null;
        EditEvent = rule.Event;
        EditScope = rule.Scope ?? "";
        EditType = rule.Type ?? "";
        EditTag = rule.Tag ?? "";
        EditAction = rule.Action;
        EditState = rule.State ?? "";
        Editing = rule;
        UpdateTypes();
        _ = LoadTypesAsync(EditScope);
    }

    [RelayCommand] private void Cancel() => Editing = null;

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Editing is not { } rule || !CanSave) return;
        var set = new JsonObject
        {
            ["event"] = EditEvent,
            ["scope"] = EditScope.Length > 0 ? EditScope : null,
            ["type"] = EditType.Trim().Length > 0 ? EditType.Trim() : null,
            ["tag"] = EditTag.Trim().Length > 0 ? EditTag.Trim() : null,
            ["action"] = EditAction,
        };
        if (!IsNewRule) set["id"] = rule.Id;
        if (MovesToState) set["state"] = EditState.Trim();
        var before = _set.Rules.Select(r => r.Id).ToHashSet();
        var r = await RunActionAsync("tracker.rules", Wire.Of(("set", set)), reload: false, announce: false);
        if (r?.Ok != true) return;
        var now = TrackerRuleSet.Parse(r.Data);
        Show(now);
        var saved = IsNewRule ? now.Rules.FirstOrDefault(x => !before.Contains(x.Id)) : now.Rules.FirstOrDefault(x => x.Id == rule.Id);
        var sentence = saved is null ? "the rule" : new TrackerRuleRow(saved).PlainSentence;
        Services.Notices.Show((IsNewRule ? "Added: " : "Saved: ") + sentence, NoticeKind.Success);
        Editing = null;
    }

    [RelayCommand]
    private async Task RemoveAsync(TrackerRuleRow row)
    {
        var r = await RunActionAsync("tracker.rules", Wire.Of(("remove", row.Rule.Id)), reload: false, announce: false);
        if (r?.Ok != true) return;
        Show(TrackerRuleSet.Parse(r.Data));
        if (Editing?.Id == row.Rule.Id) Editing = null;
        Services.Notices.Show("Removed the rule. MindWheel asks again in its place.", NoticeKind.Success);
    }
}
