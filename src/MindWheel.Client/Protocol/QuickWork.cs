using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

/// <summary>
/// Quick tasks without a session (<c>work.create</c>): each becomes a work item in the project's tracker, assigned to
/// the user, optionally queued first in a factory.
/// </summary>
public static partial class QuickTitles
{
    private static readonly string[] Markers = ["- [ ] ", "- ", "* ", "• "];

    /// <summary>Each non-empty line is a task; list markers (<c>- </c>, <c>* </c>, <c>• </c>, <c>1. </c>) dropped, as the engine does.</summary>
    public static IReadOnlyList<string> Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var titles = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            foreach (var m in Markers)
            {
                if (t.StartsWith(m, StringComparison.Ordinal)) t = t[m.Length..];
            }
            t = Numbered().Replace(t, "", 1).Trim();
            if (t.Length > 0) titles.Add(t);
        }
        return titles;
    }

    [GeneratedRegex(@"^\d+[.)]\s+")]
    private static partial Regex Numbered();
}

/// <summary><c>work.create</c>'s params. <see cref="Kind"/> is <c>pbi</c> or <c>bug</c>.</summary>
public sealed record QuickWorkRequest(string? Scope, IReadOnlyList<string> Titles, string Kind = "pbi")
{
    /// <summary>Sent only with a single task.</summary>
    public string? Description { get; init; }
    /// <summary>A factory id: the tasks are queued there, first in its Up next.</summary>
    public string? Factory { get; init; }
    /// <summary>With <see cref="Factory"/>: start or resume it when it isn't taking work.</summary>
    public bool Start { get; init; }
    public string? Sprint { get; init; }

    public JsonObject ToParams() => Wire.Of(
        ("scope", Scope),
        ("titles", Titles),
        ("kind", Kind),
        ("description", Titles.Count == 1 && !string.IsNullOrWhiteSpace(Description) ? Description.Trim() : null),
        ("factory", Factory),
        ("start", Factory is not null && Start ? true : null),
        ("sprint", Sprint));
}

public sealed record CreatedTask(int? Id, string Title);
public sealed record FailedTask(string Title, string Error);

/// <summary><c>work.create</c>'s result. <see cref="Text"/> says what happened, to show as is.</summary>
public sealed record QuickWorkResult(IReadOnlyList<CreatedTask> Created, IReadOnlyList<FailedTask> Failed, string? QueuedIn, bool Started, string Text)
{
    public bool AnyCreated => Created.Count > 0;

    public static QuickWorkResult Parse(JsonObject o)
    {
        var created = o.Objects("created").Select(c => new CreatedTask(c.Int("id"), c.Str("title") ?? "")).ToList();
        var failed = o.Objects("failed").Select(f => new FailedTask(f.Str("title") ?? "", f.Str("error") ?? "")).ToList();
        var text = o.Str("text");
        if (string.IsNullOrWhiteSpace(text))
            text = created.Count > 0 ? (created.Count == 1 ? "Created 1 task." : $"Created {created.Count} tasks.")
                : failed.Count > 0 ? $"Couldn't create the tasks: {failed[0].Error}" : "Nothing was created.";
        return new(created, failed, o.Str("queuedIn"), o.Bool("started") == true, text);
    }
}

/// <summary>The <c>factory.queue</c> action: the factory takes these work items first, whatever its rules pick.</summary>
public static class FactoryQueue
{
    public const string Action = "factory.queue";

    /// <summary>Work items go as strings; <paramref name="remove"/> takes them out of the queue.</summary>
    public static JsonObject Params(string factory, IEnumerable<int> workItems, bool remove = false) =>
        Wire.Of(("factory", factory), ("work_items", workItems.Select(i => i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList()), ("remove", remove ? true : null));
}

/// <summary>
/// The <c>factory.review</c> action: the user's word on a factory's open pull request, whose card waits in Needs you
/// with <c>waits.kind: review</c> (engines with <see cref="Feature"/>).
/// </summary>
public static class FactoryReview
{
    public const string Feature = "factoryReview";
    public const string Action = "factory.review";
    public const string Approve = "approve";
    public const string Changes = "changes";
    public const string Claude = "claude";
    public const string Others = "others";

    public static JsonObject Params(string factory, int workItem, string decision, string? note = null) =>
        Wire.Of(("factory", factory), ("work_item", workItem), ("decision", decision), ("note", decision == Changes ? note?.Trim() : null));

    /// <summary>What the notice bar says the moment a review button is clicked, before the engine answers.</summary>
    public static string Pending(string decision, int workItem) => decision switch
    {
        Approve => $"Approving #{workItem}…",
        Changes => $"Sending your changes to #{workItem}…",
        Claude => $"Starting a review of #{workItem}…",
        Others => $"Leaving #{workItem} to another reviewer…",
        _ => $"Telling #{workItem}…",
    };
}
