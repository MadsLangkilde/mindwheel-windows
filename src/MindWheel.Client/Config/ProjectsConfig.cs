using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Config;

public sealed record ProjectLocation(string Name, string Path, bool Exists = true, bool Repository = false)
{
    public static ProjectLocation? Parse(JsonObject o)
    {
        var path = o.Text("path");
        if (string.IsNullOrWhiteSpace(path)) return null;
        return new ProjectLocation(o.Str("name") ?? LastSegment(path), path, o.Bool("exists") ?? true, o.Bool("repository") == true);
    }

    public static string LastSegment(string path)
    {
        var trimmed = path.TrimEnd('/', '\\');
        var i = trimmed.LastIndexOfAny(['/', '\\']);
        var last = i >= 0 ? trimmed[(i + 1)..] : trimmed;
        return string.IsNullOrWhiteSpace(last) ? path : last;
    }
}

/// <summary>A scope in the editor. <see cref="Key"/> tells scopes apart before they have an id.</summary>
public sealed record ProjectScope(
    string Key, string? Id, string Title, bool Wide = false,
    IReadOnlyList<string>? Paths = null, IReadOnlyList<string>? Remotes = null, IReadOnlyList<string>? Includes = null,
    IReadOnlyList<string>? Related = null, int? Entries = null)
{
    public IReadOnlyList<string> PathList => Paths ?? [];
    public IReadOnlyList<string> RemoteList => Remotes ?? [];
    public IReadOnlyList<string> IncludeList => Includes ?? [];
    public IReadOnlyList<string> RelatedList => Related ?? [];

    public static ProjectScope? Parse(JsonObject o)
    {
        var id = o.Text("id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        return new ProjectScope("id:" + id, id, o.Str("title") ?? id, o.Bool("wide") == true, o.Strings("paths"), o.Strings("remotes"),
            o.Strings("includes"), o.Strings("related"), o.Int("entries"));
    }
}

public sealed record ProjectInfo(string Id, string Title, IReadOnlyList<ProjectLocation> Locations, IReadOnlyList<ProjectScope> Scopes)
{
    public ProjectScope? WideScope => Scopes.FirstOrDefault(s => s.Wide);

    public static ProjectInfo? Parse(JsonObject o)
    {
        var id = o.Text("id");
        if (string.IsNullOrWhiteSpace(id)) return null;
        return new ProjectInfo(id, o.Str("title") ?? id, o.Objects("locations").Select(ProjectLocation.Parse).OfType<ProjectLocation>().ToList(),
            o.Objects("scopes").Select(ProjectScope.Parse).OfType<ProjectScope>().ToList());
    }
}

public sealed record ScopeRef(string Id, string Title, string Project, string ProjectTitle);

/// <summary>What <c>projects.config.get</c> answers.</summary>
public sealed record ProjectsConfig(string? Current, string? Home, IReadOnlyList<ProjectInfo> Projects)
{
    public ProjectInfo? Project(string? id) => Projects.FirstOrDefault(p => p.Id == id);

    public IReadOnlyList<ScopeRef> AllScopes =>
        Projects.SelectMany(p => p.Scopes.Where(s => s.Id is not null).Select(s => new ScopeRef(s.Id!, s.Title, p.Id, p.Title))).ToList();

    public static ProjectsConfig Parse(JsonObject o) =>
        new(string.IsNullOrWhiteSpace(o.Text("current")) ? null : o.Text("current"), o.Str("home"),
            o.Objects("projects").Select(ProjectInfo.Parse).OfType<ProjectInfo>().ToList());
}

