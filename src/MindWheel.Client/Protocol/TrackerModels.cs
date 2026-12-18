using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

// Work items on the board (remote-api.md "Work items on the board"): a session's trackerAsk, and tracker.rules.

/// <summary>A state of a work item type, in workflow order, with its category (Proposed, InProgress, Resolved, Completed, Removed).</summary>
public sealed record TrackerState(string Name, string Category)
{
    public static TrackerState? Parse(JsonObject o) => o.Str("name") is { Length: > 0 } n ? new(n, o.Str("category") ?? "") : null;
}

/// <summary>A column of an Azure DevOps board, with the state it keeps the item's type in (empty when the types' boards differ).</summary>
public sealed record TrackerColumn(string Name, string State)
{
    public static TrackerColumn? Parse(JsonObject o) => o.Str("name")?.Trim() is { Length: > 0 } n ? new(n, o.Str("state")?.Trim() ?? "") : null;

    /// <summary>"In PR (In Progress)" in a list of columns; just the name when its state isn't known.</summary>
    public string Label => State.Length == 0 ? Name : $"{Name} ({State})";
}

/// <summary>One "Every time for …" answer: a rule for the item's type in its project, only for items with <see cref="Tag"/> when there is one.</summary>
public sealed record TrackerRemember(string Title, string? Tag);

/// <summary>
/// <c>trackerAsk</c> on a session: whether to move its work item on the board, as work starts on it, a pull request is
/// made for it or it is merged. Answered with <c>session.tracker</c>.
/// </summary>
public sealed record TrackerAsk(
    int WorkItem, string Title, string Type, string Event, string Current, string? Suggested,
    IReadOnlyList<TrackerState> States, IReadOnlyList<string> Tags, string Scope, string ScopeTitle, string Tracker,
    string Question, IReadOnlyList<TrackerRemember> Remember, string? Reason,
    string? Column = null, IReadOnlyList<TrackerColumn>? Columns = null, string? SuggestedColumn = null)
{
    /// <summary>The board's columns in order; empty without a board (and from older engines).</summary>
    public IReadOnlyList<TrackerColumn> BoardColumns => Columns ?? [];

    /// <summary>The card's title: "Move #7311 on the board?"</summary>
    public string Headline => $"Move #{WorkItem} on the board?";

    /// <summary>What happened: "A pull request was made".</summary>
    public string Happening => Event switch
    {
        "pr" => "A pull request was made",
        "merged" => "The pull request was merged",
        _ => "Implementation started",
    };

    /// <summary>Where it is, in a quiet line: "Bug · In Progress · column Active · Azure DevOps".</summary>
    public string WhereItIs => string.Join(" · ", new[]
    {
        Type.Length == 0 ? null : TrackerTypes.Short(Type),
        Current.Length == 0 ? null : Current,
        Column is null ? null : $"column {Column}",
        Tracker.Length == 0 ? null : Tracker,
    }.OfType<string>());

    /// <summary>
    /// The answer offered first: "Move to In PR (stays In Progress)" (a column, with the state it keeps when that is
    /// the current one), "Move to Active", or "Set to Resolved"; null when nothing is suggested.
    /// </summary>
    public string? PrimaryTitle
    {
        get
        {
            if (SuggestedColumn is { } c)
            {
                var keeps = BoardColumns.FirstOrDefault(x => Same(x.Name, c))?.State;
                return keeps is { Length: > 0 } && Same(keeps, Current) ? $"Move to {c} (stays {keeps})" : $"Move to {c}";
            }
            return Suggested is { } s ? $"Set to {s}" : null;
        }
    }

    /// <summary>"Another column or state…": the columns but the one it is in.</summary>
    public IReadOnlyList<TrackerColumn> OtherColumns => BoardColumns.Where(c => Column is null || !Same(c.Name, Column)).ToList();

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>"Another state…": every state but the current one and Removed.</summary>
    public IReadOnlyList<string> OtherStates => States
        .Where(s => !string.Equals(s.Name, Current, StringComparison.OrdinalIgnoreCase) && s.Name != "Removed" && s.Category != "Removed")
        .Select(s => s.Name).ToList();

    /// <summary>Neither its states nor its board's columns are known (the tracker is reached only through Claude): a text field instead of the list.</summary>
    public bool TypesState => States.Count == 0 && BoardColumns.Count == 0;

    /// <summary>The same ask: a later event or another item replaces it.</summary>
    public string Key => $"{WorkItem}:{Event}:{Question}:{Column}:{SuggestedColumn}";

    public static TrackerAsk? Parse(JsonObject? o)
    {
        if (o?.Int("workItem") is not { } id) return null;
        var tags = o.Strings("tags");
        var remember = o.Objects("remember").Select(r => r.Str("title") is { Length: > 0 } t ? new TrackerRemember(t, r.Str("tag") is { Length: > 0 } tag ? tag : null) : null)
            .OfType<TrackerRemember>().ToList();
        var question = o.Str("question")?.Trim() ?? "";
        if (question.Length == 0) question = $"Move #{id} on the board?";
        var suggested = o.Str("suggested")?.Trim();
        var reason = o.Str("reason")?.Trim();
        var column = o.Str("column")?.Trim();
        var suggestedColumn = o.Str("suggestedColumn")?.Trim();
        return new TrackerAsk(id, o.Str("title") ?? "", o.Str("type") ?? "", o.Str("event") ?? "", o.Str("current") ?? "",
            string.IsNullOrEmpty(suggested) ? null : suggested,
            o.Objects("states").Select(TrackerState.Parse).OfType<TrackerState>().ToList(), tags,
            o.Str("scope") ?? "", o.Str("scopeTitle") ?? "", o.Str("tracker") ?? "", question, remember,
            string.IsNullOrEmpty(reason) ? null : reason,
            string.IsNullOrEmpty(column) ? null : column,
            o.Objects("columns").Select(TrackerColumn.Parse).OfType<TrackerColumn>().ToList(),
            string.IsNullOrEmpty(suggestedColumn) ? null : suggestedColumn);
    }
}

