using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

/// <summary><c>skills.list</c>: what to type (<see cref="Command"/>), where it comes from, and whether it is the user's own.</summary>
public sealed record SkillInfo(string Name, string Command, string Description, string Source, string? Plugin, string? Location, string? Scope, bool Editable)
{
    public static SkillInfo Parse(JsonObject o) => new(o.Str("name") ?? "", o.Str("command") ?? "/" + (o.Str("name") ?? ""), o.Str("description") ?? "",
        o.Str("source") ?? "plugin", o.Str("plugin"), o.Str("location"), o.Str("scope"), o.Bool("editable") == true);

    private int SourceOrder => Source switch { "project" => 0, "user" => 1, "plugin" => 2, _ => 3 };

    /// <summary>KBCore's SkillCatalog.matches: exact name, then prefix, then the command, then the description; project skills first.</summary>
    public static IReadOnlyList<SkillInfo> Matches(IEnumerable<SkillInfo> skills, string query)
    {
        var q = query.Trim().ToLowerInvariant();
        int? Rank(SkillInfo s)
        {
            var full = s.Command.TrimStart('/').ToLowerInvariant();
            var name = s.Name.ToLowerInvariant();
            if (q.Length == 0 || name == q || full == q) return 0;
            if (name.StartsWith(q, StringComparison.Ordinal) || full.StartsWith(q, StringComparison.Ordinal)) return 1;
            if (full.Contains(q, StringComparison.Ordinal)) return 2;
            if (s.Description.Contains(q, StringComparison.OrdinalIgnoreCase)) return 3;
            return null;
        }
        return skills.Select(s => (s, r: Rank(s))).Where(x => x.r is not null)
            .OrderBy(x => x.r).ThenBy(x => x.s.SourceOrder).ThenBy(x => x.s.Command, StringComparer.Ordinal).Select(x => x.s).ToList();
    }

    /// <summary>A folder name for a new skill: lowercase words joined by dashes, at most 64 characters.</summary>
    public static string SafeName(string raw)
    {
        var chars = raw.Trim().ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray();
        var s = string.Join("-", new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 64 ? s[..64].TrimEnd('-') : s;
    }
}

public sealed record PluginInfo(string Id, string Name, string Marketplace, string Version, string Scope, bool Enabled, string? Description, int? Installs)
{
    public static PluginInfo Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("name") ?? o.Text("id") ?? "", o.Str("marketplace") ?? "", o.Str("version") ?? "",
        o.Str("scope") ?? "", o.Bool("enabled") == true, o.Str("description"), o.Int("installs"));

    public string Caption => Installs is { } n ? $"{Marketplace} · {n} installs" : string.Join(" · ", new[] { Marketplace, Version }.Where(x => x.Length > 0)) + (Scope == "project" ? " · only in one project" : "");
}

public sealed record McpServer(string Name, string Target, string Status, string Origin, bool Removable)
{
    public static McpServer Parse(JsonObject o) => new(o.Str("name") ?? "", o.Str("target") ?? "", o.Str("status") ?? "unknown", o.Str("origin") ?? "user", o.Bool("removable") == true);

    public bool Connected => Status == "connected";
    public string Caption => Origin switch { "claude.ai" => "Connector on your account", "plugin" => "From a plugin", _ => Target };
}

/// <summary>Text of a message from someone else, for a folded bubble (KBCore's CrewMessage.preview).</summary>
public static class CrewMessage
{
    public static string Preview(string text, int limit = 140)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(text, @"[*_`#>]+", "");
        t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
        return t.Length > limit ? t[..(limit - 1)].Trim() + "…" : t;
    }

    public static string KindTitle(ChatSender from, bool spoken) => from.Kind switch
    {
        "voice" => spoken ? "Voice, out loud" : "Voice, for you",
        _ => "From " + from.Name,
    };

    /// <summary>Where the user wrote a message of theirs elsewhere: a terminal, or a window for Claude desktop.</summary>
    public static string OutsideGlyph(string name) => name.Contains("terminal", StringComparison.OrdinalIgnoreCase) ? "" : "";

    /// <summary>A Segoe Fluent glyph per sender kind.</summary>
    public static string Glyph(string kind) => kind switch
    {
        "session" => "", "overview" => "", "app" => "", "factory" => "",
        "voice" => "", "cli" => "", "person" => "", "outside" => "", _ => "",
    };
}
