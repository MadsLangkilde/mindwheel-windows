using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Plan;

public sealed partial class MeetingKindPill(string key, string title, int count) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = $"{title} {count}";
    [ObservableProperty] private bool _isSelected;
}

public sealed record MeetingNoteRow(MeetingNote Note)
{
    public string Title => Note.Title;
    public string Preview => Note.Preview;
    /// <summary>"09:30 · Stand-up · acme · Summary".</summary>
    public string Caption => string.Join(" · ", new[] { Note.Start ?? "", Note.KindTitle, Note.Scope, Note.HasSummary ? "Summary" : "" }.Where(x => x.Length > 0));
}

public sealed record MeetingNoteDay(string Title, IReadOnlyList<MeetingNoteRow> Notes);

/// <summary>
/// Meetings → Notes: every meeting's notes and summary, searchable, by kind and by a day or a period. A meeting's
/// notes and summary can be edited; its prep, questions and transcript stay as they are.
/// </summary>
public sealed partial class MeetingNotesViewModel : PageViewModel
{
    public MeetingNotesViewModel(AppServices services) : base(services, "Meeting Notes") => ReloadOn("index.changed", "meeting.changed");

    public ObservableCollection<MeetingKindPill> Kinds { get; } = [];
    public ObservableCollection<MeetingNoteDay> Days { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private string? _kind;
    [ObservableProperty] private DayRange? _range;
    [ObservableProperty] private bool _showsCalendar;
    [ObservableProperty] private int _total;
    [ObservableProperty] private MeetingNote? _editing;
    [ObservableProperty] private string _editNotes = "";
    [ObservableProperty] private string _editSummary = "";

    public const string SearchPlaceholder = "Search meeting notes";
    public const string EditorHint = "Edit the notes and the summary. Prep, questions and the transcript stay as they are.";
    public const string NotesCaption = "What was written during the meeting";
    public const string SummaryCaption = "What came of it, written after the meeting";

    public override bool IsEmpty => Days.Count == 0;
    public override string EmptyText => Query.Trim().Length > 0 || Kind is not null || Range is not null
        ? "No notes match."
        : "No meeting notes yet. Notes taken in a meeting and its summary show here.";

    private DateOnly Today => DateOnly.FromDateTime(Services.Time.GetLocalNow().DateTime);
    public string DatesTitle => Range?.Title(Today) ?? "Dates";
    public string CalendarHint => DayRange.Hint(Range);
    public bool IsEditing => Editing is not null;

    partial void OnQueryChanged(string value) => _ = LoadAsync();
    partial void OnKindChanged(string? value) => _ = LoadAsync();
    partial void OnRangeChanged(DayRange? value)
    {
        OnPropertyChanged(nameof(DatesTitle));
        OnPropertyChanged(nameof(CalendarHint));
        _ = LoadAsync();
    }
    partial void OnEditingChanged(MeetingNote? value) => OnPropertyChanged(nameof(IsEditing));

    protected override async Task LoadCoreAsync()
    {
        var page = await Api.MeetingNotesAsync(null, Kind, Range?.From, Range?.To, Query);
        Total = page.Total;
        var pills = new List<MeetingKindPill> { new("", "All", page.Kinds.Sum(k => k.Count)) { IsSelected = Kind is null } };
        pills.AddRange(page.Kinds.Select(k => new MeetingKindPill(k.Key, k.Title, k.Count) { IsSelected = Kind == k.Key }));
        Replace(Kinds, pills);
        Replace(Days, page.Notes.GroupBy(n => n.Date.Length >= 10 ? n.Date[..10] : n.Date)
            .Select(g => new MeetingNoteDay(DayRange.Label(g.Key, Today), g.Select(n => new MeetingNoteRow(n)).ToList())));
        OnPropertyChanged(nameof(EmptyText));
    }

    [RelayCommand] private void PickKind(MeetingKindPill pill) => Kind = pill.Key.Length == 0 ? null : pill.Key;
    [RelayCommand] private void ToggleCalendar() => ShowsCalendar = !ShowsCalendar;
    [RelayCommand] private void PickDay(DateOnly day) => Range = DayRange.Tapping(DayRange.Iso(day), Range);
    [RelayCommand] private void ThisWeek() => Range = DayRange.ThisWeek(Today);
    [RelayCommand] private void AnyDate() => Range = null;

    [RelayCommand]
    private void Edit(MeetingNoteRow row)
    {
        Editing = row.Note;
        EditNotes = row.Note.Notes;
        EditSummary = row.Note.Summary;
    }

    [RelayCommand] private void CancelEdit() => Editing = null;

    [RelayCommand]
    private async Task SaveEditAsync()
    {
        if (Editing is not { } note) return;
        if (EditNotes == note.Notes && EditSummary == note.Summary)
        {
            Editing = null;
            return;
        }
        // Both go together: a body without sections keeps its notes only when they are written as notes.
        if (await Try(() => Api.MeetingNotesSaveAsync(note.Id, EditSummary, EditNotes), "Saved."))
        {
            Editing = null;
            await LoadAsync();
        }
    }

    [RelayCommand] private void OpenMeeting(MeetingNoteRow row) => Services.Navigator.OpenEntry(row.Note.Id);
}
