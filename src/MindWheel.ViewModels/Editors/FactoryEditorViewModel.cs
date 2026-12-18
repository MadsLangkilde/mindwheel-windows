using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Config;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Editors;

public sealed record OptionChip(string Id, string Title, string Detail, bool Selected, bool Enabled);

/// <summary>
/// The whole factory configuration (<c>factory.config.get/save/delete</c>). Edits go to a <see cref="FactoryDraft"/>
/// so rules this shell doesn't know survive a save; problems show before saving and the engine's own on save.
/// </summary>
public sealed partial class FactoryEditorViewModel : PageViewModel
{
    private FactoryConfig? _config;

    public FactoryEditorViewModel(AppServices services, string? factoryId) : base(services, factoryId is null ? "New factory" : "Factory")
    {
        FactoryId = factoryId;
    }

    public string? FactoryId { get; private set; }
    public ObservableCollection<OptionChip> Scopes { get; } = [];
    public ObservableCollection<OptionChip> Checkpoints { get; } = [];
    public ObservableCollection<FactoryDraft.StrategyRule> StrategyRules { get; } = [];
    public ObservableCollection<FactoryDraft.CustomAsk> CustomAsks { get; } = [];
    public ObservableCollection<string> Problems { get; } = [];
    public ObservableCollection<string> EngineProblems { get; } = [];

    [ObservableProperty] private FactoryDraft _draft = new(null, "", new());
    [ObservableProperty] private bool _running;
    [ObservableProperty] private string? _status;
    [ObservableProperty] private bool _isDirty;

    public FactoryOptions Options => _config?.Options ?? FactoryOptions.Parse(null);
    public bool IsNew => Draft.Id is null;
    public bool CanSave => Problems.Count == 0 && IsDirty;

    public string Name { get => Draft.Name; set => Edit(Draft.WithName(value)); }
    public bool AssignedToMe { get => Draft.AssignedToMe; set => Edit(Draft.SetBool("assignedToMe", value)); }
    public bool Unassigned { get => Draft.Unassigned; set => Edit(Draft.SetBool("unassigned", value)); }
    public bool Pbis { get => Draft.Pbis; set => Edit(Draft.SetBool("pbis", value)); }
    public bool Bugs { get => Draft.Bugs; set => Edit(Draft.SetBool("bugs", value)); }
    public bool ResumeStarted { get => Draft.ResumeStarted; set => Edit(Draft.SetBool("resumeStarted", value)); }
    public bool OpenPRs { get => Draft.OpenPRs; set => Edit(Draft.SetBool("openPRs", value)); }
    public bool CompletePRs { get => Draft.CompletePRs; set => Edit(Draft.SetBool("completePRs", value)); }
    /// <summary>Ask before moving merged work to Done (off: it moves there by itself once merged).</summary>
    public bool AskBeforeDone { get => Draft.AskBeforeDone; set => Edit(Draft.SetBool("askBeforeDone", value)); }
    public const string AskBeforeDoneTitle = "Ask me before moving merged work to Done";
    public const string AskBeforeDoneDetail = "Off, an item moves to Done by itself once its work is merged.";

    /// <summary>The four ways of delivering code as one choice; picking one sets openPRs, completePRs and mergeToMain.</summary>
    public IReadOnlyList<DeliveryWay> DeliveryWays => Options.Delivery;
    public DeliveryWay? Delivery
    {
        get => DeliveryWays.FirstOrDefault(w => w.Matches(Draft));
        set { if (value is not null) Edit(Draft.WithDelivery(value)); }
    }
    public string Sprint { get => Draft.Sprint; set => Edit(Draft.SetChoice("sprint", value)); }
    public string NewWorkItems { get => Draft.NewWorkItems; set => Edit(Draft.SetChoice("newWorkItems", value)); }
    public string Questions { get => Draft.Questions; set => Edit(Draft.SetChoice("questions", value)); }
    public string Duration { get => Draft.Duration; set => Edit(Draft.SetChoice("duration", value)); }
    public string DefaultStrategy { get => Draft.DefaultStrategy; set => Edit(Draft.SetChoice("defaultStrategy", value)); }
    public int MaxParallel { get => Draft.MaxParallel; set => Edit(Draft.WithMaxParallel(value)); }
    public double Hours { get => Draft.Hours; set => Edit(Draft.WithHours(value)); }
    public DateTimeOffset Until { get => Draft.Until ?? Services.Time.GetLocalNow().AddHours(4); set => Edit(Draft.WithUntil(value)); }
    public bool AsksAtAll => Questions != "never";
    public bool ShowHours => Duration == "hours";
    public bool ShowUntil => Duration == "until";

