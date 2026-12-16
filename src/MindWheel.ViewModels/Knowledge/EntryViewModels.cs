using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Knowledge;

/// <summary>Something that can be done to one entry from its section's list, as an action of the action layer.</summary>
public sealed record EntryCommand(string Title, string Action, Func<EntrySummary, JsonObject> Params, Func<EntrySummary, bool>? AppliesTo = null)
{
    public bool Applies(EntrySummary e) => AppliesTo?.Invoke(e) ?? true;
}

/// <summary>Which commands each KB section offers, from remote-api.md's action areas.</summary>
public static class SectionCommands
{
    private static JsonObject Id(EntrySummary e) => Wire.Of(("id", e.Id));
    private static JsonObject Id(EntrySummary e, string key, string value) => Wire.Of(("id", e.Id), (key, value));
    private static bool StatusIsNot(EntrySummary e, params string[] s) => !s.Contains(e.Field("status") ?? "");

    public static IReadOnlyList<EntryCommand> For(string section) => section switch
    {
        "inbox" =>
        [
            new("Approve", "inbox.approve", Id),
            new("Reject", "inbox.reject", Id),
        ],
        "ideas" =>
        [
            new("Explore", "idea.status", e => Id(e, "status", "exploring"), e => StatusIsNot(e, "exploring")),
            new("Brainstorm", "idea.brainstorm", Id),
            new("Shelve", "idea.status", e => Id(e, "status", "shelved"), e => StatusIsNot(e, "shelved")),
            new("Done", "idea.status", e => Id(e, "status", "done"), e => StatusIsNot(e, "done")),
            new("Turn into backlog item", "idea.turn", e => Id(e, "into", "backlog")),
            new("Turn into fact", "idea.turn", e => Id(e, "into", "fact")),
            new("Turn into decision", "idea.turn", e => Id(e, "into", "decision")),
            new("Turn into follow-up", "idea.turn", e => Id(e, "into", "followup")),
            new("Turn into architecture note", "idea.turn", e => Id(e, "into", "architecture")),
            new("Turn into project", "idea.turn", e => Id(e, "into", "project")),
        ],
        "research" =>
        [
            new("Continue", "research.continue", Id, e => StatusIsNot(e, "done")),
            new("Finish", "research.finish", Id, e => StatusIsNot(e, "done")),
            new("Park", "research.status", e => Id(e, "status", "parked"), e => StatusIsNot(e, "parked", "done")),
            new("Reopen", "research.status", e => Id(e, "status", "open"), e => !StatusIsNot(e, "parked", "done")),
        ],
        "discussions" =>
        [
            new("Check for replies", "discussion.refresh", Id),
            new("File findings", "discussion.file", Id),
            new("Waits on me", "discussion.waiting", e => Wire.Of(("id", e.Id), ("on", "me"))),
            new("Waits on others", "discussion.waiting", e => Wire.Of(("id", e.Id), ("on", "others"))),
            new("Park", "discussion.status", e => Id(e, "status", "parked"), e => StatusIsNot(e, "parked", "concluded")),
            new("Conclude", "discussion.status", e => Id(e, "status", "concluded"), e => StatusIsNot(e, "concluded")),
            new("Reopen", "discussion.status", e => Id(e, "status", "open"), e => !StatusIsNot(e, "parked", "concluded")),
        ],
        "followups" =>
        [
            new("Done", "followup.update", e => Id(e, "status", "done"), e => StatusIsNot(e, "done", "dropped")),
            new("Drop", "followup.update", e => Id(e, "status", "dropped"), e => StatusIsNot(e, "done", "dropped")),
            new("Reopen", "followup.update", e => Id(e, "status", "open"), e => !StatusIsNot(e, "done", "dropped")),
        ],
        _ => [],
    };

    /// <summary>For every entry: in the entry's own header.</summary>
    public static IReadOnlyList<EntryCommand> Common =>
    [
        new("Ask about it", "entry.ask", Id),
        new("Share with the team", "entry.share", e => Wire.Of(("id", e.Id), ("shared", true))),
        new("Make private", "entry.share", e => Wire.Of(("id", e.Id), ("shared", false))),
        new("Delete", "entry.delete", Id),
    ];
}

