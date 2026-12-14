using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

public sealed partial class SharingDefaultRow(SharingDefault d) : ObservableObject
{
    public SharingDefault Default { get; } = d;
    public string Title => Default.Title;
    [ObservableProperty] private bool _shared = d.Shared;
    public bool Changed => Shared != Default.Shared;
}

/// <summary>Settings → Sharing: per kind of entry, whether new ones are private or shared with the team.</summary>
public sealed partial class SharingViewModel : PageViewModel
{
    public SharingViewModel(AppServices services) : base(services, "Sharing") => ReloadOn("projects.changed");

    public ObservableCollection<SharingDefaultRow> Defaults { get; } = [];

    [ObservableProperty] private string? _repo;
    [ObservableProperty] private bool _applyExisting;

    public const string ApplyExistingText = "Also change the entries already there when I save";
    public override bool IsEmpty => Defaults.Count == 0;
    public override string EmptyText => "This project has no repository to share through: everything stays private.";
    public bool HasRepo => Repo is not null;

    partial void OnRepoChanged(string? value) => OnPropertyChanged(nameof(HasRepo));

    protected override async Task LoadCoreAsync()
    {
        var d = await Api.SharingDefaultsAsync(Scope);
        Repo = d.Repo;
        Replace(Defaults, d.Repo is null ? [] : d.Defaults.Select(x => new SharingDefaultRow(x)));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var changed = 0;
        try
        {
            foreach (var row in Defaults.Where(r => r.Changed).ToList())
                changed += await Api.SharingSetDefaultAsync(Scope, row.Default.Section, row.Shared ? "shared" : "private", ApplyExisting);
            Services.Notices.Show(changed > 0 ? $"Saved. {changed} entries changed." : "Saved.", NoticeKind.Success);
            await LoadAsync();
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }
}
