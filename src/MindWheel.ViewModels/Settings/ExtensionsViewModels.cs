using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

public enum ExtensionsTab { Skills, Plugins, Tools }

/// <summary>
/// Settings → Skills &amp; Plugins: the skills sessions can use (the user's own can be written, changed by
/// describing the change, or deleted), the plugins installed and on offer, and the tools (MCP servers) Claude reaches.
/// </summary>
public sealed partial class SkillsSettingsViewModel : PageViewModel
{
    public SkillsSettingsViewModel(AppServices services) : base(services, "Skills & Plugins") => ReloadOn("skills.changed");

    public ObservableCollection<SkillInfo> Skills { get; } = [];
    public ObservableCollection<PluginInfo> Plugins { get; } = [];
    public ObservableCollection<PluginInfo> Available { get; } = [];
    public ObservableCollection<McpServer> Servers { get; } = [];

    [ObservableProperty] private ExtensionsTab _tab = ExtensionsTab.Skills;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private string _pluginQuery = "";
    [ObservableProperty] private string? _connectorsUrl;

    // The skill editor
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private bool _isNew;
    [ObservableProperty] private string _skillName = "";
    [ObservableProperty] private string _skillLocation = "user";
    [ObservableProperty] private string _skillContent = "";
    [ObservableProperty] private string _skillDescription = "";
    [ObservableProperty] private bool _isDrafting;

    // A new tool
    [ObservableProperty] private string _toolName = "";
    [ObservableProperty] private string _toolUrl = "";
    [ObservableProperty] private string _toolTransport = "http";

    public IReadOnlyList<SkillInfo> FilteredSkills => SkillInfo.Matches(Skills, Filter);
    public override bool IsEmpty => false;
    public bool IsSkills => Tab == ExtensionsTab.Skills;
    public bool IsPlugins => Tab == ExtensionsTab.Plugins;
    public bool IsTools => Tab == ExtensionsTab.Tools;
    public string DraftTitle => IsNew ? "Write It" : "Change It";
    public string DescriptionPlaceholder => IsNew ? "What should the skill do?" : "What should change?";

    partial void OnTabChanged(ExtensionsTab value)
    {
        OnPropertyChanged(nameof(IsSkills));
        OnPropertyChanged(nameof(IsPlugins));
        OnPropertyChanged(nameof(IsTools));
        _ = LoadAsync();
    }

    partial void OnFilterChanged(string value) => OnPropertyChanged(nameof(FilteredSkills));
    partial void OnIsNewChanged(bool value)
    {
        OnPropertyChanged(nameof(DraftTitle));
        OnPropertyChanged(nameof(DescriptionPlaceholder));
    }

    protected override async Task LoadCoreAsync()
    {
        switch (Tab)
        {
            case ExtensionsTab.Skills:
                Replace(Skills, await Api.SkillsAsync(null, Scope));
                OnPropertyChanged(nameof(FilteredSkills));
                break;
            case ExtensionsTab.Plugins:
                var (installed, available) = await Api.PluginsAsync(true, PluginQuery);
                Replace(Plugins, installed);
                Replace(Available, available.Where(a => installed.All(i => i.Id != a.Id)));
                break;
            case ExtensionsTab.Tools:
                var (servers, url) = await Api.McpAsync();
                Replace(Servers, servers);
                ConnectorsUrl = url;
                break;
        }
    }

    [RelayCommand] private Task SearchPluginsAsync() => LoadAsync();

    [RelayCommand]
    private void NewSkill()
    {
        IsNew = true;
        IsEditing = true;
        SkillName = "";
        SkillLocation = "user";
        SkillContent = "";
        SkillDescription = "";
    }

    [RelayCommand]
    private async Task EditSkillAsync(SkillInfo skill)
    {
        if (!skill.Editable || skill.Location is not { } location) return;
        await Try(async () =>
        {
            SkillContent = await Api.SkillContentAsync(skill.Name, location, skill.Scope ?? Scope);
            SkillName = skill.Name;
            SkillLocation = location;
            SkillDescription = "";
            IsNew = false;
            IsEditing = true;
        });
    }

