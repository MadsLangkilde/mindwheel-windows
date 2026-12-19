using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Knowledge;

namespace MindWheel.ViewModels.Sessions;

/// <summary>
/// One row of the conversation: a message, folded steps, a status or limit line. Messages from someone other than
/// the user (another session, the overview, MindWheel, a factory, voice, a person) sit on the left, folded to a line.
/// </summary>
public sealed partial class ChatRowViewModel(TranscriptRow row) : ObservableObject
{
    public TranscriptRow Row { get; } = row;

    [ObservableProperty] private bool _isExpanded;
    /// <summary>The user's last message while it can be taken back: Cancel and Edit under it.</summary>
    [ObservableProperty] private bool _showsTakeBack;
    /// <summary>It waits for the turn running now (queued) rather than being sent and not started on.</summary>
    [ObservableProperty] private bool _waitsForTurn;
    /// <summary>The session's last error item while the engine can try it again: Try Again under it.</summary>
    [ObservableProperty] private bool _showsRetry;
    /// <summary>Claude couldn't be reached: beside Try Again, the note that it carries on by itself.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RetryTooltip))] private bool _waitsForConnection;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(RetryTitle), nameof(CanRetry))] private bool _isRetrying;
    [ObservableProperty] private bool _isMatch;
    [ObservableProperty] private bool _isCurrentMatch;

    public string Text => Row.Text;
    public bool IsUser => Row.IsUser;
    public bool IsSteps => Row.IsSteps;
    public bool IsStatus => Row.Kind == "status";
    public bool IsLimit => Row.Kind == "limit";
    public bool IsError => Row.Kind == "error";
    public bool IsMessage => Row.Kind == "message";
    /// <summary>Sent by someone else (a session, the app, a person): on the left, folded. The user's words from the terminal or Claude desktop aren't.</summary>
    public bool IsFromSomeoneElse => Row.From is { IsOutside: false };
    /// <summary>Where the user wrote it when not here ("Terminal", "Claude desktop"): their bubble, with "From Terminal" on it.</summary>
    public string? WrittenElsewhere => Row.WrittenElsewhere;
    public string? ElsewhereTooltip => WrittenElsewhere is { } place ? $"You wrote this in {place}, where this session was started" : null;
    public bool IsPending => Row.Pending;
    /// <summary>A question the user dismissed: small and greyed out, condensed, instead of the whole reply.</summary>
    public bool IsDismissed => Row.Dismissed;
    public bool IsBubble => (IsMessage || IsLimit || IsError) && !IsDismissed;
    /// <summary>Web addresses in it are links (a message of the user's, or a reply).</summary>
    /// <summary>Replies are Markdown (emphasis, code, links); the user's own words stay as written, their web addresses links.</summary>
    public IReadOnlyList<TextPiece> Pieces => IsUser ? TextLinks.Split(Row.Text) : MarkdownText.Pieces(Row.Text);

    /// <summary>A message of the user's with long pastes in it: its text and each paste where it was, collapsed to expand.</summary>
    public IReadOnlyList<MessagePartViewModel> Parts => _parts ??= HasPasteParts
        ? PastedText.Segments(Row.Text).Select(s => new MessagePartViewModel(s)).ToList() : [];
    private IReadOnlyList<MessagePartViewModel>? _parts;
    public bool HasPasteParts => IsUser && PastedText.HasBlocks(Row.Text);
    public bool ShowsParts => ShowsFull && HasPasteParts;
    public bool ShowsPlainText => ShowsFull && !HasPasteParts;
    public const string DismissedTitle = "You dismissed this question";
    public const string WaitingTitle = "Waiting for this turn to end";
    public const string TakeBackTitle = "Cancel and Edit";
    public const string TryAgainTitle = "Try Again";
    public const string RetryingTitle = "Trying Again…";
    public string RetryTitle => IsRetrying ? RetryingTitle : TryAgainTitle;
    public bool CanRetry => !IsRetrying;
    public string RetryTooltip => WaitsForConnection ? "Carry on where it was" : "Send your last message again";
    public const string TakeBackTooltip = "Take this message back (Esc): it returns to the box below to change. If Claude has started on it, it stops.";
    public string RoleTitle => Row.From is { } f ? CrewMessage.KindTitle(f, Row.Spoken) : IsUser ? (Row.Spoken ? "You, out loud" : "You") : Row.Role == "assistant" ? "Claude" : "";
    public string SenderGlyph => Row.From is { } f ? f.IsOutside ? CrewMessage.OutsideGlyph(f.Name) : CrewMessage.Glyph(f.Kind) : "";
    public string FoldedText => CrewMessage.Preview(Row.Text);
    public bool ShowsFull => !IsFromSomeoneElse || IsExpanded;
    public bool ShowsFolded => IsFromSomeoneElse && !IsExpanded;
    public string? Day => Row.Day;
    public string? Time => Row.Time;
    public string StepsTitle => Row.StepsTitle;
    public IReadOnlyList<ToolStep> Steps => Row.Steps;
    public bool HasPreviews => Row.Previews is not null;
    public string PreviewsTitle => Row.Previews?.ButtonTitle ?? "";
    /// <summary>Pages the reply asks to see: each opens in the app's own browser to share (<c>session.capture</c>).</summary>
    public IReadOnlyList<string> Captures => Row.Captures;
    public bool HasCaptures => Row.Captures.Count > 0;
    public const string CaptureTitle = "Open and share with MindWheel";

    /// <summary>The options of a reply that is history, the picked ones marked.</summary>
    public IReadOnlyList<string> PastOptions => Row.Options.Select(o => Row.Picks.Contains(o) ? "✓ " + o : "· " + o).ToList();
    public bool HasPastOptions => Row.Options.Count > 0 && !HasChoices;

    /// <summary>The question the session waits on, when this is its reply: its options as buttons under it.</summary>
    public IReadOnlyList<ChoiceOptionViewModel> Choices { get; private set; } = [];
    public bool IsMultiChoice { get; private set; }
    public bool HasChoices => Choices.Count > 0;
    public bool CanSendChoices => IsMultiChoice && Choices.Any(c => c.IsSelected);

