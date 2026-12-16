using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

/// <summary>
/// A Claude Code session started outside MindWheel (in a terminal, Claude desktop or another app) in a project's
/// folder (<c>outside.list</c>).
/// </summary>
public sealed record OutsideSession(string Id, string Title, string Origin, string OriginTitle, string Scope, string Cwd, double Updated, bool ActiveNow, bool Ignored)
{
    public DateTimeOffset? UpdatedAt => Updated > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(Updated * 1000)) : null;

    public static OutsideSession Parse(JsonObject o) => new(
        o.Text("id") ?? "", o.Str("title") ?? "Session", o.Str("origin") ?? "other", o.Str("originTitle") ?? "another app",
        o.Str("scope") ?? "", o.Str("cwd") ?? "", o.Double("updated") ?? 0, o.Bool("activeNow") == true, o.Bool("ignored") == true);

    public static IReadOnlyList<OutsideSession> ParseList(JsonObject data) => data.Objects("sessions").Select(Parse).ToList();
}

/// <summary>A line of an outside session's conversation (<c>outside.get</c>).</summary>
public sealed record OutsideLine(string Role, string Text, double? At)
{
    public bool IsUser => Role == "user";
    public bool IsTool => Role == "tool";

    public static OutsideLine Parse(JsonObject o) => new(o.Str("role") ?? "assistant", o.Str("text") ?? "", o.Double("at"));
}
