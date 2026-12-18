using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Actions;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Sessions;

/// <summary>"Just this once", or "Every time for …" (a rule, for items with <see cref="Tag"/> when there is one).</summary>
public sealed partial class TrackerRememberChoice(string title, bool always, string? tag, Action<TrackerRememberChoice> pick) : ObservableObject
{
    public string Title { get; } = title;
    public bool Always { get; } = always;
    public string? Tag { get; } = tag;
    public string Tooltip => Always ? "Saves a rule; Settings → Work Item States lists it" : "Only this time; it asks again next time";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Glyph))] private bool _isSelected;

    /// <summary>A filled radio for the chosen one, an empty one for the others.</summary>
    public string Glyph => IsSelected ? "\uECCB" : "\uE91F";

    [RelayCommand] private void Pick() => pick(this);
}

/// <summary>
/// A session asks whether to move its work item on the board (no rule said, or its rule couldn't be followed): to the
/// suggested column or state, another one, or leave it, just this once or every time for items like it. The X closes
/// it without moving anything (<c>dismiss</c>). On the session and on its Needs you card.
/// </summary>
public sealed partial class TrackerAskViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<Task> _answered;

    public TrackerAskViewModel(AppServices services, string sessionId, TrackerAsk ask, Func<Task> answered)
    {
        _services = services;
        _answered = answered;
        SessionId = sessionId;
        Ask = ask;
        Remember.Add(new TrackerRememberChoice(JustOnce, false, null, Choose) { IsSelected = true });
        foreach (var r in ask.Remember) Remember.Add(new TrackerRememberChoice(r.Title, true, r.Tag, Choose));
    }

    public const string JustOnce = "Just This Once";
    public const string RememberTitle = "Remember:";
    public const string CloseTooltip = "Close without moving";

    public string SessionId { get; }
    public TrackerAsk Ask { get; }
    public ObservableCollection<TrackerRememberChoice> Remember { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMoveTyped))] private string _typed = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMoveTyped), nameof(IsIdle))] private bool _isBusy;

    /// <summary>Said in one sentence, for a screen reader.</summary>
    public string Question => Ask.Question;
    /// <summary>"Move #7311 on the board?"</summary>
    public string Headline => Ask.Headline;
    /// <summary>The item's title, in one or two lines.</summary>
    public string ItemTitle => Ask.Title;
    public bool HasItemTitle => Ask.Title.Length > 0;
    /// <summary>"Bug · In Progress · column Active · Azure DevOps".</summary>
    public string WhereItIs => Ask.WhereItIs;
    public bool HasWhereItIs => WhereItIs.Length > 0;
    /// <summary>"A pull request was made."</summary>
    public string Happening => Ask.Happening + ".";
    public string? Reason => Ask.Reason;
    public bool HasReason => Reason is not null;

    /// <summary>The first button: "Move to In PR (stays In Progress)", "Move to Active" or "Set to Resolved".</summary>
    public string PrimaryTitle => Ask.PrimaryTitle ?? "";
    public bool HasPrimary => Ask.PrimaryTitle is not null;

    public IReadOnlyList<TrackerColumn> OtherColumns => Ask.OtherColumns;
    public IReadOnlyList<string> OtherStates => Ask.OtherStates;
    public bool HasOtherColumns => OtherColumns.Count > 0;
    public bool HasOtherStates => OtherStates.Count > 0;
    /// <summary>"Another Column or State…" when the board's columns are known, else "Another State…".</summary>
    public string OthersTitle => Ask.BoardColumns.Count > 0 ? "Another Column or State…" : "Another State…";
    public bool HasOthers => HasOtherColumns || HasOtherStates;
    /// <summary>Neither other columns nor other states to offer: a text field and Move instead of the menu.</summary>
    public bool TypesState => !HasOthers;
    public bool CanMoveTyped => !IsBusy && Typed.Trim().Length > 0;
    public bool IsIdle => !IsBusy;
    public TrackerRememberChoice Chosen => Remember.FirstOrDefault(r => r.IsSelected) ?? Remember[0];

    private void Choose(TrackerRememberChoice choice)
    {
        foreach (var r in Remember) r.IsSelected = ReferenceEquals(r, choice);
        OnPropertyChanged(nameof(Chosen));
    }

    /// <summary>The primary button: the suggested column, else the suggested state.</summary>
    [RelayCommand]
    private Task MoveSuggestedAsync() =>
        Ask.SuggestedColumn is { } c ? AnswerAsync(column: c)
        : Ask.Suggested is { } s ? AnswerAsync(state: s)
        : Task.CompletedTask;

    [RelayCommand] private Task MoveToAsync(string state) => AnswerAsync(state: state);
    [RelayCommand] private Task MoveToColumnAsync(string column) => AnswerAsync(column: column);
    [RelayCommand] private Task MoveTypedAsync() => Typed.Trim() is { Length: > 0 } s ? AnswerAsync(state: s) : Task.CompletedTask;
    [RelayCommand] private Task LeaveAsync() => AnswerAsync();

    /// <summary>The X: closes it without moving anything or saving a rule.</summary>
    [RelayCommand]
    private Task DismissAsync() => SendAsync(Wire.Of(("id", SessionId), ("dismiss", true)), $"Closing the question about #{Ask.WorkItem}…");

    /// <summary>Moves it to <paramref name="column"/> or <paramref name="state"/>, or leaves it where it is (neither), as chosen below the buttons.</summary>
    private Task AnswerAsync(string? state = null, string? column = null)
    {
        var chosen = Chosen;
        var p = Wire.Of(("id", SessionId), ("remember", chosen.Always ? "always" : "once"));
        if (column is not null) p["column"] = column;
        else if (state is not null) p["state"] = state;
        else p["leave"] = true;
        if (chosen.Always && chosen.Tag is { } tag) p["tag"] = tag;
        var saying = column is not null ? $"Moving #{Ask.WorkItem} to the {column} column…"
            : state is not null ? $"Moving #{Ask.WorkItem} to {state}…"
            : $"Leaving #{Ask.WorkItem} where it is…";
        return SendAsync(p, saying);
    }

    private async Task SendAsync(System.Text.Json.Nodes.JsonObject p, string saying)
    {
        if (IsBusy) return;
        IsBusy = true;
        _services.Notices.Show(saying);
        try
        {
            var outcome = await _services.Api.RunAsync("session.tracker", p);
            if (outcome.Status == ActionStatus.Done)
            {
                _services.Notices.Show(outcome.Speech.Length > 0 ? outcome.Speech : "Done.", NoticeKind.Success);
                await _answered();
            }
            else if (outcome.Status == ActionStatus.Failed)
            {
                _services.Notices.Show(outcome.Speech.Length > 0 ? outcome.Speech : "That didn't work.", NoticeKind.Problem);
            }
        }
        catch (Exception e)
        {
            _services.Notices.Problem(e);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
