using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Config;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Editors;

/// <summary>
/// Projects, their locations (folders on this PC) and scopes (<c>projects.config.get/save</c>). The engine runs on
/// this PC, so folders are picked with the Windows folder picker. Deleting scopes is asked first.
/// </summary>
public sealed partial class ProjectsEditorViewModel : PageViewModel
{
    private ProjectsConfig? _config;
    private readonly string? _openProject;

    private bool _startNew;
    private bool _addScope;

    public ProjectsEditorViewModel(AppServices services, string? projectId = null, bool startNew = false, bool addScope = false) : base(services, "Projects")
    {
        _openProject = projectId;
        _startNew = startNew;
        _addScope = addScope;
        On("projects.changed", ev => { if (!IsDirty) _ = LoadAsync(); });
    }

    public ObservableCollection<ProjectInfo> Projects { get; } = [];
    public ObservableCollection<string> Problems { get; } = [];
    public ObservableCollection<OptionChip> PathChips { get; } = [];
    public ObservableCollection<OptionChip> IncludeChips { get; } = [];
    public ObservableCollection<OptionChip> RelatedChips { get; } = [];

    [ObservableProperty] private ProjectInfo? _selected;
    [ObservableProperty] private ProjectDraft? _draft;
    [ObservableProperty] private string? _selectedScopeKey;
    [ObservableProperty] private bool _isDirty;

    public IReadOnlyList<ScopeRef> AllScopes => _config?.AllScopes ?? [];
    public ProjectScope? SelectedScope => SelectedScopeKey is null ? null : Draft?.Scope(SelectedScopeKey);
    public bool CanSave => Draft is not null && IsDirty && Problems.Count == 0;
    public override bool IsEmpty => Projects.Count == 0 && Draft is null;
    public override string EmptyText => "No projects yet. Add one with the folders its code is in.";

    protected override async Task LoadCoreAsync()
    {
        _config = await Api.ProjectsConfigAsync();
        Replace(Projects, _config.Projects);
        var keep = Draft?.Id ?? _openProject ?? _config.Projects.FirstOrDefault(p => p.Scopes.Any(s => s.Id == _config.Current))?.Id;
        Selected = Projects.FirstOrDefault(p => p.Id == keep) ?? Projects.FirstOrDefault();
        OnPropertyChanged(nameof(AllScopes));
        if (_startNew)
        {
            _startNew = false;
            NewProject();
        }
        else if (_addScope)
        {
            _addScope = false;
            AddScope();
        }
    }

    partial void OnSelectedChanged(ProjectInfo? value)
    {
        if (value is null) return;
        Set(ProjectDraft.From(value), dirty: false);
        SelectedScopeKey = Draft?.WideScope?.Key ?? Draft?.ScopeList.FirstOrDefault()?.Key;
    }

    partial void OnSelectedScopeKeyChanged(string? value)
    {
        OnPropertyChanged(nameof(SelectedScope));
        RefreshChips();
    }

    /// <summary>The selected scope's locations, included scopes and related scopes, as toggles.</summary>
    private void RefreshChips()
    {
        var scope = SelectedScope;
        if (Draft is null || scope is null)
        {
            PathChips.Clear();
            IncludeChips.Clear();
            RelatedChips.Clear();
            return;
        }
        Replace(PathChips, Draft.LocationList.Select(l => new OptionChip("path:" + l.Path, l.Name, l.Path, scope.PathList.Contains(l.Path), !scope.Wide)));
        Replace(IncludeChips, Draft.Includable(scope.Key).Select(s => new OptionChip("include:" + s.Id, s.Title, "", scope.IncludeList.Contains(s.Id!), !scope.Wide)));
        Replace(RelatedChips, Draft.Readable(scope.Key, AllScopes).Select(r => new OptionChip("related:" + r.Id, $"{r.ProjectTitle} · {r.Title}", "", scope.RelatedList.Contains(r.Id), true)));
    }

    [RelayCommand]
    private void ToggleChip(OptionChip chip)
    {
        var colon = chip.Id.IndexOf(':');
        var (kind, value) = (chip.Id[..colon], chip.Id[(colon + 1)..]);
        switch (kind)
        {
            case "path": TogglePath(value); break;
            case "include": ToggleInclude(value); break;
            case "related": ToggleRelated(value); break;
        }
    }

