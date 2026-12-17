using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

// Work items on the board (remote-api.md "Work items on the board"): a session's trackerAsk, and tracker.rules.

/// <summary>A state of a work item type, in workflow order, with its category (Proposed, InProgress, Resolved, Completed, Removed).</summary>
public sealed record TrackerState(string Name, string Category)
{
    public static TrackerState? Parse(JsonObject o) => o.Str("name") is { Length: > 0 } n ? new(n, o.Str("category") ?? "") : null;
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
    string Question, IReadOnlyList<TrackerRemember> Remember, string? Reason)
{
    /// <summary>"Another state…": every state but the current one and Removed.</summary>
    public IReadOnlyList<string> OtherStates => States
        .Where(s => !string.Equals(s.Name, Current, StringComparison.OrdinalIgnoreCase) && s.Name != "Removed" && s.Category != "Removed")
        .Select(s => s.Name).ToList();

    /// <summary>Its states aren't known (the tracker is reached only through Claude): a text field instead of the list.</summary>
    public bool TypesState => States.Count == 0;

    /// <summary>The same ask: a later event or another item replaces it.</summary>
    public string Key => $"{WorkItem}:{Event}:{Question}";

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
        return new TrackerAsk(id, o.Str("title") ?? "", o.Str("type") ?? "", o.Str("event") ?? "", o.Str("current") ?? "",
            string.IsNullOrEmpty(suggested) ? null : suggested,
            o.Objects("states").Select(TrackerState.Parse).OfType<TrackerState>().ToList(), tags,
            o.Str("scope") ?? "", o.Str("scopeTitle") ?? "", o.Str("tracker") ?? "", question, remember,
            string.IsNullOrEmpty(reason) ? null : reason);
    }
}

/// <summary>One rule of <c>tracker.rules</c>: when <see cref="Event"/> happens to an item (of a project, type and tag), set, ask or leave.</summary>
public sealed record TrackerRule(
    string Id, string Event, string? Scope, string? Type, string? Tag, string Action, string? State, string Sentence, double Created)
{
    public static TrackerRule? Parse(JsonObject o) =>
        o.Text("id") is { Length: > 0 } id
            ? new(id, o.Str("event") ?? "start", Blank(o.Str("scope")), Blank(o.Str("type")), Blank(o.Str("tag")), o.Str("action") ?? "ask",
                Blank(o.Str("state")), o.Str("sentence") ?? "", o.Double("created") ?? 0)
            : null;

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
}

public sealed record TrackerEventInfo(string Id, string Title);

public sealed record TrackerType(string Name, IReadOnlyList<TrackerState> States);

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
                p.Objects("types").Select(t => new TrackerType(t.Str("name") ?? "", t.Objects("states").Select(TrackerState.Parse).OfType<TrackerState>().ToList()))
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
