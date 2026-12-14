using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Actions;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Actions;

public sealed partial class ActionFieldViewModel(ActionParamSpec spec, string value) : ObservableObject
{
    public ActionParamSpec Spec { get; } = spec;
    public string Label => Spec.Label + (Spec.Required ? "" : " (optional)");
    public bool IsBoolean => Spec.Type == ParamType.Boolean;
    public bool IsChoice => Spec.Choices.Count > 0;
    public bool IsList => Spec.Type == ParamType.Strings;
    public bool IsText => !IsBoolean && !IsChoice;

    [ObservableProperty] private string _value = value;
    [ObservableProperty] private string? _problem;

    public bool BoolValue
    {
        get => Value == "true";
        set => Value = value ? "true" : "false";
    }
}

public sealed record ActionArea(string Title, IReadOnlyList<ActionInfo> Actions);

/// <summary>Every action the engine offers (<c>actions.list</c>), by area in its order, with a form built from each schema.</summary>
public sealed partial class ActionBrowserViewModel(AppServices services, string? area = null) : PageViewModel(services, area ?? "All Actions")
{
    private ActionCatalog? _catalog;

    public ObservableCollection<ActionArea> Areas { get; } = [];
    public ObservableCollection<ActionFieldViewModel> Fields { get; } = [];
    public ObservableCollection<DataBlock> Result { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private ActionInfo? _selected;
    [ObservableProperty] private string? _speech;

    public override bool IsEmpty => Areas.Count == 0;
    public override string EmptyText => Query.Length > 0 ? "No action matches." : "The engine offers no actions.";

    partial void OnQueryChanged(string value) => Show();

    protected override async Task LoadCoreAsync()
    {
        _catalog = await ActionCatalog.LoadAsync(Services.Rpc);
        Show();
    }

    private void Show()
    {
        if (_catalog is null) return;
        Replace(Areas, _catalog.Grouped(Query).Where(g => area is null || g.Area.Equals(area, StringComparison.OrdinalIgnoreCase)).Select(g => new ActionArea(g.Area, g.Actions)));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
    }

    partial void OnSelectedChanged(ActionInfo? value)
    {
        Result.Clear();
        Speech = null;
        if (value is null)
        {
            Fields.Clear();
            return;
        }
        var defaults = new Dictionary<string, string>();
        if (Scope is { } s && value.Params.Any(p => p.Name == "scope")) defaults["scope"] = s;
        var initial = ActionForm.Initial(value.Params, defaults);
        Replace(Fields, value.Params.Select(p => new ActionFieldViewModel(p, initial[p.Name])));
    }

    [RelayCommand]
    private async Task RunAsync()
    {
        if (Selected is not { } action) return;
        var values = Fields.ToDictionary(f => f.Spec.Name, f => f.Value);
        var problems = ActionForm.Problems(action.Params, values);
        foreach (var f in Fields) f.Problem = problems.TryGetValue(f.Spec.Name, out var p) ? p : null;
        if (problems.Count > 0) return;
        var outcome = await RunActionAsync(action.Name, ActionForm.ToParams(action.Params, values), reload: false, announce: false);
        if (outcome is null) return;
        Speech = outcome.Speech;
        Replace(Result, DataView.Blocks(outcome.RawData));
    }

    [RelayCommand]
    private void OpenLink(DataRow row)
    {
        switch (row.Link)
        {
            case DataLink.Entry e: Services.Navigator.OpenEntry(e.Id); break;
            case DataLink.Session s: Services.Navigator.OpenSession(s.Id); break;
            case DataLink.WorkItem w: Services.Navigator.OpenWorkItem(w.Id); break;
        }
    }
}