    public void Edit(FactoryDraft next)
    {
        if (next == Draft) return;
        Draft = next;
        IsDirty = true;
    }

    partial void OnDraftChanged(FactoryDraft value) => Refresh();

    private void Refresh()
    {
        var options = Options;
        Replace(Scopes, options.Scopes.Select(s => new OptionChip(s.Id, s.Title, s.Detail, Draft.Scopes.Contains(s.Id), true)));
        Replace(Checkpoints, options.Checkpoints.Select(c => new OptionChip(c.Id, c.Title, c.Detail, Draft.Checkpoints.Contains(c.Id), Draft.CheckpointFits(c))));
        Replace(StrategyRules, Draft.StrategyRules);
        Replace(CustomAsks, Draft.CustomAsks);
        Replace(Problems, Draft.LocalProblems(options.Checkpoints));
        OnPropertyChanged(string.Empty);
    }

    protected override async Task LoadCoreAsync()
    {
        _config = await Api.FactoryConfigAsync(FactoryId);
        Running = _config.Running;
        Status = _config.Status;
        Replace(EngineProblems, _config.Problems);
        Draft = _config.Draft;
        IsDirty = false;
        Title = IsNew ? "New factory" : Draft.Name;
        Refresh();
    }

    [RelayCommand] private void ToggleScope(OptionChip chip) => Edit(Draft.ToggleScope(chip.Id));

    [RelayCommand]
    private void ToggleCheckpoint(OptionChip chip)
    {
        if (chip.Enabled) Edit(Draft.WithCheckpoint(chip.Id, !chip.Selected));
    }

    [RelayCommand] private void AddRule() => Edit(Draft.WithStrategyRules([.. Draft.StrategyRules, FactoryDraft.StrategyRule.New()]));
    [RelayCommand] private void RemoveRule(FactoryDraft.StrategyRule r) => Edit(Draft.WithStrategyRules(Draft.StrategyRules.Where(x => x.Id != r.Id)));

    public void ChangeRule(FactoryDraft.StrategyRule r, string? match = null, string? value = null, string? strategy = null) =>
        Edit(Draft.WithStrategyRules(Draft.StrategyRules.Select(x => x.Id == r.Id ? x.With(match, value, strategy) : x)));

    [RelayCommand] private void AddAsk() => Edit(Draft.WithCustomAsks([.. Draft.CustomAsks, FactoryDraft.CustomAsk.New("")]));
    [RelayCommand] private void RemoveAsk(FactoryDraft.CustomAsk a) => Edit(Draft.WithCustomAsks(Draft.CustomAsks.Where(x => x.Id != a.Id)));

    public void ChangeAsk(FactoryDraft.CustomAsk a, string? title = null, string? instruction = null, bool? on = null) =>
        Edit(Draft.WithCustomAsks(Draft.CustomAsks.Select(x => x.Id == a.Id ? x.With(title, instruction, on) : x)));

    public string AskText(string askId) => Draft.AskTexts.TryGetValue(askId, out var t) ? t : "";
    public void SetAskText(string askId, string text) => Edit(Draft.WithAskText(askId, text));

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (Problems.Count > 0)
        {
            Services.Notices.Show(string.Join(" ", Problems), NoticeKind.Problem);
            return;
        }
        try
        {
            var id = await Api.SaveFactoryAsync(Draft);
            FactoryId = id;
            Services.Notices.Show(Running ? "Saved. Its sessions at work were told." : "Saved.", NoticeKind.Success);
            await LoadAsync();
        }
        catch (RemoteException e) when (e.Code == ErrorCodes.BadParams)
        {
            Replace(EngineProblems, [e.Message]);
            Services.Notices.Show(e.Message, NoticeKind.Problem);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (FactoryId is null) return;
        var question = Running ? $"Stop and delete {Draft.Name}?" : $"Delete {Draft.Name}?";
        if (!await Services.Dialogs.ConfirmAsync(question, "Delete")) return;
        if (await Try(() => Api.DeleteFactoryAsync(FactoryId), "Deleted.")) Services.Navigator.OpenSection("factories");
    }

    [RelayCommand]
    private void Duplicate()
    {
        Draft = Draft.Duplicate(Draft.Name + " copy");
        FactoryId = null;
        IsDirty = true;
        Title = "New factory";
    }
}