public sealed record EntryField(string Key, string Value)
{
    public string Text => $"{Key}: {Value}";
}

public sealed record EntryRow(EntrySummary Entry, IReadOnlyList<EntryCommand> Commands)
{
    public string Title => Entry.Title;
    public string Summary => Entry.Summary;
    public IReadOnlyList<string> Tags => Entry.Tags;
    public string Meta => string.Join(" · ", new[] { Entry.Date, Entry.Field("status"), Entry.Field("owner"), Entry.Field("due") is { } d ? "due " + d : null, Entry.Field("waiting_on") is { } w ? "waiting on " + w : null }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
}

public sealed partial class TagChip : ObservableObject
{
    public TagChip(string tag, bool selected)
    {
        Tag = tag;
        _selected = selected;
    }

    public string Tag { get; }
    [ObservableProperty] private bool _selected;
}

/// <summary>A KB section's entries (decisions, ideas, research…): search, tag filter as wrapping chips, new entry, and the section's commands.</summary>
public partial class EntryListViewModel : PageViewModel
{
    public EntryListViewModel(AppServices services, string section, string title) : base(services, title)
    {
        Section = section;
        Commands = SectionCommands.For(section);
        ReloadOn("index.changed");
    }

    public string Section { get; }
    public IReadOnlyList<EntryCommand> Commands { get; }
    public ObservableCollection<EntryRow> Entries { get; } = [];
    public ObservableCollection<TagChip> TagChips { get; } = [];

    [ObservableProperty] private string _query = "";
    [ObservableProperty] private EntryRow? _selected;
    [ObservableProperty] private EntryDetailViewModel? _detail;
    [ObservableProperty] private string _newTitle = "";
    [ObservableProperty] private string _newSummary = "";

    public override bool IsEmpty => Entries.Count == 0;
    public override string EmptyText => Query.Length > 0 || SelectedTags.Count > 0 ? "Nothing matches." : $"No {Title.ToLowerInvariant()} yet.";
    public IReadOnlyList<string> SelectedTags => TagChips.Where(t => t.Selected).Select(t => t.Tag).ToList();
    public bool CanCreate => Section is not ("inbox" or "meetings");

    protected override async Task LoadCoreAsync()
    {
        var entries = await FetchAsync();
        Replace(Entries, entries.Select(e => new EntryRow(e, Commands.Where(c => c.Applies(e)).ToList())));
        var selected = SelectedTags.ToHashSet();
        var tags = entries.SelectMany(e => e.Tags).Concat(selected).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        Replace(TagChips, tags.Select(t => new TagChip(t, selected.Contains(t))));
        OnPropertyChanged(nameof(EmptyText));
    }

    protected virtual Task<IReadOnlyList<EntrySummary>> FetchAsync() => Api.EntriesAsync(Scope, Section, Query, SelectedTags);

    [RelayCommand]
    private Task ToggleTagAsync(TagChip chip)
    {
        chip.Selected = !chip.Selected;
        return LoadAsync();
    }

    partial void OnSelectedChanged(EntryRow? value)
    {
        Detail?.Dispose();
        Detail = value is null ? null : new EntryDetailViewModel(Services, value.Entry.Id);
        _ = Detail?.LoadAsync();
    }

    [RelayCommand]
    private async Task RunCommandAsync((EntryRow Row, EntryCommand Command) pick)
    {
        if (pick.Command.Action is "inbox.approve" or "inbox.reject")
        {
            await Try(() => Api.InboxAsync(pick.Command.Action == "inbox.approve", [pick.Row.Entry.Id]), pick.Command.Action == "inbox.approve" ? "Approved." : "Rejected.");
            await LoadAsync();
            return;
        }
        await RunActionAsync(pick.Command.Action, pick.Command.Params(pick.Row.Entry));
    }