/// <summary>
/// A project being made or changed. Every edit returns a new draft; <see cref="Problems"/> are what the shell can see
/// before asking the engine, and <see cref="ForSave"/> is the <c>projects.config.save</c> request.
/// </summary>
public sealed record ProjectDraft(
    string? Id, string Title, string NewId = "", IReadOnlyList<ProjectLocation>? Locations = null, IReadOnlyList<ProjectScope>? Scopes = null, int NextKey = 1)
{
    public IReadOnlyList<ProjectLocation> LocationList => Locations ?? [];
    public IReadOnlyList<ProjectScope> ScopeList => Scopes ?? [];
    public bool IsNew => Id is null;
    public ProjectScope? WideScope => ScopeList.FirstOrDefault(s => s.Wide);
    public ProjectScope? Scope(string key) => ScopeList.FirstOrDefault(s => s.Key == key);

    public static ProjectDraft From(ProjectInfo p) => new(p.Id, p.Title, "", p.Locations, p.Scopes);
    public static ProjectDraft New() => new(null, "");

    public ProjectDraft WithTitle(string t) => this with { Title = t };
    public ProjectDraft WithNewId(string t) => this with { NewId = t };

    public ProjectDraft AddLocation(string path, string? name = null, bool repository = false) =>
        LocationList.Any(l => l.Path == path) ? this : this with { Locations = [.. LocationList, new ProjectLocation(name ?? ProjectLocation.LastSegment(path), path, true, repository)] };

    public ProjectDraft RenameLocation(string path, string name) =>
        this with { Locations = LocationList.Select(l => l.Path == path ? l with { Name = name } : l).ToList() };

    public ProjectDraft RemoveLocation(string path) => this with
    {
        Locations = LocationList.Where(l => l.Path != path).ToList(),
        Scopes = ScopeList.Select(s => s with { Paths = s.PathList.Where(p => p != path).ToList() }).ToList(),
    };

    /// <summary>A new scope; the first scope of a project is the project-wide one.</summary>
    public ProjectDraft AddScope(string title = "") =>
        this with { Scopes = [.. ScopeList, new ProjectScope($"new:{NextKey}", null, title, ScopeList.Count == 0)], NextKey = NextKey + 1 };

    private ProjectDraft Change(string key, Func<ProjectScope, ProjectScope> f) => this with { Scopes = ScopeList.Select(s => s.Key == key ? f(s) : s).ToList() };

    public ProjectDraft RenameScope(string key, string title) => Change(key, s => s with { Title = title });

    public bool CanRemove(string key) => Scope(key)?.Wide != true || ScopeList.Count == 1;

    public ProjectDraft RemoveScope(string key)
    {
        var gone = Scope(key);
        if (gone is null || !CanRemove(key)) return this;
        return this with
        {
            Scopes = ScopeList.Where(s => s.Key != key).Select(s => gone.Id is null ? s : s with
            {
                Includes = s.IncludeList.Where(i => i != gone.Id).ToList(),
                Related = s.RelatedList.Where(i => i != gone.Id).ToList(),
            }).ToList(),
        };
    }

    /// <summary>Makes <paramref name="key"/> the one project-wide scope; it shows everything, so it includes nothing.</summary>
    public ProjectDraft SetWide(string key) =>
        this with { Scopes = ScopeList.Select(s => s.Key == key ? s with { Wide = true, Includes = [] } : s with { Wide = false }).ToList() };

    public ProjectDraft TogglePath(string key, string path) => Change(key, s => s with { Paths = Toggled(s.PathList, path) });
    public ProjectDraft ToggleInclude(string key, string other) => Change(key, s => s with { Includes = Toggled(s.IncludeList, other) });
    public ProjectDraft ToggleRelated(string key, string other) => Change(key, s => s with { Related = Toggled(s.RelatedList, other) });

    public IReadOnlyList<ProjectScope> Includable(string key) => ScopeList.Where(s => s.Key != key && s.Id is not null && !s.Wide).ToList();

    public IReadOnlyList<ScopeRef> Readable(string key, IReadOnlyList<ScopeRef> all)
    {
        var self = Scope(key)?.Id;
        var here = ScopeList.Where(s => s.Id is not null).Select(s => new ScopeRef(s.Id!, s.Title, Id ?? "", Title)).ToList();
        return here.Concat(all.Where(r => here.All(h => h.Id != r.Id))).Where(r => r.Id != self).ToList();
    }

    /// <summary>Saved scopes of <paramref name="original"/> that saving deletes (their entries move to the project-wide scope). Ask first.</summary>
    public IReadOnlyList<ProjectScope> RemovedScopes(ProjectInfo? original)
    {
        var kept = ScopeList.Select(s => s.Id).OfType<string>().ToHashSet();
        return (original?.Scopes ?? []).Where(s => s.Id is not null && !kept.Contains(s.Id)).ToList();
    }

    public IReadOnlyList<string> Problems()
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(Title)) list.Add("Give the project a title.");
        if (IsNew && NewId.Trim().Length > 0 && NewId.Trim().Any(c => char.IsWhiteSpace(c) || c is '/' or '\\')) list.Add("The id can't have spaces or slashes.");
        if (LocationList.Count == 0) list.Add("Add at least one location: a folder the project's code is in.");
        if (LocationList.Any(l => string.IsNullOrWhiteSpace(l.Name))) list.Add("Every location needs a name.");
        foreach (var d in Duplicates(LocationList.Select(l => l.Name))) list.Add($"Two locations are called “{d}”.");
        if (ScopeList.Any(s => string.IsNullOrWhiteSpace(s.Title))) list.Add("Every scope needs a title.");
        foreach (var d in Duplicates(ScopeList.Select(s => s.Title))) list.Add($"Two scopes are called “{d}”.");
        return list;
    }

    public JsonObject ForSave() => Wire.Of(
        ("id", Id ?? ""),
        ("project", Wire.Of(
            ("title", Title.Trim()),
            ("newId", IsNew && NewId.Trim().Length > 0 ? NewId.Trim() : null),
            ("locations", LocationList.Select(l => Wire.Of(("name", l.Name.Trim()), ("path", l.Path))).ToList()),
            ("scopes", ScopeList.Select(s => Wire.Of(
                ("id", s.Id), ("title", s.Title.Trim()), ("wide", s.Wide),
                ("paths", s.PathList.Where(p => LocationList.Any(l => l.Path == p)).ToList()),
                ("remotes", s.RemoteList), ("includes", s.IncludeList), ("related", s.RelatedList))).ToList()))));

    private static List<string> Toggled(IReadOnlyList<string> list, string v) => list.Contains(v) ? list.Where(x => x != v).ToList() : [.. list, v];

    private static IEnumerable<string> Duplicates(IEnumerable<string> names) =>
        names.Select(n => n.Trim()).Where(n => n.Length > 0).GroupBy(n => n.ToLowerInvariant()).Where(g => g.Count() > 1).Select(g => g.First());
}

/// <summary>What <c>folders.list</c> answers.</summary>
public sealed record FolderListing(string Path, string? Parent, IReadOnlyList<FolderListing.Folder> Folders)
{
    public sealed record Folder(string Name, string Path, bool Repository);

    public static FolderListing Parse(JsonObject o) => new(o.Text("path") ?? "~", string.IsNullOrWhiteSpace(o.Text("parent")) ? null : o.Text("parent"),
        o.Objects("folders").Select(f => f.Text("path") is { Length: > 0 } p ? new Folder(f.Str("name") ?? ProjectLocation.LastSegment(p), p, f.Bool("repository") == true) : null)
            .OfType<Folder>().ToList());
}
