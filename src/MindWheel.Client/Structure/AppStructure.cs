using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Structure;

public enum Mode { Plan, Build }

public static class Modes
{
    public static string Wire(this Mode m) => m == Mode.Build ? "build" : "plan";
    public static Mode Parse(string? s) => s == "build" ? Mode.Build : Mode.Plan;
}

/// <summary>One sidebar row (<c>app.structure</c>). <see cref="Count"/> is shown quietly, <see cref="NeedsYou"/> as a badge.</summary>
public sealed record NavSection(string Id, string Title, string Icon = "", int? Count = null, int NeedsYou = 0, string? Group = null)
{
    /// <summary>For <c>scope:&lt;id&gt;</c> rows of Build: the scope, "" for sessions with no scope.</summary>
    public string? ScopeId => Id.StartsWith("scope:", StringComparison.Ordinal) ? Id["scope:".Length..] : null;

    public static NavSection? Parse(JsonObject o)
    {
        var id = o.Str("id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        var count = o.Int("count");
        var needs = o.Bool("needsYou") is { } b ? (b ? Math.Max(count ?? 1, 1) : 0) : o.Int("needsYou") ?? 0;
        return new NavSection(id, o.Str("title") ?? DefaultTitle(id), o.Str("icon") ?? "", count, needs, o.Str("group"));
    }

    public static string DefaultTitle(string id) => id switch
    {
        "today" => "Today",
        "pullRequests" => "Pull Requests",
        "followups" => "Follow-ups",
        "overview" => "Overview",
        "myWork" => "My Work",
        "factories" => "Software Factories",
        "testing" => "Testing",
        "project" => "Project",
        "archived" => "Archived",
        _ => id.Length == 0 ? id : char.ToUpperInvariant(id[0]) + id[1..],
    };
}

public sealed record ModeStructure(Mode Mode, string Title, IReadOnlyList<NavSection> Sections);

/// <summary>What <c>app.structure</c> says the sidebars hold, per mode, in the user's order.</summary>
public sealed record AppStructure(IReadOnlyList<ModeStructure> Modes)
{
    public IReadOnlyList<NavSection> Sections(Mode m) => Modes.FirstOrDefault(x => x.Mode == m)?.Sections ?? [];

    public int NeedsYou(Mode m) => Sections(m).Sum(s => s.NeedsYou);

    /// <summary>The sidebar as headed groups: rows without a group first, then each group in order of first appearance.</summary>
    public IReadOnlyList<(string? Group, IReadOnlyList<NavSection> Rows)> Grouped(Mode m)
    {
        var result = new List<(string?, IReadOnlyList<NavSection>)>();
        foreach (var s in Sections(m))
        {
            if (result.Count > 0 && result[^1].Item1 == s.Group)
                result[^1] = (s.Group, [.. result[^1].Item2, s]);
            else
                result.Add((s.Group, [s]));
        }
        return result;
    }

    /// <summary>The engine's structure, a mode it left out or left empty taking the built-in one.</summary>
    public AppStructure WithDefaults(IReadOnlyCollection<string>? kbSections = null)
    {
        var fallback = Default(kbSections);
        return new AppStructure([.. new[] { Mode.Plan, Mode.Build }.Select(m =>
        {
            var given = Modes.FirstOrDefault(x => x.Mode == m && x.Sections.Count > 0) ?? fallback.Modes.First(x => x.Mode == m);
            return given with { Sections = given.Sections.DistinctBy(s => s.Id).ToList() };
        })]);
    }

    public static AppStructure? Parse(JsonObject o)
    {
        var modes = o.Objects("modes").Select(m =>
        {
            var id = m.Str("id");
            if (id is not ("plan" or "build")) return null;
            var mode = Structure.Modes.Parse(id);
            return new ModeStructure(mode, m.Str("title") ?? (mode == Mode.Plan ? "Plan" : "Build"), m.Objects("sections").Select(NavSection.Parse).OfType<NavSection>().ToList());
        }).OfType<ModeStructure>().DistinctBy(m => m.Mode).ToList();
        return modes.Count == 0 ? null : new AppStructure(modes);
    }

    public static readonly IReadOnlyList<string> PlanDefault =
    [
        "today", "reminders", "goals", "project", "sessions", "inbox", "decisions", "meetings", "discussions", "ideas", "research",
        "facts", "followups", "references", "backlog", "pullRequests", "architecture",
    ];

    public static readonly IReadOnlyList<string> BuildDefault = ["overview", "factories", "testing"];

    private static readonly HashSet<string> NotKb = ["today", "reminders", "goals", "project", "sessions", "pullRequests", "backlog", "overview", "factories", "testing"];
    private static readonly HashSet<string> Planning = ["inbox", "decisions", "meetings", "discussions", "ideas", "research", "facts", "followups", "references"];
    private static readonly HashSet<string> Work = ["backlog", "pullRequests", "architecture"];

    /// <summary>The sidebars for an engine that doesn't send <c>app.structure</c>.</summary>
    public static AppStructure Default(IReadOnlyCollection<string>? kbSections = null)
    {
        var kb = kbSections ?? [];
        var plan = PlanDefault.Where(id => NotKb.Contains(id) || kb.Count == 0 || kb.Contains(id))
            .Select(id => new NavSection(id, NavSection.DefaultTitle(id), Group: Planning.Contains(id) ? "Planning" : Work.Contains(id) ? "Work" : null)).ToList();
        var build = BuildDefault.Select(id => new NavSection(id, NavSection.DefaultTitle(id))).Append(new NavSection("scope:", "No project", "folder", Group: "Sessions")).ToList();
        return new AppStructure([new ModeStructure(Mode.Plan, "Plan", plan), new ModeStructure(Mode.Build, "Build", build)]);
    }
}