/// <summary>Work item types as people say them.</summary>
public static class TrackerTypes
{
    public static string Key(string type)
    {
        var k = new string(type.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c != '-' && c != '_').ToArray());
        return k == "pbi" ? "productbacklogitem" : k;
    }

    /// <summary>"PBI" for a Product Backlog Item; a short lower-case name capitalised; any other as it is.</summary>
    public static string Short(string type)
    {
        if (Key(type) == "productbacklogitem") return "PBI";
        return type.Length <= 4 && type == type.ToLowerInvariant() && type.Length > 0 ? char.ToUpperInvariant(type[0]) + type[1..] : type;
    }
}

/// <summary>One rule of <c>tracker.rules</c>: when <see cref="Event"/> happens to an item (of a project, type and tag), set, ask or leave.</summary>
public sealed record TrackerRule(
    string Id, string Event, string? Scope, string? Type, string? Tag, string Action, string? State, string Sentence, double Created,
    string? Column = null)
{
    public static TrackerRule? Parse(JsonObject o) =>
        o.Text("id") is { Length: > 0 } id
            ? new(id, o.Str("event") ?? "start", Blank(o.Str("scope")), Blank(o.Str("type")), Blank(o.Str("tag")), o.Str("action") ?? "ask",
                Blank(o.Str("state")), o.Str("sentence") ?? "", o.Double("created") ?? 0, Blank(o.Str("column")))
            : null;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

public sealed record TrackerEventInfo(string Id, string Title);

public sealed record TrackerType(string Name, IReadOnlyList<TrackerState> States, IReadOnlyList<TrackerColumn>? Columns = null)
{
    /// <summary>Its board's columns in order, each with the state it keeps the type in; empty when the board isn't known.</summary>
    public IReadOnlyList<TrackerColumn> BoardColumns => Columns ?? [];
}

/// <summary>A project with a tracker, and the work item types and states known so far.</summary>
public sealed record TrackerProject(string Scope, string Title, string Tracker, IReadOnlyList<TrackerType> Types);

/// <summary><c>tracker.rules</c>'s data.</summary>
public sealed record TrackerRuleSet(IReadOnlyList<TrackerRule> Rules, IReadOnlyList<TrackerEventInfo> Events, IReadOnlyList<TrackerProject> Projects)
{
    public static readonly IReadOnlyList<TrackerEventInfo> StandardEvents =
        [new("start", "Work starts"), new("pr", "A pull request is made"), new("merged", "It is merged")];

    public static TrackerRuleSet Parse(JsonObject o)
    {
        var events = o.Objects("events").Select(e => e.Str("id") is { Length: > 0 } id ? new TrackerEventInfo(id, e.Str("title") ?? id) : null)
            .OfType<TrackerEventInfo>().ToList();
        return new(
            o.Objects("rules").Select(TrackerRule.Parse).OfType<TrackerRule>().ToList(),
            events.Count > 0 ? events : StandardEvents,
            o.Objects("projects").Select(p => new TrackerProject(p.Str("scope") ?? "", p.Str("title") ?? p.Str("scope") ?? "", p.Str("tracker") ?? "",
                p.Objects("types").Select(t => new TrackerType(t.Str("name") ?? "", t.Objects("states").Select(TrackerState.Parse).OfType<TrackerState>().ToList(),
                        t.Objects("columns").Select(TrackerColumn.Parse).OfType<TrackerColumn>().ToList()))
                    .Where(t => t.Name.Length > 0).ToList()))
                .Where(p => p.Scope.Length > 0).ToList());
    }
}

/// <summary>What "Always Allow" adds: Claude Code permission patterns such as <c>Bash(git:*)</c>.</summary>
public static class AllowedTools
{
    /// <summary><c>Bash(git:*)</c> → "git commands"; <c>Bash</c> with nothing → "shell commands"; any other tool as it is.</summary>
    public static string Label(string pattern)
    {
        if (!pattern.StartsWith("Bash(", StringComparison.Ordinal) || !pattern.EndsWith(')')) return pattern;
        var cmd = pattern[5..^1].Replace(":*", "");
        return cmd.Length == 0 ? "shell commands" : $"{cmd} commands";
    }
}