    /// <summary>Claude writes the skill from the description, or changes it as described; nothing is saved yet.</summary>
    [RelayCommand]
    private async Task DraftAsync()
    {
        if (SkillDescription.Trim().Length == 0) return;
        IsDrafting = true;
        try
        {
            var (name, content) = await Api.SkillDraftAsync(SkillDescription.Trim(), SkillName.Length > 0 ? SkillName : null, SkillLocation, Scope, IsNew ? null : SkillContent);
            if (IsNew && SkillName.Length == 0) SkillName = SkillInfo.SafeName(name);
            SkillContent = content;
            SkillDescription = "";
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
        finally
        {
            IsDrafting = false;
        }
    }

    [RelayCommand]
    private async Task SaveSkillAsync()
    {
        var name = SkillInfo.SafeName(SkillName);
        if (name.Length == 0 || SkillContent.Trim().Length == 0) return;
        if (await Try(() => Api.SkillSaveAsync(name, SkillLocation, SkillLocation == "project" ? Scope : null, SkillContent), "Saved."))
        {
            IsEditing = false;
            await LoadAsync();
        }
    }

    [RelayCommand] private void CancelSkill() => IsEditing = false;

    [RelayCommand]
    private async Task DeleteSkillAsync(SkillInfo skill)
    {
        if (!skill.Editable || skill.Location is not { } location) return;
        if (!await Services.Dialogs.ConfirmAsync($"Delete the skill “{skill.Name}”?", "Delete")) return;
        if (await Try(() => Api.SkillDeleteAsync(skill.Name, location, skill.Scope ?? Scope), "Deleted.")) await LoadAsync();
    }

    [RelayCommand]
    private async Task TogglePluginAsync(PluginInfo plugin)
    {
        if (await Try(() => Api.PluginSetAsync(plugin.Id, !plugin.Enabled))) await LoadAsync();
    }

    [RelayCommand]
    private async Task InstallPluginAsync(PluginInfo plugin)
    {
        if (await Try(() => Api.PluginInstallAsync(plugin.Id, true), "Installed. It works in sessions started from now on.")) await LoadAsync();
    }

    [RelayCommand]
    private async Task UninstallPluginAsync(PluginInfo plugin)
    {
        if (!await Services.Dialogs.ConfirmAsync($"Uninstall “{plugin.Name}”?", "Uninstall")) return;
        if (await Try(() => Api.PluginInstallAsync(plugin.Id, false), "Uninstalled.")) await LoadAsync();
    }

    [RelayCommand]
    private async Task AddToolAsync()
    {
        if (ToolName.Trim().Length == 0 || ToolUrl.Trim().Length == 0) return;
        if (await Try(() => Api.McpAddAsync(ToolName.Trim(), ToolUrl.Trim(), ToolTransport), "Added."))
        {
            ToolName = ToolUrl = "";
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task RemoveToolAsync(McpServer server)
    {
        if (!server.Removable || !await Services.Dialogs.ConfirmAsync($"Remove “{server.Name}”?", "Remove")) return;
        if (await Try(() => Api.McpRemoveAsync(server.Name), "Removed.")) await LoadAsync();
    }

    [RelayCommand]
    private void OpenConnectors()
    {
        if (ConnectorsUrl is { } url) Services.Navigator.OpenUrl(url);
    }
}

/// <summary>
/// Settings → Instances: each instance is a knowledge base of its own; one is open at a time and switching starts
/// MindWheel again on the other one.
/// </summary>
public sealed partial class InstancesViewModel : PageViewModel
{
    public InstancesViewModel(AppServices services) : base(services, "Instances") { }

    public const string Explanation = "Each instance is a knowledge base of its own, with its own projects, scopes, sessions and factories. One is open at a time; switching restarts MindWheel on the other one. Your phone pairing and settings are shared.";
    public const string GoneText = "This folder isn't there any more.";
    public const string NamePlaceholder = "Work, Private, a client…";

    public ObservableCollection<InstanceRow> Instances { get; } = [];

    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private string _newPath = "";

    public override bool IsEmpty => Instances.Count == 0;

    protected override async Task LoadCoreAsync()
    {
        var info = await Api.InstancesAsync();
        Replace(Instances, info.Instances.Select(i => new InstanceRow(i, i.Id == info.Current)));
    }

    [RelayCommand]
    private async Task SwitchAsync(InstanceRow row)
    {
        if (row.IsOpen) return;
        if (!await Services.Dialogs.ConfirmAsync($"Switch to {row.Info.Name}?", "Switch", detail:
                $"MindWheel restarts on {row.Info.Name}: its knowledge base, sessions and factories.")) return;
        await Try(async () =>
        {
            if (await Api.InstanceSwitchAsync(row.Info.Id)) Services.Notices.Show($"Restarting on {row.Info.Name}…");
        });
    }

    [RelayCommand]
    private async Task PickFolderAsync()
    {
        if (await Services.Dialogs.PickFolderAsync("Choose the instance's folder") is { Length: > 0 } path) NewPath = path;
    }

    [RelayCommand] private Task CreateAsync() => CreateCoreAsync(false);
    [RelayCommand] private Task CreateAndSwitchAsync() => CreateCoreAsync(true);

    private async Task CreateCoreAsync(bool open)
    {
        if (NewName.Trim().Length == 0 || NewPath.Trim().Length == 0) return;
        if (await Try(async () =>
            {
                var (_, switching) = await Api.InstanceCreateAsync(NewName.Trim(), NewPath.Trim(), open);
                Services.Notices.Show(switching ? $"Restarting on {NewName.Trim()}…" : "Created.", NoticeKind.Success);
            }))
        {
            IsCreating = false;
            NewName = NewPath = "";
            await LoadAsync();
        }
    }
}

public sealed record InstanceRow(InstanceInfo Info, bool IsOpen)
{
    public string Name => Info.Name;
    public string Caption => !Info.Exists ? InstancesViewModel.GoneText
        : $"{Info.Path} · {(Info.Projects == 1 ? "1 project" : $"{Info.Projects} projects")}";
    public bool CanSwitch => !IsOpen && Info.Exists;
    public string ButtonTitle => IsOpen ? "Open" : "Switch";
}

/// <summary>Restart MindWheel: <c>app.restart</c>, asking before unsaved changes are lost.</summary>
public static class RestartMindWheel
{
    public static async Task RunAsync(AppServices services)
    {
        try
        {
            await services.Api.RestartAsync();
            services.Notices.Show("Restarting MindWheel…");
        }
        catch (RemoteException e) when (e.Code == "unsaved")
        {
            if (!await services.Dialogs.ConfirmAsync("Restart anyway?", "Restart Anyway", detail: e.Message)) return;
            try
            {
                await services.Api.RestartAsync(force: true);
                services.Notices.Show("Restarting MindWheel…");
            }
            catch (Exception again)
            {
                services.Notices.Problem(again);
            }
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
    }
}
