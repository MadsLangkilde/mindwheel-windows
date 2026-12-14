using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

public sealed record UsageWindow(string Id, string Title, double? Percent, DateTimeOffset? ResetsAt, string Status)
{
    public bool Warning => Status is "allowed_warning" or "rejected";
}

public sealed record UsageLimit(string Title, string Text, DateTimeOffset? ResetsAt, DateTimeOffset? ResumeAt);

/// <summary><c>usage.get</c> / <c>usage.changed</c>: how much of the plan's limits is used, and a limit that holds.</summary>
public sealed record Usage(string Brain, bool Limited, UsageLimit? Limit, DateTimeOffset? Checked, IReadOnlyList<UsageWindow> Windows)
{
    public static readonly Usage None = new("Claude", false, null, null, []);

    /// <summary>The line across every screen while a limit holds.</summary>
    public string? Banner => Limited ? Limit?.Text is { Length: > 0 } t ? t : $"{Brain}'s usage limit is reached." : null;

    public static DateTimeOffset? Unix(JsonObject? o, string key) =>
        o.Double(key) is { } s and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000))
        : o.Str(key) is { } iso && DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;

    public static Usage Parse(JsonObject o) => new(
        o.Str("brain") ?? "Claude", o.Bool("limited") == true,
        o.Obj("limit") is { } l ? new UsageLimit(l.Str("title") ?? "", l.Str("text") ?? "", Unix(l, "resetsAt"), Unix(l, "resumeAt")) : null,
        Unix(o, "checked"),
        o.Objects("windows").Select(w => new UsageWindow(w.Str("id") ?? "", w.Str("title") ?? w.Str("id") ?? "", w.Double("percent"), Unix(w, "resetsAt"), w.Str("status") ?? "allowed")).ToList());
}

/// <summary><c>facts.pending</c>: a fact waiting for the user's yes, new or a change to one.</summary>
public sealed record PendingFact(string Id, string Title, string Scope, string Kind, string Text, string? Reason, string? Question,
    string? Updates, string? UpdatesTitle, string? ProposedBy)
{
    public bool IsChange => Kind == "change";

    public static PendingFact Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("title") ?? "", o.Str("scope") ?? "", o.Str("kind") ?? "new",
        o.Str("text") ?? "", o.Str("reason"), o.Str("question"), o.Text("updates"), o.Str("updatesTitle"), o.Str("proposedBy"));
}