    public void Ask(IReadOnlyList<ChoiceOptionViewModel> choices, bool multi)
    {
        Choices = choices;
        IsMultiChoice = multi;
        foreach (var c in choices) c.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanSendChoices));
    }

    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowsFull));
        OnPropertyChanged(nameof(ShowsFolded));
        OnPropertyChanged(nameof(ShowsParts));
        OnPropertyChanged(nameof(ShowsPlainText));
    }

    [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;
}

/// <summary>
/// A part of a message: text as written, or a long paste shown where it was pasted as a pill (the paste icon, "Pasted
/// text · 23 lines", its first line faded) that a click opens in place, with Collapse and Copy.
/// </summary>
public sealed partial class MessagePartViewModel(PasteSegment segment) : ObservableObject
{
    public PasteSegment Segment { get; } = segment;
    public string Text => Segment.Text;
    public IReadOnlyList<TextPiece> Pieces => IsPaste ? [] : TextLinks.Split(Segment.Text);
    public bool IsPaste => Segment.IsPaste;
    public bool IsText => !IsPaste;
    public string Label => Segment.Label;
    public string FirstLine => Segment.FirstLine;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsPill), nameof(ShowsOpen))] private bool _isOpen;
    public bool ShowsPill => IsPaste && !IsOpen;
    public bool ShowsOpen => IsPaste && IsOpen;

    public const string CollapseTitle = "Collapse";
    public const string CopyTitle = "Copy";

    [RelayCommand] private void Expand() => IsOpen = true;
    [RelayCommand] private void Collapse() => IsOpen = false;
}

/// <summary>An option of the question the session waits on; several can be ticked in a multi question.</summary>
public sealed partial class ChoiceOptionViewModel(string option) : ObservableObject
{
    public string Option { get; } = option;
    public string Label => ChoiceBlocks.Label(Option);
    public bool Recommended => ChoiceBlocks.IsRecommended(Option);
    [ObservableProperty] private bool _isSelected;
}

/// <summary>An option of what a background session waits for in Claude Code, answered by its index.</summary>
public sealed partial class BackgroundOptionViewModel(int index, string label) : ObservableObject
{
    public int Index { get; } = index;
    public string Label { get; } = label;
    [ObservableProperty] private bool _isEnabled = true;
}

/// <summary>
/// One session's conversation. Keeps in step with <c>session.changed</c> and <c>since</c>. Its actions (stop, allow,
/// strategy, test, archive…) live in the session header, never on the rows of a session list; Try Again sits under
/// its last error.
/// </summary>
public sealed partial class ChatViewModel : PageViewModel
{
    private readonly ChatLog _log = new();
    private bool _fetching;
    private bool _again;
    private IReadOnlyList<SkillInfo>? _skills;
    private IReadOnlyList<int> _matches = [];
    private IReadOnlyList<Strategy> _strategyList = [];

    public ChatViewModel(AppServices services, string sessionId, string title = "Session", string space = "plan") : base(services, title)
    {
        SessionId = sessionId;
        _space = space;
        On("session.changed", e =>
        {
            if (e.Data.Text("id") != SessionId) return;
            if (e.Data.Bool("busy") is { } b) Busy = b;
            if (e.Data.Str("state") is { } s) State = s;
            _ = FetchAsync();
        });
        On("skills.changed", _ => _skills = null);
        Services.Usage.PropertyChanged += OnUsage;
    }

    public string SessionId { get; }
    public ObservableCollection<ChatItem> Items { get; } = [];
    public ObservableCollection<ChatRowViewModel> Rows { get; } = [];
    public ObservableCollection<StrategyChoice> Strategies { get; } = [];
    public ObservableCollection<ChoiceOptionViewModel> Choices { get; } = [];
    public ObservableCollection<ChoiceOptionViewModel> AskOptions { get; } = [];
    public ObservableCollection<BackgroundOptionViewModel> BackgroundOptions { get; } = [];
    public ObservableCollection<SuggestionCardViewModel> Suggestions { get; } = [];
    public ObservableCollection<string> Denials { get; } = [];
    public ObservableCollection<SkillInfo> SkillMatches { get; } = [];
    public ObservableCollection<TestTarget> TestTargets { get; } = [];
    /// <summary>Long pastes waiting above the box as chips; they go after what was typed.</summary>
    /// <summary>Long pastes in the box, each standing there as its token (<c>Pastes[0]</c> is #1).</summary>
    public ObservableCollection<PastedText> Pastes { get; } = [];

    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _state = "";
    [ObservableProperty] private string _draft = "";
    [ObservableProperty] private string _space;
    [ObservableProperty] private SessionInfo? _session;
    [ObservableProperty] private bool _isMultiChoice;
    [ObservableProperty] private bool _isStrategyChoice;
    [ObservableProperty] private string _findText = "";
    [ObservableProperty] private bool _isFinding;
    [ObservableProperty] private int _currentMatch = -1;
    [ObservableProperty] private bool _isDelivering;
    [ObservableProperty] private Delivery? _failedBuild;
    /// <summary>Try Again was clicked and <c>session.retry</c> hasn't come back yet.</summary>
    [ObservableProperty] private bool _isRetrying;
    /// <summary>"Waiting on you" in the overview session and in a lead; null in other sessions.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowsWaiting))] private WaitingPanelViewModel? _waiting;

    public bool ShowsWaiting => Waiting?.IsShown == true;

    /// <summary>
    /// The view should go to the end of the conversation wherever it is: the user's own message arrived (typed, an
    /// option, Approve, or from the terminal), or a turn it started began. A turn starting otherwise never asks for
    /// it: the view follows only while at the end, and the working indicator is no news below.
    /// </summary>
    public event EventHandler? EndWanted;
    private string? _lastUsers;

    /// <summary>The last item that says something: not a status line or a step. An answer picked from a reply's options is one, though its row is folded into the reply.</summary>
    private ChatItem? LastSaid => Items.LastOrDefault(i => i.Role is not ("status" or "tool"));

    private static bool IsTheUsers(ChatItem? item) => item is { Role: "user" } && (item.From is null || item.From.IsOutside);

    /// <summary>Where it is in its work: a quiet line under the header (not in the overview session).</summary>
    public SessionProgressViewModel Progress { get; } = new();

