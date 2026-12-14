using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Knowledge;

/// <summary>
/// Notes: what the user wrote down, open ones first; talk one through or have it sorted (each opens its session,
/// whose suggestions can be added one by one or all at once), or mark it filed.
/// </summary>
public sealed partial class NotesViewModel : PageViewModel
{
    public NotesViewModel(AppServices services) : base(services, "Notes") => ReloadOn("index.changed");

    public ObservableCollection<EntrySummary> Notes { get; } = [];

    [ObservableProperty] private bool _showsFiled;
    [ObservableProperty] private string _newNote = "";
    [ObservableProperty] private EntrySummary? _appendingTo;
    [ObservableProperty] private string _appendText = "";

    public override bool IsEmpty => Notes.Count == 0;
    public override string EmptyText => ShowsFiled ? "No filed notes." : "No open notes. Write one below.";

    partial void OnShowsFiledChanged(bool value) => _ = LoadAsync();

    protected override async Task LoadCoreAsync()
    {
        if (ShowsFiled)
        {
            var all = await Api.EntriesAsync(Scope, "notes");
            Replace(Notes, all.Where(n => n.Fields.TryGetValue("status", out var s) && s == "filed"));
        }
        else
        {
            Replace(Notes, EntrySummary.List(await Api.DataAsync("notes.list", Wire.Of(("scope", Scope)))));
        }
        OnPropertyChanged(nameof(EmptyText));
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        var text = NewNote.Trim();
        if (text.Length == 0) return;
        if ((await RunActionAsync("note.add", Wire.Of(("text", text), ("scope", Scope))))?.Ok == true) NewNote = "";
    }

    [RelayCommand] private void StartAppend(EntrySummary note) => AppendingTo = note;

    [RelayCommand]
    private async Task AppendAsync()
    {
        if (AppendingTo is not { } note || AppendText.Trim().Length == 0) return;
        if ((await RunActionAsync("note.append", Wire.Of(("id", note.Id), ("text", AppendText.Trim()))))?.Ok == true)
        {
            AppendText = "";
            AppendingTo = null;
        }
    }

    [RelayCommand] private Task DiscussAsync(EntrySummary note) => OpenSessionOfAsync("note.discuss", note);
    [RelayCommand] private Task SortAsync(EntrySummary note) => OpenSessionOfAsync("note.sort", note);

    private async Task OpenSessionOfAsync(string action, EntrySummary note)
    {
        var o = await RunActionAsync(action, Wire.Of(("id", note.Id)), reload: false);
        if (o?.Data.Text("session") is { Length: > 0 } session) Services.Navigator.OpenSession(session);
    }

    [RelayCommand] private Task FileAsync(EntrySummary note) => RunActionAsync("note.status", Wire.Of(("id", note.Id), ("status", "filed")));
    [RelayCommand] private Task ReopenAsync(EntrySummary note) => RunActionAsync("note.status", Wire.Of(("id", note.Id), ("status", "open")));
    [RelayCommand] private void Open(EntrySummary note) => Services.Navigator.OpenEntry(note.Id);
}