    private void Set(ProjectDraft d, bool dirty = true)
    {
        Draft = d;
        IsDirty = dirty;
        Replace(Problems, d.Problems());
        OnPropertyChanged(nameof(SelectedScope));
        OnPropertyChanged(nameof(CanSave));
        RefreshChips();
    }

    private void Change(Func<ProjectDraft, ProjectDraft> f)
    {
        if (Draft is not null) Set(f(Draft));
    }

    [RelayCommand]
    private void NewProject()
    {
        Selected = null;
        Set(ProjectDraft.New().AddScope("Overview"));
        SelectedScopeKey = Draft!.ScopeList[0].Key;
    }

    public void Rename(string title) => Change(d => d.WithTitle(title));
    public void SetNewId(string id) => Change(d => d.WithNewId(id));
    public void RenameLocation(string path, string name) => Change(d => d.RenameLocation(path, name));
    public void RenameScope(string key, string title) => Change(d => d.RenameScope(key, title));

    [RelayCommand]
    private async Task AddLocationAsync()
    {
        var path = await Services.Dialogs.PickFolderAsync("Choose a folder the project's code is in");
        if (!string.IsNullOrWhiteSpace(path)) Change(d => d.AddLocation(HomeRelative(path, _config?.Home)));
    }

    /// <summary>The engine stores paths under the home folder with <c>~</c>.</summary>
    public static string HomeRelative(string path, string? home)
    {
        if (string.IsNullOrEmpty(home) || home == "~") home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) return path;
        var h = home.TrimEnd('/', '\\');
        if (path.Equals(h, StringComparison.OrdinalIgnoreCase)) return "~";
        foreach (var sep in new[] { '\\', '/' })
            if (path.StartsWith(h + sep, StringComparison.OrdinalIgnoreCase)) return "~" + path[h.Length..].Replace('\\', '/');
        return path;
    }

    [RelayCommand] private void RemoveLocation(ProjectLocation l) => Change(d => d.RemoveLocation(l.Path));

    [RelayCommand]
    private void AddScope()
    {
        Change(d => d.AddScope(""));
        SelectedScopeKey = Draft?.ScopeList.LastOrDefault()?.Key;
    }

    [RelayCommand] private void RemoveScope(ProjectScope s) => Change(d => d.RemoveScope(s.Key));
    [RelayCommand] private void MakeWide(ProjectScope s) => Change(d => d.SetWide(s.Key));
    [RelayCommand] private void TogglePath(string path) { if (SelectedScopeKey is { } k) Change(d => d.TogglePath(k, path)); }
    [RelayCommand] private void ToggleInclude(string id) { if (SelectedScopeKey is { } k) Change(d => d.ToggleInclude(k, id)); }
    [RelayCommand] private void ToggleRelated(string id) { if (SelectedScopeKey is { } k) Change(d => d.ToggleRelated(k, id)); }

    [RelayCommand]
    private void Revert()
    {
        if (Selected is not null) Set(ProjectDraft.From(Selected), dirty: false);
        else if (Draft?.IsNew == true) { Draft = null; IsDirty = false; }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Draft is null) return;
        if (Problems.Count > 0)
        {
            Services.Notices.Show(string.Join(" ", Problems), NoticeKind.Problem);
            return;
        }
        var removed = Draft.RemovedScopes(Selected);
        if (removed.Count > 0)
        {
            var names = string.Join(", ", removed.Select(s => s.Title));
            var question = $"Delete {names}? {(removed.Count == 1 ? "Its" : "Their")} entries move to {Draft.WideScope?.Title ?? "the project-wide scope"}.";
            if (!await Services.Dialogs.ConfirmAsync(question, "Delete")) return;
        }
        try
        {
            var r = await Api.SaveProjectAsync(Draft);
            var id = r.Text("id");
            IsDirty = false;
            Services.Notices.Show("Saved.", NoticeKind.Success);
            await LoadAsync();
            Selected = Projects.FirstOrDefault(p => p.Id == id) ?? Selected;
        }
        catch (RemoteException e) when (e.Code == ErrorCodes.BadParams)
        {
            Services.Notices.Show(e.Message, NoticeKind.Problem);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private Task MakeCurrentAsync(ProjectScope s) => s.Id is null ? Task.CompletedTask : RunActionAsync("project.select", Wire.Of(("scope", s.Id)), reload: false);
}
