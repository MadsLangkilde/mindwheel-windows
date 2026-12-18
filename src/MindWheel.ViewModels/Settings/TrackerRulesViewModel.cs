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

/// <summary>
/// Where a rule moves an item, in "Move to": a board column (<c>column:&lt;name&gt;</c>) or a state
/// (<c>state:&lt;name&gt;</c>), listed under Columns and States.
/// </summary>
public sealed record TrackerTarget(string Id, string Title, bool IsColumn)
{
    public const string ColumnPrefix = "column:";
    public const string StatePrefix = "state:";

    public static TrackerTarget Column(TrackerColumn c) =>
        new(ColumnPrefix + c.Name, c.State.Length == 0 ? $"The {c.Name} column" : $"The {c.Name} column ({c.State})", true);

    public static TrackerTarget State(string s) => new(StatePrefix + s, s, false);

    /// <summary>"The In PR column" or "Active", for a target not among the known ones; "Choose…" for none.</summary>
    public static string Label(string id) =>
        id.StartsWith(ColumnPrefix, StringComparison.Ordinal) && id.Length > ColumnPrefix.Length ? $"The {id[ColumnPrefix.Length..]} column"
        : id.StartsWith(StatePrefix, StringComparison.Ordinal) && id.Length > StatePrefix.Length ? id[StatePrefix.Length..]
        : "Choose…";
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

    public const string Intro = "MindWheel moves work items on your board as work starts, gets a pull request and is merged: to a column of the board (In PR keeps the item In Progress) or to a state. When no rule says what to do, it asks, and can remember your answer.";
    public const string BackwardsNote = "A rule never moves an item backwards: one already there or further along stays where it is. A column keeps the item in the state it maps to, so In PR can keep it In Progress.";
    public static readonly IReadOnlyList<string> CommonTypes = ["Product Backlog Item", "Bug", "User Story", "Task"];
    public const string Move = "move";
    public static IReadOnlyList<Choice> ActionChoices { get; } = [new(Move, "Move on the board"), new("ask", "Ask me"), new("leave", "Leave it")];

    private TrackerRuleSet _set = new([], TrackerRuleSet.StandardEvents, []);

    public ObservableCollection<TrackerRuleGroup> Groups { get; } = [];
    public ObservableCollection<Choice> Events { get; } = [];
    public ObservableCollection<Choice> Projects { get; } = [];
    public ObservableCollection<Choice> Types { get; } = [];
    public ObservableCollection<string> States { get; } = [];
    /// <summary>The board columns of the chosen type (any type: every one known, without their states when the types' differ).</summary>
    public ObservableCollection<TrackerColumn> Columns { get; } = [];
    /// <summary>"Move to": the columns, then the states, for the menu's two sections.</summary>
    public ObservableCollection<TrackerTarget> Targets { get; } = [];

    public override bool IsEmpty => _set.Rules.Count == 0;
    public override string EmptyText => "No rules yet. Answer “Every time…” when a session asks, or add one here.";