    public string StateTitle => Session is { } s && s.State == State ? SessionGroups.StateTitle(s) : SessionGroups.StateTitle(State);
    public bool NeedsYou => State is "waiting" or "blocked" && Session?.QuestionLeftBehind != true;
    public bool IsBlocked => State == "blocked";
    public bool IsPlan => Space != "build";
    public bool IsBuild => Space == "build";
    public bool IsWorking => Busy || State == "working";
    public override bool IsEmpty => Items.Count == 0;
    public override string EmptyText => "No messages yet. Write the first one below.";
    public string Placeholder => Items.Count == 0 ? "Describe the task, or type / for a skill…" : "Reply…";

    public bool HasChoices => Choices.Count > 0;
    public bool CanSendChoices => IsMultiChoice && Choices.Any(c => c.IsSelected);
    public bool CanDismissQuestion => (HasChoices || HasAsk || State == "waiting") && !IsBlocked && !HasArchiveAsk && Services.Has("dismissQuestion");

    /// <summary>It thinks its work is done and asks to be archived; nothing is archived until the user says so.</summary>
    public bool HasArchiveAsk => Session?.AsksArchive == true && !IsArchived;
    public const string ArchiveAskTitle = "Archive this session?";
    public const string ArchiveAskText = "It thinks its work is done. Nothing is archived until you say so.";

    /// <summary>It asks to have folders trusted in Claude Code: Trust or Not Now (<c>session.trust</c>).</summary>
    public bool HasTrustAsk => Session?.TrustAsk is not null;
    public string TrustAskTitle => Session?.TrustAsk?.Title ?? "";
    public IReadOnlyList<string> TrustAskFolders => Session?.TrustAsk?.Folders.Select(TrustAsk.Tilde).ToList() ?? [];
    public string TrustAskCaption => Session?.TrustAsk?.Caption ?? "";
    public const string TrustNeedsNewerMac = "Update MindWheel on the Mac to answer this here.";

    /// <summary>It asks whether to move its work item on the board: a card above the conversation (<c>session.tracker</c>).</summary>
    public TrackerAskViewModel? TrackerAsk { get; private set; }
    public bool HasTrackerAsk => TrackerAsk is not null;

    private void UpdateTrackerAsk()
    {
        var ask = Session?.Archived == true ? null : Session?.TrackerAsk;
        if (ask?.Key == TrackerAsk?.Ask.Key && ask?.Current == TrackerAsk?.Ask.Current) return;
        TrackerAsk = ask is null ? null : new TrackerAskViewModel(Services, SessionId, ask, () => LoadAsync());
        Notify(nameof(TrackerAsk), nameof(HasTrackerAsk));
    }

    public bool HasAsk => Session?.Asks is not null;
    public string AskQuestion => Session?.Asks?.Question ?? "";

    public bool HasDenials => Denials.Count > 0;
    public bool HasSuggestions => Suggestions.Count > 0 && Session?.Incognito != true;
    public bool CanAddAllSuggestions => Suggestions.Count > 1;

    /// <summary>"n waiting": messages sent while it works go together when the turn ends.</summary>
    public string? QueuedText => Session?.Queued switch
    {
        null or <= 0 => null,
        1 => "1 message waiting: it goes when Claude is done with this turn.",
        var n => $"{n} messages waiting: they go together when Claude is done with this turn.",
    };

    public bool IsIncognito => Session?.Incognito == true;
    /// <summary>The switch before anything is written; afterwards an incognito session keeps a quiet line.</summary>
    public bool ShowsIncognitoSwitch => Items.Count == 0 && !IsBackground && Session?.Keeping is null or "undecided" or "incognito";
    public string IncognitoCaption => IsIncognito
        ? "Not saved, nothing from it goes into the knowledge base, and it's gone when you close MindWheel."
        : "Saved with the first message. Leave it empty and it goes.";
    public bool ShowsIncognitoLine => IsIncognito && Items.Count > 0;
    public const string IncognitoLine = "Incognito: not saved, nothing from it goes into the knowledge base, and it's gone when you close MindWheel.";

    public PrOutcome? PrOffer => Session?.PrOutcome is { Asks: true } p ? p : null;
    public bool HasPrOffer => PrOffer is not null;
    public bool PrOfferCleansUp => PrOffer?.CleanUp == true;

    /// <summary>Its pull request on the web: "Open Pull Request in Browser" heads the Session menu while there is one.</summary>
    public string? PrUrl => Session?.PrUrl;
    public bool HasPrUrl => PrUrl is not null;
    [RelayCommand] private void OpenPullRequest() { if (PrUrl is { } url) Services.Navigator.OpenUrl(url); }

    /// <summary>"Comments (n)" in the header while its pull request has open threads; its comments shown above the conversation.</summary>
    public SessionCommentsViewModel? Comments { get; private set; }
    public bool HasComments => Comments?.IsShown == true;
    public bool ShowsComments => Comments?.IsOpen == true;

    private void UpdateComments()
    {
        if (Session is not { } s || !SessionCommentsViewModel.Applies(s))
        {
            SetComments(null);
            return;
        }
        if (Comments is { } c)
        {
            c.Update(s);
            return;
        }
        var comments = new SessionCommentsViewModel(Services, s);
        SetComments(comments);
        _ = comments.LoadAsync();
    }

    private void SetComments(SessionCommentsViewModel? comments)
    {
        if (ReferenceEquals(Comments, comments)) return;
        if (Comments is { } old)
        {
            old.PropertyChanged -= OnCommentsPropertyChanged;
            old.Dispose();
        }
        Comments = comments;
        if (comments is not null) comments.PropertyChanged += OnCommentsPropertyChanged;
        Notify(nameof(Comments), nameof(HasComments), nameof(ShowsComments));
    }

