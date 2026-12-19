using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Knowledge;

/// <summary>
/// A suggestion's card: the title line, one line of what it says (all of it in the tooltip), Add and Dismiss under it.
/// A note to work in shows only after "Add with a Note…"; "No Note" closes it. A click on the card opens the entry.
/// </summary>
public sealed partial class SuggestionCardViewModel : ObservableObject
{
    private readonly Func<SuggestionCardViewModel, bool, Task> _decide;
    private readonly Action<string> _open;
    private readonly string _brain;

    public SuggestionCardViewModel(Suggestion suggestion, Func<SuggestionCardViewModel, bool, Task> decide, Action<string> open, string brain)
    {
        _suggestion = suggestion;
        _decide = decide;
        _open = open;
        _brain = brain;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Id), nameof(Title), nameof(SectionTitle), nameof(HasSection), nameof(Detail), nameof(HasDetail), nameof(More))]
    private Suggestion _suggestion;

    public string Id => Suggestion.Id;
    public string Title => Suggestion.Title;
    public string SectionTitle => Suggestion.Section.Length > 0 ? Wire.Humanize(Suggestion.Section) : "";
    public bool HasSection => SectionTitle.Length > 0;
    public string Detail => Suggestion.Summary.Length > 0 ? Suggestion.Summary : Suggestion.Reason;
    public bool HasDetail => Detail.Length > 0;

    /// <summary>The whole summary and reason, for the tooltip; null when there is nothing but the title.</summary>
    public string? More => string.Join("\n\n", new[] { Suggestion.Summary, Suggestion.Reason }.Where(s => s.Length > 0)) is { Length: > 0 } m ? m : null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotNoting), nameof(NoteText), nameof(HasNote), nameof(AddTitle), nameof(AddTooltip))]
    private bool _isNoting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoteText), nameof(HasNote), nameof(AddTitle), nameof(AddTooltip))]
    private string _note = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isAdding;

    public bool IsNotNoting => !IsNoting;
    public bool IsIdle => !IsAdding;

    /// <summary>The note to work in when it is added: empty unless the note field is open and has words in it.</summary>
    public string NoteText => IsNoting ? Note.Trim() : "";
    public bool HasNote => NoteText.Length > 0;
    public string AddTitle => HasNote ? "Add with Note" : "Add";
    public string AddTooltip => HasNote ? $"{_brain} works your note into it, then it is added" : "Add it as it is";

    [RelayCommand] private void StartNote() => IsNoting = true;

    [RelayCommand]
    private void NoNote()
    {
        IsNoting = false;
        Note = "";
    }

    [RelayCommand] private Task AddAsync() => _decide(this, true);
    [RelayCommand] private Task DismissAsync() => _decide(this, false);
    [RelayCommand] private void Open() => _open(Id);

    /// <summary>Shows <paramref name="list"/>, keeping the cards already shown, and what was written on them, by id.</summary>
    public static void Sync(ObservableCollection<SuggestionCardViewModel> cards, IReadOnlyList<Suggestion> list, Func<Suggestion, SuggestionCardViewModel> make)
    {
        var known = cards.ToDictionary(c => c.Id);
        for (var i = 0; i < list.Count; i++)
        {
            var card = known.TryGetValue(list[i].Id, out var k) ? k : make(list[i]);
            card.Suggestion = list[i];
            var at = cards.IndexOf(card);
            if (at == i) continue;
            if (at >= 0) cards.Move(at, i);
            else cards.Insert(i, card);
        }
        while (cards.Count > list.Count) cards.RemoveAt(cards.Count - 1);
    }

    /// <summary>
    /// Adds or dismisses <paramref name="list"/> through <paramref name="run"/> (the page's <c>Try</c>): one added with a
    /// note has Claude work the note in first, which takes a while. Answers whether it was done.
    /// </summary>
    public static async Task<bool> DecideAsync(IReadOnlyList<SuggestionCardViewModel> list, bool add, AppServices services, Func<Func<Task>, string?, Task<bool>> run)
    {
        var note = add && list.Count == 1 ? list[0].NoteText : "";
        if (note.Length > 0) services.Notices.Show($"Working your note into “{list[0].Title}” before adding it…", NoticeKind.Info);
        var done = add ? (note.Length > 0 ? "Added with your note worked in." : list.Count == 1 ? "Added." : $"Added {list.Count}.") : null;
        foreach (var c in list) c.IsAdding = true;
        try
        {
            return await run(() => services.Api.InboxAsync(add, list.Select(c => c.Id).ToList(), note), done);
        }
        finally
        {
            foreach (var c in list) c.IsAdding = false;
        }
    }
}