    // The editor: shown in the page above the rules while a rule is added or changed.
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsEditing))] private TrackerRule? _editing;
    [ObservableProperty] private bool _isNewRule;
    [ObservableProperty] private string _editEvent = "start";
    [ObservableProperty] private string _editScope = "";
    [ObservableProperty] private string _editType = "";
    [ObservableProperty] private string _editTag = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MovesToState), nameof(MovesOnBoard), nameof(CanSave))] private string _editAction = "ask";
    /// <summary>The state typed while the board's states and columns aren't known.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave))] private string _editState = "";
    /// <summary>Where "Move on the board" goes: <c>column:&lt;name&gt;</c> or <c>state:&lt;name&gt;</c>.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSave), nameof(TargetTitle))] private string _editTarget = "";
    [ObservableProperty] private bool _isLoadingTypes;

    public bool IsEditing => Editing is not null;
    public string EditorTitle => IsNewRule ? "New Rule" : "Change Rule";
    public string SaveTitle => IsNewRule ? "Add Rule" : "Save";
    public bool MovesOnBoard => EditAction == Move;
    /// <summary>The same as <see cref="MovesOnBoard"/>: the move's own note and fields show.</summary>
    public bool MovesToState => MovesOnBoard;
    public bool HasStates => States.Count > 0;
    public bool HasColumns => Columns.Count > 0;
    /// <summary>"Move to" lists the board's columns and states.</summary>
    public bool PicksTarget => MovesOnBoard && (HasStates || HasColumns);
    public bool PicksState => PicksTarget;
    /// <summary>Neither is known yet: the state is typed.</summary>
    public bool TypesState => MovesOnBoard && !HasStates && !HasColumns;
    public string TargetTitle => TrackerTarget.Label(EditTarget);
    public bool CanSave => !MovesOnBoard || Chosen() is not null;

    /// <summary>The move the editor describes: (column, null) or (null, state); null when none is chosen.</summary>
    private (string? Column, string? State)? Chosen()
    {
        if (!HasStates && !HasColumns) return EditState.Trim() is { Length: > 0 } typed ? (null, typed) : null;
        if (EditTarget.StartsWith(TrackerTarget.ColumnPrefix, StringComparison.Ordinal) && EditTarget.Length > TrackerTarget.ColumnPrefix.Length)
            return (EditTarget[TrackerTarget.ColumnPrefix.Length..], null);
        if (EditTarget.StartsWith(TrackerTarget.StatePrefix, StringComparison.Ordinal) && EditTarget.Length > TrackerTarget.StatePrefix.Length)
            return (null, EditTarget[TrackerTarget.StatePrefix.Length..]);
        return null;
    }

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
        var types = KnownTypes.Where(t => EditType.Length == 0 || SameType(t.Name, EditType)).ToList();
        var names = new List<string>();
        foreach (var s in types.SelectMany(t => t.States))
            if (s.Category != "Removed" && s.Name != "Removed" && !names.Contains(s.Name)) names.Add(s.Name);
        Replace(States, names);
        var columns = new List<TrackerColumn>();
        foreach (var c in types.SelectMany(t => t.BoardColumns))
            if (columns.All(x => x.Name != c.Name)) columns.Add(types.Count > 1 && EditType.Length == 0 ? c with { State = "" } : c);
        Replace(Columns, columns);
        Replace(Targets, columns.Select(TrackerTarget.Column).Concat(names.Select(TrackerTarget.State)));
        OnPropertyChanged(nameof(EditState));
        Notify(nameof(HasStates), nameof(HasColumns), nameof(PicksTarget), nameof(PicksState), nameof(TypesState), nameof(CanSave));
    }

    // A list's selection goes empty while its items are replaced, and its two-way binding writes that back: keep the value.
    partial void OnEditEventChanged(string? oldValue, string newValue) { if (newValue is null) EditEvent = oldValue ?? "start"; }
    partial void OnEditStateChanged(string? oldValue, string newValue) { if (newValue is null) EditState = oldValue ?? ""; }

    partial void OnEditActionChanged(string? oldValue, string newValue)
    {
        if (newValue is null) EditAction = oldValue ?? "ask";
        else Notify(nameof(PicksTarget), nameof(PicksState), nameof(TypesState));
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

    /// <summary>
    /// Reads a project's work item types, states and board columns (<c>tracker.rules</c> with <c>scope</c>); for All
    /// projects, every project's.
    /// </summary>
    private async Task LoadTypesAsync(string scope)
    {
        List<string> scopes = scope.Length > 0 ? [scope] : _set.Projects.Select(p => p.Scope).ToList();
        if (scopes.Count == 0) return;
        IsLoadingTypes = true;
        try
        {
            foreach (var s in scopes)
            {
                var r = await Api.RunAsync("tracker.rules", Wire.Of(("scope", s)));
                if (!r.Ok) continue;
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
        EditAction = rule.Action is "set" or "column" ? Move : rule.Action;
        EditState = rule.State ?? "";
        EditTarget = rule.Action == "column" && rule.Column is { } c ? TrackerTarget.ColumnPrefix + c
            : rule.State is { } st ? TrackerTarget.StatePrefix + st : "";
        Editing = rule;
        UpdateTypes();
        _ = LoadTypesAsync(EditScope);
    }

    [RelayCommand] private void Cancel() => Editing = null;

    /// <summary>A pick in "Move to".</summary>
    [RelayCommand] private void PickTarget(TrackerTarget target) => EditTarget = target.Id;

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
        };
        if (!IsNewRule) set["id"] = rule.Id;
        if (MovesOnBoard && Chosen() is { } move)
        {
            set["action"] = move.Column is not null ? "column" : "set";
            if (move.Column is { } column) set["column"] = column;
            else set["state"] = move.State;
        }
        else set["action"] = MovesOnBoard ? "ask" : EditAction;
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
