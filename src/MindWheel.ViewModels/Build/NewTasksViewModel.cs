using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Editors;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Build;

/// <summary>
/// New Tasks: one per line, straight into the project's tracker and assigned to the user, without a session
/// (<c>work.create</c>); Task or Bug; a description when there is one; optionally queued first in one of the
/// project's factories, started when it isn't running. What happened shows in the notice bar.
/// </summary>
public sealed partial class NewTasksViewModel : PageViewModel
{
    public const string Feature = "quickWork";
    public const string Intro = "Each line is a task. They go straight into the project's tracker, assigned to you, without starting a session.";
    public const string Placeholder = "Fix the login timeout\nAdd a logout button";
    public const string QueueNote = "It takes them first, before what its rules pick.";
    public const string NoFactories = "This project has no factories.";

    private readonly string? _preselected;
    private IReadOnlyList<Factory> _factories = [];
    private int _factoryLoads;
    private bool _factoriesListed;

    public NewTasksViewModel(AppServices services, string? factoryId = null) : base(services, "New Tasks")
    {
        _preselected = factoryId;
        var scopes = Services.Hello?.Scopes ?? [];
#pragma warning disable MVVMTK0034 // the starting choices, before anything listens
        _factory = factoryId;
        _project = scopes.Any(s => s.Id == Services.Scope) ? Services.Scope : scopes.FirstOrDefault()?.Id ?? Services.Scope;
#pragma warning restore MVVMTK0034
        RefreshChips();
    }

    public ObservableCollection<OptionChip> Projects { get; } = [];
    public ObservableCollection<OptionChip> Kinds { get; } = [];
    public ObservableCollection<OptionChip> Factories { get; } = [];

    [ObservableProperty] private string _text = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private bool _isBug;
    [ObservableProperty] private string? _project;
    [ObservableProperty] private string? _factory;
    [ObservableProperty] private bool _start = true;
    [ObservableProperty] private bool _creating;

    public IReadOnlyList<string> Titles => QuickTitles.Parse(Text);
    public bool ShowsDescription => Titles.Count == 1;
    public string CreateTitle => Titles.Count > 1 ? $"Create {Titles.Count} Tasks" : "Create Task";
    public bool CanCreate => Titles.Count > 0 && !string.IsNullOrEmpty(Project) && !Creating;
    public Factory? ChosenFactory => Factory is { } id ? _factories.FirstOrDefault(f => f.Id == id) : null;
    /// <summary>The chosen factory isn't taking work: offer to start (or resume) it with the tasks.</summary>
    public bool ShowsStart => ChosenFactory is { Status: not "running" };
    public string StartTitle => ChosenFactory is { } f ? (f.IsPaused ? $"Resume {f.Name}" : $"Start {f.Name}") : "";
    public bool ShowsQueueNote => ChosenFactory is not null;
    public bool HasNoFactories => _factoriesListed && _factories.Count == 0;

    partial void OnTextChanged(string value)
    {
        OnPropertyChanged(nameof(Titles));
        OnPropertyChanged(nameof(ShowsDescription));
        OnPropertyChanged(nameof(CreateTitle));
        OnPropertyChanged(nameof(CanCreate));
    }

    partial void OnCreatingChanged(bool value) => OnPropertyChanged(nameof(CanCreate));

    partial void OnProjectChanged(string? value)
    {
        OnPropertyChanged(nameof(CanCreate));
        RefreshChips();
        _ = LoadAsync();
    }

    partial void OnFactoryChanged(string? value) => FactoryPicked();
    partial void OnIsBugChanged(bool value) => RefreshChips();

    private void FactoryPicked()
    {
        OnPropertyChanged(nameof(ChosenFactory));
        OnPropertyChanged(nameof(ShowsStart));
        OnPropertyChanged(nameof(StartTitle));
        OnPropertyChanged(nameof(ShowsQueueNote));
        RefreshChips();
    }

    private void RefreshChips()
    {
        Replace(Projects, (Services.Hello?.Scopes ?? []).Select(s => new OptionChip(s.Id, s.Label, "", s.Id == Project, true)));
        Replace(Kinds, [new OptionChip("pbi", "Task", "", !IsBug, true), new OptionChip("bug", "Bug", "", IsBug, true)]);
        Replace(Factories, new[] { new OptionChip("", "Don't queue", "", Factory is null, true) }
            .Concat(_factories.Select(f => new OptionChip(f.Id, f.Name, f.StatusTitle, f.Id == Factory, true))));
    }

    /// <summary>The project's factories (<c>factories.status</c> with its scope); the one the form was opened for stays on the list.</summary>
    protected override async Task LoadCoreAsync()
    {
        var n = ++_factoryLoads;
        IReadOnlyList<Factory> list;
        try
        {
            list = await Api.FactoriesAsync(Project);
        }
        catch (RemoteException)
        {
            list = (await Api.FactoriesAsync(null)).Where(f => f.Scopes.Count == 0 || f.Scopes.Contains(Project ?? "")).ToList();
        }
        if (_preselected is { } id && list.All(f => f.Id != id))
        {
            try
            {
                if ((await Api.FactoriesAsync(null)).FirstOrDefault(f => f.Id == id) is { } own) list = [own, .. list];
            }
            catch (RemoteException)
            {
                // Without the whole list the form offers the project's factories only.
            }
        }
        if (n != _factoryLoads) return;
        _factories = list;
        _factoriesListed = true;
        if (Factory is { } chosen && list.All(f => f.Id != chosen)) Factory = null;
        FactoryPicked();
        OnPropertyChanged(nameof(HasNoFactories));
    }

    /// <summary>The chips are buttons: a click on the one already picked keeps it picked.</summary>
    [RelayCommand]
    private void PickProject(OptionChip chip)
    {
        Project = chip.Id;
        RefreshChips();
    }

    [RelayCommand]
    private void PickKind(OptionChip chip)
    {
        IsBug = chip.Id == "bug";
        RefreshChips();
    }

    [RelayCommand]
    private void PickFactory(OptionChip chip)
    {
        Factory = chip.Id.Length == 0 ? null : chip.Id;
        RefreshChips();
    }

    [RelayCommand] private void Cancel() => Services.Navigator.GoBack();

    /// <summary>
    /// Creates them. All made: back to where the user was, with what happened in the notice bar. Some failed: those
    /// stay in the box to try again, and the notice says why.
    /// </summary>
    [RelayCommand]
    private async Task CreateAsync()
    {
        if (!CanCreate) return;
        if (!Services.Has(Feature))
        {
            Services.Notices.Show("MindWheel on this PC can't make tasks without a session yet. Update it, then try again.", NoticeKind.Problem);
            return;
        }
        var titles = Titles;
        Creating = true;
        try
        {
            var r = await Api.WorkCreateAsync(new QuickWorkRequest(Project, titles, IsBug ? "bug" : "pbi")
            {
                Description = titles.Count == 1 ? Description : null,
                Factory = Factory,
                Start = ShowsStart && Start,
            });
            if (r.Failed.Count == 0 && r.AnyCreated)
            {
                Services.Navigator.GoBack();
                Services.Notices.Show(r.Text, NoticeKind.Success);
                return;
            }
            Text = string.Join("\n", r.Failed.Select(f => f.Title));
            Services.Notices.Show(r.Text, NoticeKind.Problem);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
        finally
        {
            Creating = false;
        }
    }
}