    public Task RunAsync(EntryRow row, EntryCommand command) => RunCommandCommand.ExecuteAsync((row, command));

    public string CreateLabel => Section switch
    {
        "research" => "Research a question",
        "discussions" => "Find a discussion in mail or chats to track",
        "references" => "Save a link or a note",
        "facts" => "Propose a fact",
        _ => "Add to " + Title,
    };

    public string CreateDetailLabel => Section switch
    {
        "references" => "Link (optional)",
        "facts" => "Why it's true (optional)",
        _ => "Summary (optional)",
    };

    [RelayCommand]
    private async Task CreateAsync()
    {
        var title = NewTitle.Trim();
        if (title.Length == 0) return;
        var detail = NewSummary.Trim();
        string? orNull(string s) => s.Length > 0 ? s : null;
        bool ok;
        switch (Section)
        {
            case "research":
                ok = (await RunActionAsync("research.start", Wire.Of(("question", title), ("scope", Scope))))?.Ok == true;
                break;
            case "discussions":
                ok = (await RunActionAsync("discussion.start", Wire.Of(("look_for", title), ("scope", Scope))))?.Ok == true;
                break;
            case "references":
                var isUrl = Uri.TryCreate(detail, UriKind.Absolute, out _);
                ok = (await RunActionAsync("reference.save", Wire.Of(("title", title), ("url", isUrl ? detail : null), ("note", isUrl ? null : orNull(detail)), ("scope", Scope))))?.Ok == true;
                break;
            case "facts":
                ok = (await RunActionAsync("fact.propose", Wire.Of(("title", title), ("reason", orNull(detail)), ("scope", Scope))))?.Ok == true;
                break;
            default:
                string? id = null;
                ok = await Try(async () =>
                {
                    id = await Api.NewEntryAsync(Scope, Section, title, orNull(detail), SelectedTags);
                    await LoadAsync();
                }, "Added.");
                if (ok) Selected = Entries.FirstOrDefault(e => e.Entry.Id == id);
                break;
        }
        if (ok)
        {
            NewTitle = "";
            NewSummary = "";
        }
    }

    public override void Dispose()
    {
        Detail?.Dispose();
        base.Dispose();
    }
}

/// <summary>One entry: its front matter, body (Markdown) and tags; editing saves only what changed.</summary>
public sealed partial class EntryDetailViewModel : PageViewModel, IHasSuggestionNotes
{
    private EntryDetail? _loaded;

    public EntryDetailViewModel(AppServices services, string id) : base(services, "Entry")
    {
        Id = id;
    }

    public string Id { get; }
    public ObservableCollection<EntryField> Fields { get; } = [];
    public ObservableCollection<string> Tags { get; } = [];
    public ObservableCollection<string> Linked { get; } = [];

    [ObservableProperty] private string _body = "";
    [ObservableProperty] private string _editTitle = "";
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private string _newTag = "";

    public bool HasChanges => _loaded is not null && (Body != _loaded.Body || EditTitle != _loaded.Title);

    [ObservableProperty] private EntrySharing? _sharing;

    /// <summary>"Suggested from this note": each can be added where it belongs or dismissed.</summary>
    public ObservableCollection<Suggestion> Suggestions { get; } = [];
    public bool HasSuggestions => Suggestions.Count > 0;
    public bool CanAddAllSuggestions => Suggestions.Count > 1;

    public SuggestionNotes SuggestionNotes { get; } = new();

    [RelayCommand] private Task AddSuggestionAsync(Suggestion s) => DecideSuggestionsAsync([s], true);
    [RelayCommand] private Task DismissSuggestionAsync(Suggestion s) => DecideSuggestionsAsync([s], false);
    [RelayCommand] private Task AddAllSuggestionsAsync() => DecideSuggestionsAsync(Suggestions.ToList(), true);
    [RelayCommand] private Task DismissAllSuggestionsAsync() => DecideSuggestionsAsync(Suggestions.ToList(), false);

