using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Sessions;

/// <summary>
/// A session waiting for the user on the "Waiting on you" page: what it last said, its options as buttons, and a
/// reply box, so it can be answered without opening it.
/// </summary>
public sealed partial class NeedsYouCardViewModel(AppServices services, SessionInfo session, Func<Task> reload) : ObservableObject
{
    public SessionInfo Session { get; } = session;
    public ObservableCollection<ChoiceOptionViewModel> Choices { get; } = [];
    public ObservableCollection<string> Denials { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsTail))] private string _tail = "";
    /// <summary>What its question shows to look at: the Review options button, above its text.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasPreviews), nameof(PreviewsTitle))] private ChoicePreviews? _previews;
    [ObservableProperty] private string _reply = "";
    [ObservableProperty] private bool _isSending;
    [ObservableProperty] private bool _isMulti;
    /// <summary>A reply can go: it waits, or Claude went on by itself after asking and the answer waits for its turn to end.</summary>
    [ObservableProperty] private bool _canAnswer = !session.Busy;
    /// <summary>Its choice buttons sit side by side, wrapping whole buttons; stacked full width where the panel is narrow (the right side).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ChoicesStacked))] private bool _choicesInRow = true;

    public bool ChoicesStacked => !ChoicesInRow;

    public string Title => Session.Title;
    public bool IsBlocked => Session.State == "blocked";
    public string StateTitle => SessionGroups.StateTitle(Session);
    /// <summary>Where it is: Plan or Build, and its scope.</summary>
    public string Place => string.Join(" · ", new[] { Session.Space == "build" ? "Build" : "Plan", Session.Scope ?? "" }.Where(x => x.Length > 0));
    public string ReplyPlaceholder => $"Answer {Title}…";
    public bool CanDismiss => !IsBlocked && !AsksOnlyAboutTheBoard && services.Has("dismissQuestion");
    public bool HasChoices => Choices.Count > 0;
    public bool HasDenials => Denials.Count > 0;
    public bool HasAsk => Session.Asks is not null;
    public bool HasPreviews => Previews is not null && !AsksArchive;
    public string PreviewsTitle => Previews?.ButtonTitle ?? "";
    /// <summary>It asks to be archived: Keep It Open or Archive instead of its reply. The X also keeps it open.</summary>
    public bool AsksArchive => Session.AsksArchive;
    public bool ShowsTail => !AsksArchive && !AsksOnlyAboutTheBoard && !string.IsNullOrWhiteSpace(Tail);

    /// <summary>It asks whether to move its work item on the board, and no question of its own waits: the card's buttons answer it.</summary>
    public TrackerAskViewModel? TrackerAsk { get; private set; } =
        session.TrackerAsk is { } ask && !session.Archived ? new TrackerAskViewModel(services, session.Id, ask, reload) : null;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsTrackerAsk), nameof(AsksOnlyAboutTheBoard), nameof(ShowsTail), nameof(CanDismiss), nameof(ShowsReply))]
    private bool _hasOpenQuestion;
    public bool ShowsTrackerAsk => TrackerAsk is not null && !HasOpenQuestion && !HasDenials;
    /// <summary>All it waits for is the answer on moving its work item: nothing is written back, so no reply box or dismiss.</summary>
    public bool AsksOnlyAboutTheBoard => ShowsTrackerAsk;
    public bool ShowsReply => !AsksOnlyAboutTheBoard;
    public const string ArchiveAskLine = "Asks to be archived";
    public const string DismissTooltip = "Dismiss this question: it no longer waits for you";
    public const string DenialsTitle = "Claude wasn't allowed to run:";

    public async Task LoadAsync()
    {
        try
        {
            var log = new ChatLog();
            log.Apply(await services.Api.SessionGetAsync(Session.Id, 0), 0);
            var q = TranscriptRows.OpenQuestion(log.Items, log.Session ?? Session);
            var listed = (log.Session ?? Session).Question ?? Session.Question;
            CanAnswer = TranscriptRows.CanAnswer(log.Session?.Busy ?? Session.Busy, q) || (q is null && listed is not null);
            var shown = q?.Reply ?? (listed is null ? log.Items.LastOrDefault(i => i.Role == "assistant") : null);
            var text = ChoiceBlocks.WithoutBlocks(shown?.Text ?? listed?.Text ?? "").Trim();
            Tail = Shorten(text);
            Previews = shown?.Previews ?? listed?.Previews;
            IsMulti = q?.Choices.Multi ?? listed?.Multi ?? false;
            Choices.Clear();
            // The transcript's question, else the one the list names (its options also from a plain list it asks from).
            foreach (var o in q?.Choices.Options ?? listed?.Options ?? []) Choices.Add(new ChoiceOptionViewModel(o));
            if (Session.Asks is { } a && Choices.Count == 0)
                foreach (var o in a.Options) Choices.Add(new ChoiceOptionViewModel(o));
            Denials.Clear();
            foreach (var d in IsBlocked && log.Denials.Count > 0 ? log.Denials : Session.Denials) Denials.Add(d);
            HasOpenQuestion = q is not null || listed is not null;
            if (log.Session?.TrackerAsk is { } ask && ask.Key != TrackerAsk?.Ask.Key)
                TrackerAsk = new TrackerAskViewModel(services, Session.Id, ask, reload);
            else if (log.Session is { TrackerAsk: null }) TrackerAsk = null;
        }
        catch (Exception)
        {
            // What the list said it asks still answers it.
            Tail = Shorten(ChoiceBlocks.WithoutBlocks(Session.Question?.Text ?? "").Trim());
            Previews = Session.Question?.Previews;
            IsMulti = Session.Question?.Multi == true;
            Choices.Clear();
            foreach (var o in Session.Question?.Options ?? Session.Asks?.Options ?? []) Choices.Add(new ChoiceOptionViewModel(o));
            Denials.Clear();
            foreach (var d in Session.Denials) Denials.Add(d);
            HasOpenQuestion = Session.Question is not null;
        }
        OnPropertyChanged(nameof(HasChoices));
        OnPropertyChanged(nameof(HasDenials));
        OnPropertyChanged(nameof(TrackerAsk));
        OnPropertyChanged(nameof(ShowsTrackerAsk));
        OnPropertyChanged(nameof(AsksOnlyAboutTheBoard));
        OnPropertyChanged(nameof(ShowsTail));
        OnPropertyChanged(nameof(CanDismiss));
        OnPropertyChanged(nameof(ShowsReply));
        OnPropertyChanged(nameof(HasSomethingToAnswer));
    }

    private static string Shorten(string text) => text.Length > 600 ? "…" + text[^600..] : text;

    /// <summary>
    /// It has something to answer: a question (with its options when it has some), what it was refused, where its
    /// work item goes, a question to the overview, archiving, a folder to trust or a prompt in Claude Code. A card
    /// without any isn't shown: nothing says "needs you" with nothing to answer.
    /// </summary>
    public bool HasSomethingToAnswer => HasOpenQuestion || HasChoices || HasDenials || ShowsTrackerAsk || HasAsk || AsksArchive
        || Session.OffersArchive || Session.TrustAsk is not null || Session.Background?.Prompt is not null;

    [RelayCommand]
    private async Task PickAsync(ChoiceOptionViewModel option)
    {
        if (IsMulti)
        {
            option.IsSelected = !option.IsSelected;
            return;
        }
        await SendTextAsync(option.Label);
    }

    [RelayCommand]
    private Task SendChoicesAsync() => SendTextAsync(ChoiceBlocks.Answer(Choices.Where(c => c.IsSelected).Select(c => c.Option)));

    [RelayCommand]
    private async Task SendAsync()
    {
        var text = Reply.Trim();
        if (text.Length == 0) return;
        if (await SendTextAsync(text)) Reply = "";
    }

    private async Task<bool> SendTextAsync(string text)
    {
        if (text.Length == 0 || !CanAnswer) return false;
        if (services.Usage.Limited)
        {
            services.Notices.Show(services.Usage.ComposerLine(false), NoticeKind.Problem);
            return false;
        }
        IsSending = true;
        try
        {
            await services.Api.SessionSendAsync(Session.Id, text);
            services.Notices.Show($"Sent to “{Title}”.", NoticeKind.Success);
            await reload();
            return true;
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
            return false;
        }
        finally
        {
            IsSending = false;
        }
    }

    [RelayCommand]
    private async Task AnswerArchiveAsync(bool archive)
    {
        try
        {
            await services.Api.ArchiveAnswerAsync(Session.Id, archive);
            await reload();
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task DismissAsync()
    {
        try
        {
            await services.Api.DismissQuestionAsync(Session.Id);
            await reload();
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task AllowAsync()
    {
        try
        {
            var outcome = await services.Api.RunAsync("session.allow", Wire.Of(("id", Session.Id)));
            if (!outcome.Ok && outcome.Speech.Length > 0) services.Notices.Show(outcome.Speech, NoticeKind.Problem);
            await reload();
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
    }

    /// <summary>Allows it in that session and every session from now on (<c>session.allow_always</c>).</summary>
    [RelayCommand]
    private async Task AllowAlwaysAsync()
    {
        try
        {
            var outcome = await services.Api.RunAsync("session.allow_always", Wire.Of(("id", Session.Id)));
            if (outcome.Speech.Length > 0) services.Notices.Show(outcome.Speech, outcome.Ok ? NoticeKind.Success : NoticeKind.Problem);
            await reload();
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
    }

    /// <summary>Leaves what it was refused as it is (<c>session.dismiss_denials</c>): it no longer waits on the user.</summary>
    [RelayCommand]
    private async Task DismissDenialsAsync()
    {
        try
        {
            var outcome = await services.Api.RunAsync("session.dismiss_denials", Wire.Of(("id", Session.Id)));
            if (!outcome.Ok && outcome.Speech.Length > 0) services.Notices.Show(outcome.Speech, NoticeKind.Problem);
            await reload();
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
    }

    [RelayCommand] private void Open() => services.Navigator.OpenSession(Session.Id);

    [RelayCommand]
    private void OpenPreviews()
    {
        if (Previews is { } p) services.Navigator.OpenPreview(p.Id, "index.html", "Options");
    }
}

/// <summary>A session whose pull request merged or closed, asking whether to keep or archive it.</summary>
public sealed partial class DoneCardViewModel(AppServices services, SessionInfo session, PrOutcome outcome, Func<Task> reload) : ObservableObject
{
    public SessionInfo Session { get; } = session;
    public PrOutcome Outcome { get; } = outcome;
    public string Title => Session.Title;
    public string Text => Outcome.Text ?? "";
    public string? Question => Outcome.Question;
    public string? Detail => Outcome.Detail;
    public bool CanCleanUp => Outcome.CleanUp;

    [RelayCommand]
    private async Task AnswerAsync(string answer)
    {
        try
        {
            var (text, _) = await services.Api.PrAnswerAsync(Session.Id, answer);
            if (text.Length > 0) services.Notices.Show(text, NoticeKind.Success);
            await reload();
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
    }

    [RelayCommand] private void Open() => services.Navigator.OpenSession(Session.Id);
}

public sealed record FactoryQuestionsRow(string Id, string Name, int Count)
{
    public string Text => Count == 1 ? $"{Name} has 1 question for you" : $"{Name} has {Count} questions for you";
}

/// <summary>
/// "Waiting on you": every session that waits for the user, each answerable in place; factories with questions;
/// sessions whose pull request is done. Facts to approve are a place of their own beside it.
/// </summary>
public sealed partial class NeedsYouViewModel : PageViewModel
{
    public NeedsYouViewModel(AppServices services) : base(services, "Waiting on You")
    {
        ReloadOn("index.changed", "factory.changed");
        On("desktop.needsYou", ev => { _ = LoadAsync(); });
        On("session.changed", e =>
        {
            if (e.Data.Str("state") is { } s && (s is "waiting" or "blocked" || Cards.Any(c => c.Session.Id == e.Data.Text("id")))) _ = LoadAsync();
        });
    }

    public ObservableCollection<NeedsYouCardViewModel> Cards { get; } = [];
    public ObservableCollection<DoneCardViewModel> Done { get; } = [];
    public ObservableCollection<FactoryQuestionsRow> Factories { get; } = [];

    [ObservableProperty] private int _proposedFacts;

    public override bool IsEmpty => Cards.Count == 0 && Done.Count == 0 && Factories.Count == 0;
    public override string EmptyText => "Nothing waits for you.";
    public string? ProposedFactsText => ProposedFacts switch { 0 => null, 1 => "1 proposed fact waits for your yes.", var n => $"{n} proposed facts wait for your yes." };

    partial void OnProposedFactsChanged(int value) => OnPropertyChanged(nameof(ProposedFactsText));

    protected override async Task LoadCoreAsync()
    {
        var all = await Api.SessionsAsync(null);
        // Ones that only wait to be archived are listed too, with their Archive and Keep It Open, but not counted.
        var waiting = all.Where(s => (s.NeedsYou || (s.OffersArchive && s.State == "waiting" && !s.Archived)) && !s.IsLink).OrderByDescending(s => s.Updated).ToList();
        var cards = waiting.Select(s => new NeedsYouCardViewModel(Services, s, LoadAsync)).ToList();
        Replace(Cards, cards);
        Replace(Done, all.Where(s => s.PrOutcome is { Asks: true }).Select(s => new DoneCardViewModel(Services, s, s.PrOutcome!, LoadAsync)));
        try
        {
            var factories = await Api.FactoriesAsync(null);
            Replace(Factories, factories.Where(f => f.Questions.Count > 0).Select(f => new FactoryQuestionsRow(f.Id, f.Name, f.Questions.Count)));
        }
        catch (Exception)
        {
            Replace(Factories, []);
        }
        try
        {
            ProposedFacts = (await Api.FactsPendingAsync()).Count;
        }
        catch (Exception)
        {
            ProposedFacts = 0;
        }
        await Task.WhenAll(cards.Select(c => c.LoadAsync()));
        foreach (var empty in Cards.Where(c => !c.HasSomethingToAnswer).ToList()) Cards.Remove(empty);
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand] private void OpenFactory(FactoryQuestionsRow row) => Services.Navigator.OpenSection("factories");
    [RelayCommand] private void OpenProposedFacts() => Services.Navigator.OpenSection("proposedFacts");
}
