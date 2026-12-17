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
/// A session asks whether to move its work item on the board (no rule said, or its rule couldn't be followed): move it
/// to the suggested state or another, or leave it, just this once or every time for items like it. On the session and
/// on its Needs you card.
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

    public string SessionId { get; }
    public TrackerAsk Ask { get; }
    public ObservableCollection<TrackerRememberChoice> Remember { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMoveTyped))] private string _typed = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanMoveTyped), nameof(IsIdle))] private bool _isBusy;

    public string Question => Ask.Question;
    public string? Reason => Ask.Reason;
    public bool HasReason => Reason is not null;
    public bool HasSuggested => Ask.Suggested is not null;
    public string SuggestedTitle => $"Move to {Ask.Suggested}";
    public IReadOnlyList<string> OtherStates => Ask.OtherStates;
    public bool HasOtherStates => OtherStates.Count > 0;
    /// <summary>No states are known: a text field and Move instead of "Another state…".</summary>
    public bool TypesState => Ask.TypesState;
    public bool CanMoveTyped => !IsBusy && Typed.Trim().Length > 0;
    public bool IsIdle => !IsBusy;
    public TrackerRememberChoice Chosen => Remember.FirstOrDefault(r => r.IsSelected) ?? Remember[0];

    private void Choose(TrackerRememberChoice choice)
    {
        foreach (var r in Remember) r.IsSelected = ReferenceEquals(r, choice);
        OnPropertyChanged(nameof(Chosen));
    }

    [RelayCommand] private Task MoveSuggestedAsync() => Ask.Suggested is { } s ? AnswerAsync(s) : Task.CompletedTask;
    [RelayCommand] private Task MoveToAsync(string state) => AnswerAsync(state);
    [RelayCommand] private Task MoveTypedAsync() => Typed.Trim() is { Length: > 0 } s ? AnswerAsync(s) : Task.CompletedTask;
    [RelayCommand] private Task LeaveAsync() => AnswerAsync(null);

    /// <summary>Moves it to <paramref name="state"/>, or leaves it where it is (null), as chosen below the buttons.</summary>
    private async Task AnswerAsync(string? state)
    {
        if (IsBusy) return;
        IsBusy = true;
        var chosen = Chosen;
        _services.Notices.Show(state is null ? $"Leaving #{Ask.WorkItem} where it is…" : $"Moving #{Ask.WorkItem} to {state}…");
        try
        {
            var p = Wire.Of(("id", SessionId), ("remember", chosen.Always ? "always" : "once"));
            if (state is null) p["leave"] = true;
            else p["state"] = state;
            if (chosen.Always && chosen.Tag is { } tag) p["tag"] = tag;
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