    private async Task DecideSuggestionsAsync(IReadOnlyList<Suggestion> list, bool add)
    {
        var note = add && list.Count == 1 ? SuggestionNotes.Get(list[0].Id) : "";
        if (note.Length > 0) Services.Notices.Show($"Working your note into “{list[0].Title}” before adding it…", NoticeKind.Info);
        var done = add ? (note.Length > 0 ? "Added with your note worked in." : list.Count == 1 ? "Added." : $"Added {list.Count}.") : null;
        if (!await Try(() => Api.InboxAsync(add, list.Select(x => x.Id).ToList(), note), done)) return;
        foreach (var x in list)
        {
            Suggestions.Remove(x);
            SuggestionNotes.Clear(x.Id);
        }
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(CanAddAllSuggestions));
    }
    public bool CanShare => Sharing?.CanShare == true;
    public string SharingTitle => Sharing is { } s && s.Title.Length > 0 ? s.Title : Sharing?.Shared == true ? "Shared" : "Private";
    public const string PrivateOption = "Private (only in my knowledge base)";
    public string SharedOption => $"Shared with the team (copy in {Sharing?.Repo ?? "the project's repository"})";

    partial void OnSharingChanged(EntrySharing? value)
    {
        OnPropertyChanged(nameof(CanShare));
        OnPropertyChanged(nameof(SharingTitle));
        OnPropertyChanged(nameof(SharedOption));
    }

    [RelayCommand]
    private async Task SetSharedAsync(bool shared)
    {
        if (Sharing?.Shared == shared) return;
        try
        {
            Sharing = await Api.EntryShareAsync(Id, shared) ?? Sharing;
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }
    partial void OnBodyChanged(string value) => OnPropertyChanged(nameof(HasChanges));
    partial void OnEditTitleChanged(string value) => OnPropertyChanged(nameof(HasChanges));

    protected override async Task LoadCoreAsync()
    {
        var d = await Api.EntryAsync(Id);
        _loaded = d;
        Title = d.Title;
        EditTitle = d.Title;
        Body = d.Body;
        Replace(Fields, d.Frontmatter.Select(kv => kv.Key).Where(k => k is not ("title" or "tags" or "body"))
            .Select(k => new EntryField(Wire.Humanize(k), d.Get(k) ?? "")).Where(f => f.Value.Length > 0));
        Replace(Tags, d.Tags);
        Replace(Linked, d.Linked);
        Sharing = d.Sharing;
        Replace(Suggestions, d.Suggestions);
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(CanAddAllSuggestions));
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (_loaded is null) return;
        var front = new JsonObject();
        if (EditTitle.Trim() != _loaded.Title) front["title"] = EditTitle.Trim();
        var body = Body != _loaded.Body ? Body : null;
        if (front.Count == 0 && body is null)
        {
            IsEditing = false;
            return;
        }
        if (await Try(() => Api.SaveEntryAsync(Id, front, body), "Saved."))
        {
            IsEditing = false;
            await LoadAsync();
        }
    }

    [RelayCommand]
    private void Revert()
    {
        if (_loaded is null) return;
        Body = _loaded.Body;
        EditTitle = _loaded.Title;
        IsEditing = false;
    }

    [RelayCommand]
    private async Task AddTagAsync()
    {
        var t = NewTag.Trim().TrimStart('#');
        if (t.Length == 0 || Tags.Contains(t)) return;
        NewTag = "";
        await RunActionAsync("entry.tags", Wire.Of(("id", Id), ("tags", Tags.Append(t).ToList())));
    }

    [RelayCommand]
    private Task RemoveTagAsync(string tag) => RunActionAsync("entry.tags", Wire.Of(("id", Id), ("tags", Tags.Where(x => x != tag).ToList())));

    [RelayCommand]
    private Task RunCommonAsync(EntryCommand c) =>
        RunActionAsync(c.Action, c.Params(new EntrySummary(Id, "", "", Title, "", "", [.. Tags], new Dictionary<string, string>())), reload: c.Action != "entry.delete");

    [RelayCommand]
    private void OpenLinked(string id) => Services.Navigator.OpenEntry(id);
}