    private void OnCommentsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionCommentsViewModel.IsShown) or nameof(SessionCommentsViewModel.Pr)) OnPropertyChanged(nameof(HasComments));
        if (e.PropertyName == nameof(SessionCommentsViewModel.IsOpen)) OnPropertyChanged(nameof(ShowsComments));
    }

    public bool IsArchived => Session?.Archived == true;
    public string? LandingTitle => Session?.Landing is { IsKnown: true, Title.Length: > 0 } l ? l.Title : null;
    public string? LandingDetail => LandingTitle is null ? null : Session?.Landing?.Detail;
    public string? FactoryLine => Session?.Factory is { } f ? $"From the factory “{f.Name}”" + (f.WorkItem is { } w ? $" · #{w}" : "") : null;

    /// <summary>Claude Code runs it in the background and its lead talks to it: a card above the message box says so;
    /// what the user writes goes to it too (the Mac types it in).</summary>
    public bool IsBackground => Session?.Background is not null;
    public bool ShowsComposer => true;
    public bool CanStopBackground => IsBackground && State != "stopped";
    /// <summary>What it waits for in Claude Code while blocked: shown with a button per option instead of the plain note.</summary>
    public BackgroundPrompt? BackgroundPrompt => IsBlocked ? Session?.Background?.Prompt : null;
    public bool HasBackgroundPrompt => BackgroundPrompt is not null;
    public bool ShowsBackgroundNote => IsBackground && !HasBackgroundPrompt;
    public bool BackgroundPromptIsPermission => BackgroundPrompt?.Permission == true;
    public string BackgroundPromptCaption => BackgroundPromptIsPermission ? "It asks for your permission" : "It asks you";
    public string BackgroundPromptTitle => BackgroundPrompt?.Title ?? "";
    public bool HasBackgroundPromptTitle => BackgroundPromptTitle.Length > 0;
    public string BackgroundPromptDetail => BackgroundPrompt?.Detail ?? "";
    public bool HasBackgroundPromptDetail => BackgroundPromptDetail.Length > 0;
    /// <summary>A permission's command or file, shown in a monospaced box; a question's detail shows as plain text.</summary>
    public bool HasBackgroundPermissionDetail => HasBackgroundPromptDetail && BackgroundPromptIsPermission;
    public bool HasBackgroundQuestionDetail => HasBackgroundPromptDetail && !BackgroundPromptIsPermission;
    public string? BackgroundText => !IsBackground ? null : IsBlocked
        ? $"It finished and waits for a reply. Write it below. Claude Code runs this session in the background, and {LeadName} talks to it too."
        : $"Claude Code runs this session in the background, and {LeadName} talks to it. What you write below goes to it too.";
    /// <summary>A session's title by id, from the list the chat is shown beside (for a background session's lead).</summary>
    public Func<string, string?>? SessionTitle { get; set; }
    /// <summary>The Back link above the chat: to the list beside it, or, opened on its own, to the screen it was opened from.</summary>
    public string BackTitle { get; set; } = "Back to sessions";
    private string LeadName => Session?.Lead is { } lead && SessionTitle?.Invoke(lead) is { Length: > 0 } t ? $"“{t}”" : "the session that started it";

    public bool IsLimited => Services.Usage.Limited;
    public string? LimitLine => IsLimited ? Services.Usage.ComposerLine(Session?.LimitStopped == true) : null;
    public bool CanSend => !IsLimited;

    public bool ShowsSkills => SkillMatches.Count > 0;
    public string FindSummary => FindText.Trim().Length == 0 ? "" : _matches.Count == 0 ? "No matches" : $"{CurrentMatch + 1} of {_matches.Count}";
    public bool HasTestTargets => TestTargets.Count > 0;
    public string TestTitle => IsDelivering ? "Delivering…" : "Test";

    private void OnUsage(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(UsageState.Usage)) return;
        Notify(nameof(IsLimited), nameof(LimitLine), nameof(CanSend));
    }

    partial void OnStateChanged(string value)
    {
        Notify(nameof(StateTitle), nameof(NeedsYou), nameof(IsBlocked), nameof(IsWorking), nameof(CanDismissQuestion),
            nameof(CanStopBackground), nameof(BackgroundText), nameof(BackgroundPrompt), nameof(HasBackgroundPrompt), nameof(ShowsBackgroundNote),
            nameof(BackgroundPromptTitle), nameof(HasBackgroundPromptTitle), nameof(BackgroundPromptDetail), nameof(HasBackgroundPromptDetail),
            nameof(BackgroundPromptIsPermission), nameof(BackgroundPromptCaption), nameof(HasBackgroundPermissionDetail), nameof(HasBackgroundQuestionDetail));
        UpdateBackgroundOptions();
    }

    partial void OnBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsWorking));
        UpdateProgress();
        if (value && IsTheUsers(LastSaid)) EndWanted?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateProgress() => Progress.Update(Session?.Role == "overseer" ? null : Session?.Progress, Busy);
    partial void OnSpaceChanged(string value)
    {
        Notify(nameof(IsPlan), nameof(IsBuild));
        UpdateWaiting();
    }
    partial void OnIsDeliveringChanged(bool value) => OnPropertyChanged(nameof(TestTitle));
    partial void OnIsRetryingChanged(bool value) => OfferRetry();

    partial void OnSessionChanged(SessionInfo? value)
    {
        Notify(nameof(NeedsYou), nameof(CanTakeBack), nameof(HasAsk), nameof(AskQuestion), nameof(QueuedText), nameof(IsIncognito),
            nameof(ShowsIncognitoSwitch), nameof(IncognitoCaption), nameof(ShowsIncognitoLine), nameof(PrOffer), nameof(HasPrOffer), nameof(PrOfferCleansUp), nameof(PrUrl), nameof(HasPrUrl),
            nameof(ForeignFolder), nameof(HasForeignFolder), nameof(FolderName), nameof(FolderLine), nameof(AddFolderTooltip), nameof(NeverFolderTooltip), nameof(HasFolderScope), nameof(AddToScopeText),
            nameof(IsArchived), nameof(HasArchiveAsk), nameof(HasTrustAsk), nameof(TrustAskTitle), nameof(TrustAskFolders), nameof(TrustAskCaption), nameof(LandingTitle), nameof(LandingDetail), nameof(FactoryLine), nameof(LimitLine), nameof(HasSuggestions), nameof(CanDismissQuestion),
            nameof(IsBackground), nameof(ShowsComposer), nameof(CanStopBackground), nameof(BackgroundText), nameof(BackgroundPrompt), nameof(HasBackgroundPrompt), nameof(ShowsBackgroundNote),
            nameof(BackgroundPromptTitle), nameof(HasBackgroundPromptTitle), nameof(BackgroundPromptDetail), nameof(HasBackgroundPromptDetail),
            nameof(BackgroundPromptIsPermission), nameof(BackgroundPromptCaption), nameof(HasBackgroundPermissionDetail), nameof(HasBackgroundQuestionDetail));
        UpdateBackgroundOptions();
        UpdateWaiting();
        UpdateProgress();
        UpdateTrackerAsk();
        UpdateComments();
    }

    private void UpdateWaiting()
    {
        if (Session is not { } s || !WaitingPanelViewModel.Shows(s.Role, Space))
        {
            Waiting = null;
            return;
        }
        if (Waiting?.Host.Id == s.Id) return;
        var panel = new WaitingPanelViewModel(Services, s);
        panel.PropertyChanged += OnWaitingPropertyChanged;
        Waiting = panel;
        _ = panel.LoadAsync();
    }

    private void OnWaitingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WaitingPanelViewModel.IsShown)) OnPropertyChanged(nameof(ShowsWaiting));
    }

    partial void OnWaitingChanged(WaitingPanelViewModel? oldValue, WaitingPanelViewModel? newValue)
    {
        if (oldValue is null) return;
        oldValue.PropertyChanged -= OnWaitingPropertyChanged;
        oldValue.Dispose();
    }

    private void UpdateBackgroundOptions()
    {
        var options = BackgroundPrompt?.Options ?? [];
        if (BackgroundOptions.Select(o => o.Label).SequenceEqual(options)) return;
        Replace(BackgroundOptions, options.Select((o, i) => new BackgroundOptionViewModel(i, o)));
    }

    partial void OnDraftChanged(string value) => UpdateSkills();
    partial void OnFindTextChanged(string value) => Find(0);
    partial void OnCurrentMatchChanged(int value) => OnPropertyChanged(nameof(FindSummary));

    private void Notify(params string[] names)
    {
        foreach (var n in names) OnPropertyChanged(n);
    }

    protected override async Task LoadCoreAsync()
    {
        _log.Reset();
        await FetchCoreAsync(0);
    }

    private async Task FetchAsync()
    {
        if (_fetching)
        {
            _again = true;
            return;
        }
        _fetching = true;
        try
        {
            do
            {
                _again = false;
                await FetchCoreAsync(_log.Since);
            } while (_again);
        }
        catch (Exception e)
        {
            Error = e.UserMessage();
        }
        finally
        {
            _fetching = false;
        }
    }

    private async Task FetchCoreAsync(int since)
    {
        var r = await Api.SessionGetAsync(SessionId, since);
        if (_log.Apply(r, since))
        {
            _log.Reset();
            _log.Apply(await Api.SessionGetAsync(SessionId, 0), 0);
        }
        if (_log.Title is { } t) Title = t;
        Busy = _log.Busy;
        State = _log.State;
        Session = _log.Session;
        if (r.Obj("session")?.Str("space") is { } space) Space = space;
        Show();
    }

    private void Show()
    {
        var items = _log.Items;
        Replace(Items, items);
        var question = TranscriptRows.OpenQuestion(items, Session);
        IsMultiChoice = question?.Choices.Multi == true;
        IsStrategyChoice = question?.Choices.IsStrategy == true;
        Replace(Choices, question?.Choices.Options.Select(o => new ChoiceOptionViewModel(o)) ?? []);
        foreach (var c in Choices) c.PropertyChanged += (_, _) => OnPropertyChanged(nameof(CanSendChoices));
        var expanded = Rows.Where(r => r.IsExpanded).Select(r => r.Row.Index).ToHashSet();
        var rows = TranscriptRows.Build(items, Services.Time.GetUtcNow()).Select(r => new ChatRowViewModel(r) { IsExpanded = expanded.Contains(r.Index) }).ToList();
        if (question is not null && rows.FirstOrDefault(r => r.IsMessage && r.Row.Index == question.Index) is { } asking) asking.Ask(Choices.ToList(), IsMultiChoice);
        Replace(Rows, rows);
        var users = Items.Count > 0 && IsTheUsers(Items[^1]) ? $"{Items.Count - 1}\n{Items[^1].Text}" : null;
        if (users != _lastUsers)
        {
            _lastUsers = users;
            if (users is not null) EndWanted?.Invoke(this, EventArgs.Empty);
        }
        if (CanTakeBack && Rows.LastOrDefault(r => r.IsUser && r.IsMessage && r.WrittenElsewhere is null) is { } last)
        {
            last.ShowsTakeBack = true;
            last.WaitsForTurn = Session?.Queued > 0;
        }
        OfferRetry();
        Replace(AskOptions, (Session?.Asks?.Options ?? []).Select(o => new ChoiceOptionViewModel(o)));
        Replace(Denials, IsBlocked ? _log.Denials : []);
        SuggestionCardViewModel.Sync(Suggestions, Session?.Incognito == true ? [] : _log.Suggestions,
            x => new SuggestionCardViewModel(x, (c, add) => DecideSuggestionsAsync([c], add), Services.Navigator.OpenEntry, Services.Brain));
        Notify(nameof(IsEmpty), nameof(Placeholder), nameof(HasChoices), nameof(CanSendChoices), nameof(HasDenials), nameof(HasSuggestions),
            nameof(CanAddAllSuggestions), nameof(ShowsIncognitoSwitch), nameof(ShowsIncognitoLine), nameof(CanDismissQuestion));
        Find(Math.Max(0, CurrentMatch));
    }

    /// <summary>
    /// Try Again under the last error item while the engine says it can be retried (<c>canRetry</c>), and while a
    /// click on it is on its way; when Claude couldn't be reached (<c>connectionLost</c>), with the note that it
    /// carries on by itself. Engines without the <c>retry</c> feature keep it in the Session menu instead.
    /// </summary>
    private void OfferRetry()
    {
        if (Rows.LastOrDefault(r => r.IsError) is not { } failed) return;
        failed.ShowsRetry = Session?.CanRetry == true || IsRetrying;
        failed.WaitsForConnection = Session?.ConnectionLost == true;
        failed.IsRetrying = IsRetrying;
    }

    public bool RetryInMenu => !Services.Has("retry");

    // MARK: Sending

    [RelayCommand]
    private async Task SendAsync()
    {
        var draft = Draft;
        var pastes = Pastes.ToList();
        var text = PastedText.Message(draft, pastes);
        if (text.Length == 0) return;
        if (IsLimited)
        {
            Services.Notices.Show(LimitLine ?? "The usage limit is reached.", NoticeKind.Problem);
            return;
        }
        Draft = "";
        Replace(Pastes, []);
        if (await SendTextAsync(text, restoreDraft: false)) return;
        Draft = draft;
        Replace(Pastes, pastes);
    }

    /// <summary>
    /// Text pasted into the box: a long one (8 lines or more, or 800 characters or more) is kept aside and stands in the
    /// box as a token, <c>[Pasted text #1 · 23 lines]</c>, to put at the cursor; it is sent in its place. Null when the
    /// text goes in as it is.
    /// </summary>
    public string? TakePaste(string text)
    {
        if (!PastedText.IsLong(text)) return null;
        var paste = new PastedText(text);
        Pastes.Add(paste);
        return paste.Token(Pastes.Count);
    }

    private async Task<bool> SendTextAsync(string text, bool restoreDraft)
    {
        _log.AddPending(text);
        Show();
        try
        {
            await Api.SessionSendAsync(SessionId, text);
            Busy = true;
            Replace(Choices, []);
            OnPropertyChanged(nameof(HasChoices));
            return true;
        }
        catch (Exception e)
        {
            _log.DropPending(text);
            if (restoreDraft) Draft = text;
            Show();
            Services.Notices.Problem(e);
            return false;
        }
    }

    /// <summary>A click on an option: sends it at once, or ticks it in a multi question.</summary>
    [RelayCommand]
    private async Task PickAsync(ChoiceOptionViewModel option)
    {
        if (IsMultiChoice)
        {
            option.IsSelected = !option.IsSelected;
            return;
        }
        var text = IsStrategyChoice
            ? ChoiceBlocks.StrategyAnswer(option.Label, await StrategyTitleAsync(option.Label))
            : option.Label;
        await SendTextAsync(text, restoreDraft: false);
    }

    [RelayCommand]
    private Task SendChoicesAsync() =>
        Choices.Any(c => c.IsSelected) ? SendTextAsync(ChoiceBlocks.Answer(Choices.Where(c => c.IsSelected).Select(c => c.Option)), restoreDraft: false) : Task.CompletedTask;

    /// <summary>An option of the question it put to the overview session; typed text answers it too.</summary>
    [RelayCommand] private Task AnswerAskAsync(ChoiceOptionViewModel option) => SendTextAsync(option.Label, restoreDraft: false);

    private async Task<string?> StrategyTitleAsync(string slug)
    {
        try
        {
            if (_strategyList.Count == 0) _strategyList = (await Api.DataAsync("strategies.list")).Objects("strategies").Select(Strategy.Parse).ToList();
        }
        catch (Exception)
        {
            return null;
        }
        return _strategyList.FirstOrDefault(s => s.Slug == slug)?.Title;
    }

    /// <summary>The cross on a stuck question: it no longer waits for the user.</summary>
    /// <summary>Archive (true) or Keep It Open (false), for a session that asks to be archived.</summary>
    [RelayCommand]
    private async Task AnswerArchiveAsync(bool archive)
    {
        try
        {
            var (answered, archived) = await Api.ArchiveAnswerAsync(SessionId, archive);
            if (!answered) Services.Notices.Show("It no longer asks to be archived.");
            else if (archived) Services.Notices.Show("Archived.", NoticeKind.Success);
            await LoadAsync();
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    /// <summary>Trust (true) or Not Now (false), for a session that asks to have folders trusted in Claude Code.</summary>
    [RelayCommand]
    private async Task AnswerTrustAsync(bool trust)
    {
        try
        {
            await Api.TrustAnswerAsync(SessionId, trust);
            await LoadAsync();
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            Services.Notices.Show(TrustNeedsNewerMac, NoticeKind.Problem);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    /// <summary>
    /// Picks an option of what a background session waits for in Claude Code. The options stay disabled while it runs;
    /// <c>gone</c> (it no longer waits for it) just reloads.
    /// </summary>
    [RelayCommand]
    private async Task AnswerBackgroundAsync(BackgroundOptionViewModel option)
    {
        foreach (var o in BackgroundOptions) o.IsEnabled = false;
        try
        {
            await Api.BackgroundAnswerAsync(SessionId, option.Index);
            await LoadAsync();
        }
        catch (RemoteException e) when (e.Code == "gone")
        {
            await LoadAsync();
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            Services.Notices.Show(TrustNeedsNewerMac, NoticeKind.Problem);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
        finally
        {
            foreach (var o in BackgroundOptions) o.IsEnabled = true;
        }
    }

    /// <summary>Esc in the session: closes the find bar first. Returns whether it did something.</summary>
    /// <summary>Esc in the session: closes the find bar when it is open, else takes back the last message when it can.</summary>
    public bool Escape()
    {
        if (IsFinding)
        {
            ToggleFind();
            return true;
        }
        if (!CanTakeBack) return false;
        _ = TakeBackAsync();
        return true;
    }

    /// <summary>The user's last message can still be taken back (queued, or sent and not started on).</summary>
    public bool CanTakeBack => Session?.CanTakeBack == true;

    /// <summary>The message box should take the focus (after Cancel and Edit).</summary>
    public event Action? ComposerFocusRequested;

    /// <summary>Cancel and Edit: the last message comes back into the box, before anything typed since.</summary>
    [RelayCommand]
    private async Task TakeBackAsync()
    {
        try
        {
            var (taken, text) = await Api.CancelMessageAsync(SessionId);
            if (!taken)
            {
                Services.Notices.Show("It can't be taken back any more: Claude has it.");
                await LoadAsync();
                return;
            }
            var (back, pastes) = PastedText.Tokenize(text, Pastes.Count + 1);
            foreach (var p in pastes) Pastes.Add(p);
            Draft = Draft.Trim().Length == 0 ? back : $"{back}\n\n{Draft}";
            ComposerFocusRequested?.Invoke();
            await LoadAsync();
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task DismissQuestionAsync()
    {
        try
        {
            if (!await Api.DismissQuestionAsync(SessionId)) Services.Notices.Show("Nothing waited for you there.");
            await FetchCoreAsync(_log.Since);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private void OpenPreviews(ChatRowViewModel row)
    {
        if (row.Row.Previews is { } p) Services.Navigator.OpenPreview(p.Id, "index.html", "Options");
    }

    /// <summary>A page a reply's capture block asks for, in the app's own browser to sign in and share.</summary>
    [RelayCommand] private void OpenCapture(string url) => Services.Navigator.OpenCapture(SessionId, url);

    // MARK: Suggestions, keeping, the pull request's outcome

    [RelayCommand] private Task AddAllSuggestionsAsync() => DecideSuggestionsAsync(Suggestions.ToList(), true);
    [RelayCommand] private Task DismissAllSuggestionsAsync() => DecideSuggestionsAsync(Suggestions.ToList(), false);

    private async Task DecideSuggestionsAsync(IReadOnlyList<SuggestionCardViewModel> list, bool add)
    {
        if (!await SuggestionCardViewModel.DecideAsync(list, add, Services, (work, done) => Try(work, done))) return;
        foreach (var c in list) Suggestions.Remove(c);
        Notify(nameof(HasSuggestions), nameof(CanAddAllSuggestions));
    }

    [RelayCommand]
    private async Task SetIncognitoAsync(bool on)
    {
        if (await Try(() => Api.SessionKeepingAsync(SessionId, on ? "incognito" : "saved")))
            Session = (Session ?? new SessionInfo(SessionId, Title, Space, "", State, Busy, 0, 0)) with { Keeping = on ? "incognito" : "saved" };
    }

    /// <summary>Keep, archive, or archive and clean up after its pull request merged or closed.</summary>
    [RelayCommand]
    private async Task AnswerPrAsync(string answer)
    {
        try
        {
            var (text, _) = await Api.PrAnswerAsync(SessionId, answer);
            if (text.Length > 0) Services.Notices.Show(text, NoticeKind.Success);
            await FetchCoreAsync(_log.Since);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    // MARK: Find

    [RelayCommand]
    private void ToggleFind()
    {
        IsFinding = !IsFinding;
        if (!IsFinding) FindText = "";
    }

    [RelayCommand] private void FindNext() => Find(_matches.Count == 0 ? -1 : (CurrentMatch + 1) % _matches.Count);
    [RelayCommand] private void FindPrevious() => Find(_matches.Count == 0 ? -1 : (CurrentMatch - 1 + _matches.Count) % _matches.Count);

    /// <summary>The row of the current match, for the page to scroll to.</summary>
    public ChatRowViewModel? CurrentMatchRow => CurrentMatch >= 0 && CurrentMatch < _matches.Count ? Rows[_matches[CurrentMatch]] : null;

    private void Find(int index)
    {
        _matches = TranscriptRows.Find(Rows.Select(r => r.Row).ToList(), FindText);
        var hits = _matches.ToHashSet();
        for (var i = 0; i < Rows.Count; i++) Rows[i].IsMatch = hits.Contains(i);
        CurrentMatch = _matches.Count == 0 ? -1 : Math.Clamp(index, 0, _matches.Count - 1);
        for (var i = 0; i < Rows.Count; i++)
        {
            var current = CurrentMatch >= 0 && _matches[CurrentMatch] == i;
            Rows[i].IsCurrentMatch = current;
            if (current && Rows[i].IsFromSomeoneElse) Rows[i].IsExpanded = true;
        }
        Notify(nameof(FindSummary), nameof(CurrentMatchRow));
    }

    // MARK: Skills: typing / lists them

    private void UpdateSkills()
    {
        var d = Draft;
        if (!d.StartsWith('/') || d.Contains(' ') || d.Contains('\n'))
        {
            if (SkillMatches.Count > 0) Replace(SkillMatches, []);
            OnPropertyChanged(nameof(ShowsSkills));
            return;
        }
        if (_skills is null)
        {
            _ = LoadSkillsAsync();
            return;
        }
        Replace(SkillMatches, SkillInfo.Matches(_skills, d[1..]).Take(30));
        OnPropertyChanged(nameof(ShowsSkills));
    }

    private async Task LoadSkillsAsync()
    {
        try
        {
            _skills = await Api.SkillsAsync(SessionId, Scope);
        }
        catch (Exception)
        {
            _skills = [];
        }
        UpdateSkills();
    }

    [RelayCommand]
    private void PickSkill(SkillInfo skill)
    {
        Draft = skill.Command + " ";
        Replace(SkillMatches, []);
        OnPropertyChanged(nameof(ShowsSkills));
    }

    // MARK: Header actions

    [RelayCommand]
    private async Task StopAsync()
    {
        try
        {
            await Api.SessionStopAsync(SessionId);
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            await RunActionAsync("session.stop", Wire.Of(("id", SessionId)), reload: false);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    /// <summary>A background session opens in a terminal with Claude Code's attach command, where the user can write to it.</summary>
    [RelayCommand]
    private void OpenInTerminal()
    {
        if (Session?.Background is not { } b) return;
        if (Services.Terminal is not { } terminal)
        {
            Services.Notices.Show($"To write to it yourself, run {b.Attach} in a terminal.");
            return;
        }
        try
        {
            terminal.Run(b.Attach);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task RetryAsync()
    {
        if (IsRetrying) return;
        IsRetrying = true;
        try
        {
            if ((await RunActionAsync("session.retry", Wire.Of(("id", SessionId)), reload: false))?.Ok == true) await FetchAsync();
        }
        finally
        {
            IsRetrying = false;
        }
    }

    [RelayCommand] private Task AllowAsync() => RunActionAsync("session.allow", Wire.Of(("id", SessionId)), reload: false);
    /// <summary>Allows it in this session and every session from now on (<c>session.allow_always</c>); Settings lists them.</summary>
    [RelayCommand] private Task AllowAlwaysAsync() => RunActionAsync("session.allow_always", Wire.Of(("id", SessionId)), reload: false);
    /// <summary>The refusal isn't needed: it stops waiting on the user (it stays through replies otherwise).</summary>
    [RelayCommand] private Task DismissDenialsAsync() => RunActionAsync("session.dismiss_denials", Wire.Of(("id", SessionId)), reload: false);

    /// <summary>
    /// It works in a repository that isn't a project in MindWheel: the card asks "Add <b>name</b> as a project?" with one
    /// quiet line under it, the whole path in the tooltip. Its X is Not Now.
    /// </summary>
    public string? ForeignFolder => _folderAnswered ? null : Session?.ForeignFolder;
    public bool HasForeignFolder => ForeignFolder is not null;
    public string FolderName => Client.Structure.FolderName.Short(ForeignFolder ?? "").Name;
    public string FolderLine => $"In {Client.Structure.FolderName.Short(ForeignFolder ?? "").Parent} · this session works there, and it isn't a project yet.";
    public string AddFolderTooltip => $"{ForeignFolder} becomes a project of its own, so its sessions, knowledge and work show with your projects";
    public string NeverFolderTooltip => $"Never offer {ForeignFolder} or its copies again";
    /// <summary>The scope chosen in the window, to add it to as well; none when every project shows.</summary>
    public Scope? FolderScope => Scope is { Length: > 0 } id ? Services.Hello?.Scopes.FirstOrDefault(s => s.Id == id) : null;
    public bool HasFolderScope => FolderScope is not null;
    public string AddToScopeText => $"Add to {FolderScope?.Title}";
    private bool _folderAnswered;

    [RelayCommand] private Task AddFolderAsync() => AnswerFolderAsync(Wire.Of(("id", SessionId), ("add", true)));
    [RelayCommand] private Task AddFolderToScopeAsync() => AnswerFolderAsync(Wire.Of(("id", SessionId), ("add", true), ("include_in", FolderScope?.Id)));
    [RelayCommand] private Task NotNowFolderAsync() => AnswerFolderAsync(Wire.Of(("id", SessionId), ("add", false)));
    [RelayCommand] private Task NeverFolderAsync() => AnswerFolderAsync(Wire.Of(("id", SessionId), ("add", false), ("never", true)));

    private async Task AnswerFolderAsync(System.Text.Json.Nodes.JsonObject p)
    {
        _folderAnswered = true;
        Notify(nameof(ForeignFolder), nameof(HasForeignFolder));
        var r = await RunActionAsync("session.folder", p, reload: false);
        if (r?.Ok != true)
        {
            _folderAnswered = false;
            Notify(nameof(ForeignFolder), nameof(HasForeignFolder));
        }
    }
    [RelayCommand] private Task MoveToBuildAsync() => RunActionAsync("session.to_build", Wire.Of(("id", SessionId)), reload: false);

    [RelayCommand]
    private async Task ArchiveAsync(bool archived)
    {
        if (!archived)
        {
            await RestoreAsync();
            return;
        }
        if (await Try(() => Api.SessionArchiveAsync(SessionId, true), "Archived.")) await FetchCoreAsync(_log.Since);
    }

    /// <summary>Brings an archived session back, asking first; a session nothing is left of is gone.</summary>
    [RelayCommand]
    private async Task RestoreAsync()
    {
        if (!await Services.Dialogs.ConfirmAsync($"Bring “{Title}” back?", "Bring Back")) return;
        try
        {
            var r = await SessionRestore.RestoreAsync(Api, SessionId, Title);
            Services.Notices.Show(r.Message, r.Gone ? NoticeKind.Problem : NoticeKind.Success);
            if (r.Gone) Services.Navigator.OpenSection(IsPlan ? "sessions" : "overview");
            else await FetchCoreAsync(0);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        var outcome = await RunActionAsync("session.delete", Wire.Of(("id", SessionId)), reload: false);
        if (outcome?.Ok == true) Services.Navigator.OpenSection("sessions");
    }

    [RelayCommand]
    private async Task LoadStrategiesAsync()
    {
        var data = await Api.DataAsync("strategies.list");
        _strategyList = data.Objects("strategies").Select(Strategy.Parse).ToList();
        Replace(Strategies, [new StrategyChoice("", "No Strategy"), .. _strategyList.Select(s => new StrategyChoice(s.Slug, s.Title))]);
    }

    /// <summary>The Strategy menu's label: the strategy picked here, else "Strategy".</summary>
    [ObservableProperty] private string _strategyTitle = "Strategy";

    [RelayCommand]
    private async Task SetStrategyAsync(string slug)
    {
        if ((await RunActionAsync("session.strategy", Wire.Of(("id", SessionId), ("strategy", slug)), reload: false))?.Ok == true)
            StrategyTitle = slug.Length == 0 ? "No Strategy" : Strategies.FirstOrDefault(s => s.Slug == slug)?.Title ?? slug;
    }

    /// <summary>The Test menu: the scope's targets, and the session's latest build when it went wrong.</summary>
    [RelayCommand]
    private async Task LoadTestMenuAsync()
    {
        try
        {
            var status = await Api.TestStatusAsync(Session?.Scope ?? Scope);
            Replace(TestTargets, status.Targets.Where(t => t.CanDeliver));
            FailedBuild = status.Deliveries.FirstOrDefault(d => d.Session == SessionId) is { WentWrong: true } d ? d : null;
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
        OnPropertyChanged(nameof(HasTestTargets));
    }

    /// <summary>Builds this session's version of a target and delivers it.</summary>
    [RelayCommand]
    private async Task DeliverAsync(TestTarget target)
    {
        IsDelivering = true;
        try
        {
            await RunActionAsync("test.deliver", Wire.Of(("target", target.Id), ("scope", Session?.Scope ?? Scope), ("session", SessionId)), reload: false);
        }
        finally
        {
            IsDelivering = false;
        }
    }

    [RelayCommand]
    private async Task FixFailedBuildAsync()
    {
        if (FailedBuild is not { } d) return;
        await Try(async () => Services.Notices.Show((await Api.TestFixAsync(d.Id)).Speech, NoticeKind.Success));
    }

    [RelayCommand] private void OpenTest() => Services.Navigator.OpenSection("testing");

    public override void Dispose()
    {
        Services.Usage.PropertyChanged -= OnUsage;
        Waiting = null;
        SetComments(null);
        base.Dispose();
    }
}

public sealed record StrategyChoice(string Slug, string Title);

/// <summary><c>session.restore</c> with the Mac's words.</summary>
public static class SessionRestore
{
    public sealed record Outcome(bool Gone, string Message, SessionInfo? Session);

    public static async Task<Outcome> RestoreAsync(MindWheel.Client.Api.MindWheelApi api, string id, string title)
    {
        try
        {
            var r = await api.SessionRestoreAsync(id);
            if (r.Gone) return new Outcome(true, r.Message ?? $"“{title}” couldn't be brought back: nothing of its conversation is left, so it's removed.", null);
            return new Outcome(false, r.Message ?? "It goes back with your sessions and opens.", r.Session);
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            await api.SessionArchiveAsync(id, false);
            return new Outcome(false, "It goes back with your sessions and opens.", null);
        }
    }
}
