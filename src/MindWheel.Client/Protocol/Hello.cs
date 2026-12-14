using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

/// <summary>A scope from <c>hello</c>: part of a project, or the project-wide one when <see cref="Wide"/>.</summary>
public sealed record Scope(string Id, string Title, string? Project = null, string? ProjectTitle = null, bool Wide = false)
{
    public static Scope? Parse(JsonObject o)
    {
        var id = o.Text("id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        var project = o.Text("project");
        return new Scope(id, o.Str("title") ?? id, string.IsNullOrWhiteSpace(project) ? null : project, o.Str("projectTitle"), o.Bool("wide") == true);
    }

    /// <summary>"Acme Go · Android", or the title alone when it is the project's own.</summary>
    public string Label => string.IsNullOrWhiteSpace(ProjectTitle) || ProjectTitle == Title ? Title : $"{ProjectTitle} · {Title}";
}

/// <summary>One project's scopes for the switcher, the project-wide scope first. <see cref="Title"/> is null for scopes of no project.</summary>
public sealed record ScopeGroup(string? Project, string? Title, IReadOnlyList<Scope> Scopes);

public static class Scopes
{
    public static IReadOnlyList<ScopeGroup> Grouped(IEnumerable<Scope> scopes) =>
        scopes.GroupBy(s => s.Project).Select(g =>
        {
            var list = g.ToList();
            string? title = g.Key is null
                ? null
                : list.Select(s => s.ProjectTitle).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)) ?? list.FirstOrDefault(s => s.Wide)?.Title ?? g.Key;
            return new ScopeGroup(g.Key, title, list.OrderByDescending(s => s.Wide).ToList());
        }).ToList();

    /// <summary>The scope to work in: the user's choice while the engine still has it, else the engine's current one.</summary>
    public static string? Resolve(string? chosen, string? current, IReadOnlyList<Scope>? scopes)
    {
        if (scopes is null) return chosen ?? current;
        if (chosen is not null && scopes.Any(s => s.Id == chosen)) return chosen;
        if (current is not null && (scopes.Count == 0 || scopes.Any(s => s.Id == current))) return current;
        return scopes.FirstOrDefault()?.Id ?? chosen;
    }
}

/// <summary>The answer to <c>hello</c> (and <c>state</c>), with the desktop additions of engine-host.md.</summary>
public sealed record HelloInfo(
    string Name,
    int Version,
    string Brain,
    string? Scope,
    IReadOnlyList<Scope> Scopes,
    IReadOnlyList<string> Sections,
    bool Desktop,
    IReadOnlyList<string> Services)
{
    /// <summary>What this engine can do that older ones couldn't (<c>dismissQuestion</c>, <c>queue</c>, <c>restart</c>…).</summary>
    public IReadOnlyList<string> Features { get; init; } = [];
    public InstanceRef? Instance { get; init; }
    public PersonRef? Owner { get; init; }

    public bool Has(string feature) => Features.Contains(feature);

    public static HelloInfo Parse(JsonObject o) => new(
        o.Str("name") ?? "MindWheel",
        o.Int("version") ?? 1,
        o.Str("brain") ?? "Claude",
        o.Str("scope"),
        o.Objects("scopes").Select(Protocol.Scope.Parse).OfType<Scope>().ToList(),
        o.Strings("sections"),
        o.Bool("desktop") == true,
        o.Strings("services"))
    {
        Features = o.Strings("features"),
        Instance = o.Obj("instance") is { } i && i.Text("id") is { } id ? new InstanceRef(id, i.Str("name") ?? id) : null,
        Owner = o.Obj("owner") is { } w ? new PersonRef(w.Str("name") ?? "", w.Str("email") ?? "", w.Str("words") ?? "") : null,
    };

    public JsonObject ToJson() => Wire.Of(
        ("name", Name), ("version", Version), ("brain", Brain), ("scope", Scope),
        ("scopes", Scopes.Select(s => Wire.Of(("id", s.Id), ("title", s.Title), ("project", s.Project), ("projectTitle", s.ProjectTitle), ("wide", s.Wide))).ToList()),
        ("sections", Sections), ("desktop", Desktop), ("services", Services), ("features", Features),
        ("instance", Instance is null ? null : Wire.Of(("id", Instance.Id), ("name", Instance.Name))));
}

public sealed record InstanceRef(string Id, string Name);

public sealed record PersonRef(string Name, string Email, string Words);

/// <summary><c>desktop.state</c> (the method and the event): what the window chrome needs at once.</summary>
public sealed record DesktopState(
    string Mode,
    string? Scope,
    IReadOnlyList<Scope> Scopes,
    string? Notice,
    NeedsYou NeedsYou,
    IReadOnlyList<Factory> Factories,
    string? LoadError)
{
    public static DesktopState Parse(JsonObject o) => new(
        o.Str("mode") == "build" ? "build" : "plan",
        o.Str("scope"),
        o.Objects("scopes").Select(Protocol.Scope.Parse).OfType<Scope>().ToList(),
        o.Str("notice"),
        NeedsYou.Parse(o["needsYou"]),
        o.Objects("factories").Select(Factory.Parse).ToList(),
        string.IsNullOrWhiteSpace(o.Str("loadError")) ? null : o.Str("loadError"));

    /// <summary>Factory questions waiting for the user, which count apart from <see cref="NeedsYou"/>.</summary>
    public int FactoryQuestions => Factories.Sum(f => f.Questions.Count);
}

/// <summary><c>needsYou</c> of <c>desktop.state</c> and the <c>desktop.needsYou</c> event: sessions waiting for the user.</summary>
public sealed record NeedsYou(int Count, IReadOnlyList<SessionInfo> Items)
{
    public static readonly NeedsYou None = new(0, []);

    /// <summary><c>{count, items[]}</c>; an older engine's plain number is read too.</summary>
    public static NeedsYou Parse(JsonNode? n)
    {
        if (n is JsonObject o)
        {
            var items = o.Objects("items").Select(SessionInfo.Parse).ToList();
            return new NeedsYou(o.Int("count") ?? items.Count, items);
        }
        return int.TryParse(Wire.ScalarText(n), out var v) ? new NeedsYou(v, []) : None;
    }
}
