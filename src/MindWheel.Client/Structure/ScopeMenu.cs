using MindWheel.Client.Config;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Structure;

public enum ScopeMenuKind { Header, Scope, Separator, Command }

/// <summary>An entry of the toolbar's project picker.</summary>
public sealed record ScopeMenuItem(ScopeMenuKind Kind, string Title, string? Scope = null, string? Command = null, string? Project = null);

/// <summary>
/// The toolbar's project picker (the Mac's ScopeChoices): per project, its project-wide scope ("All"), its scopes,
/// then the scopes that combine others, "Title (A, B)"; then New Project…, New Scope…, the current project's settings
/// and Edit Projects and Scopes….
/// </summary>
public static class ScopeMenu
{
    public static IReadOnlyList<ScopeMenuItem> Build(IReadOnlyList<Scope> scopes, ProjectsConfig? config, string? current)
    {
        var items = new List<ScopeMenuItem>();
        var groups = Scopes.Grouped(scopes);
        foreach (var g in groups)
        {
            if (items.Count > 0) items.Add(new ScopeMenuItem(ScopeMenuKind.Separator, ""));
            if (g.Title is { } title) items.Add(new ScopeMenuItem(ScopeMenuKind.Header, groups.Count == 1 && g.Project is null ? "Projects" : title, Project: g.Project));
            var project = config?.Project(g.Project);
            foreach (var s in g.Scopes.Where(s => s.Wide))
                items.Add(new ScopeMenuItem(ScopeMenuKind.Scope, "All", s.Id, Project: g.Project));
            var plain = g.Scopes.Where(s => !s.Wide && !Combines(project, s.Id)).ToList();
            var combined = g.Scopes.Where(s => !s.Wide && Combines(project, s.Id)).ToList();
            items.AddRange(plain.Select(s => new ScopeMenuItem(ScopeMenuKind.Scope, s.Title, s.Id, Project: g.Project)));
            items.AddRange(combined.Select(s => new ScopeMenuItem(ScopeMenuKind.Scope, CombinedTitle(project!, s), s.Id, Project: g.Project)));
        }
        if (items.Count > 0) items.Add(new ScopeMenuItem(ScopeMenuKind.Separator, ""));
        items.Add(new ScopeMenuItem(ScopeMenuKind.Command, "New Project…", Command: "newProject"));
        var currentProject = scopes.FirstOrDefault(s => s.Id == current)?.Project;
        if (currentProject is not null)
        {
            items.Add(new ScopeMenuItem(ScopeMenuKind.Command, "New Scope…", Command: "newScope", Project: currentProject));
            var title = config?.Project(currentProject)?.Title ?? groups.FirstOrDefault(g => g.Project == currentProject)?.Title ?? currentProject;
            items.Add(new ScopeMenuItem(ScopeMenuKind.Command, $"{title} Settings…", Command: "projectSettings", Project: currentProject));
        }
        items.Add(new ScopeMenuItem(ScopeMenuKind.Command, "Edit Projects and Scopes…", Command: "editProjects"));
        return items;
    }

    /// <summary>A scope that combines others: not project-wide, and it includes scopes.</summary>
    public static bool Combines(ProjectInfo? project, string scope) =>
        project?.Scopes.FirstOrDefault(s => s.Id == scope) is { Wide: false } s && s.IncludeList.Count > 0;

    public static string CombinedTitle(ProjectInfo project, Scope scope)
    {
        var s = project.Scopes.First(x => x.Id == scope.Id);
        var names = s.IncludeList.Select(id => project.Scopes.FirstOrDefault(x => x.Id == id)?.Title ?? id);
        return $"{scope.Title} ({string.Join(", ", names)})";
    }
}
