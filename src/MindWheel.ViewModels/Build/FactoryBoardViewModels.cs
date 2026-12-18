using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Actions;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Build;

/// <summary>A lane of a factory's board, its cards answerable in place.</summary>
public sealed class BoardLaneViewModel(BoardLane lane, IReadOnlyList<BoardCardViewModel> cards)
{
    public BoardLane Lane { get; } = lane;
    public IReadOnlyList<BoardCardViewModel> Cards { get; } = cards;
    public string Id => Lane.Id;
    public int Count => Lane.Count;
    public string Header => Lane.Header;
    public string Caption => Lane.Caption;
    public string Empty => Lane.Empty;
    public bool IsEmpty => Lane.IsEmpty;
    public string? MoreText => Lane.MoreText;
}

/// <summary>
/// A card on a factory's board. In Needs you it shows why it waits: a session's question with its options to look at
/// (Review options), or an open pull request the factory leaves to the user (<c>factory.review</c>): Approve and
/// Complete, Ask for Changes with a line of text, Review with Claude, Open, Someone Else Reviews.
/// </summary>
public sealed partial class BoardCardViewModel(AppServices services, string factory, BoardCard card, Func<Task> reload) : ObservableObject
{
    public BoardCard Card { get; } = card;
    public string Factory { get; } = factory;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSendChanges))] private string _note = "";
    [ObservableProperty] private bool _asksChanges;
    /// <summary>A review answer is on its way: the buttons wait for it.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanAnswer), nameof(CanSendChanges))] private bool _isAnswering;

    public string? WaitText => Card.Waits is { Text.Length: > 0 } w ? w.Text : null;
    /// <summary>Its session runs a turn now: a gently pulsing green dot beside what it does.</summary>
    public bool IsWorking => Card.IsTask && Card.IsWorking;
    /// <summary>What it does now; while it works, "Working" when the engine says no more.</summary>
    public string? NowLine => Card.Now is { Length: > 0 } now ? now : IsWorking ? Card.StateText ?? "Working" : null;
    /// <summary>
    /// A card in Working whose session doesn't run: what it waits for instead ("Idle: nothing runs and nothing waits
    /// for you", "Waits for its pull request to be merged"), never a working indicator.
    /// </summary>
    public string? StateLine => Card.IsTask && Card.Active && Card.Lane == "working" && !Card.IsWorking ? Card.StateText : null;
    /// <summary>Stopped shows a stop sign, the other states a pause sign.</summary>
    public string StateGlyph => Card.State == "stopped" ? "\uE71A" : "\uE769";
    /// <summary>Where its code is, as a chip: only once known, and in Working only once it reached a pull request or a branch.</summary>
    public string? LandingTitle => Card.Landing is { Title.Length: > 0 } l && l.ShowsOnCard(Card.Lane) ? l.Title : null;
    public string? LandingDetail => LandingTitle is null ? null : Card.Landing?.Detail;
    public bool ShowsReview => Card.Waits is { IsReview: true } && services.Has(FactoryReview.Feature);
    public string? PrTitle => ShowsReview && Card.Waits?.Pr is { Title.Length: > 0 } pr ? pr.Title : null;
    public bool CanOpenPr => !string.IsNullOrWhiteSpace(Card.Waits?.Pr?.Url);
    public bool CanAnswer => !IsAnswering;
    public bool CanSendChanges => !IsAnswering && Note.Trim().Length > 0;
    public ChoicePreviews? Previews => Card.Waits?.Previews;
    public bool HasPreviews => Previews is not null;
    public string PreviewsTitle => Previews?.ButtonTitle ?? "";
    /// <summary>In In review or Needs you and its session isn't working: Move to Done, on the card and in its menu.</summary>
    public bool CanFinish => Card.CanFinish && Card.IsTask;
    public const string FinishTitle = "Move to Done";
    public const string FinishTooltip = "Its code is merged, or it needs nothing more: finish it here. Its session is told to close the work out.";
    public const string ChangesPlaceholder = "What should change?";
    public const string SendChangesTitle = "Send to the Session";

    [RelayCommand] private Task ApproveAsync() => AnswerAsync(FactoryReview.Approve);
    [RelayCommand] private void ToggleChanges() => AsksChanges = !AsksChanges;

    [RelayCommand]
    private async Task SendChangesAsync()
    {
        if (!CanSendChanges) return;
        if (await AnswerAsync(FactoryReview.Changes, Note) is { Ok: true })
        {
            Note = "";
            AsksChanges = false;
        }
    }

    [RelayCommand]
    private async Task ClaudeAsync()
    {
        if (await AnswerAsync(FactoryReview.Claude) is { Ok: true } r && r.Data.Text("session") is { } session) services.Navigator.OpenSession(session);
    }

    [RelayCommand] private Task OthersAsync() => AnswerAsync(FactoryReview.Others);

    [RelayCommand]
    private void OpenPr()
    {
        if (Card.Waits?.Pr is { Url.Length: > 0 } pr) services.Navigator.OpenUrl(pr.Url);
    }

    /// <summary>Moves it to Done by hand (<c>factory.item.done</c>); what the engine says goes in the notice bar.</summary>
    [RelayCommand]
    private async Task FinishAsync()
    {
        if (IsAnswering) return;
        IsAnswering = true;
        ActionOutcome? outcome = null;
        try
        {
            outcome = await services.Api.RunAsync(FinishAction, Wire.Of(("factory", Factory), ("work_item", Card.WorkItem)));
            if (outcome.Ok) services.Notices.Show(outcome.Data.Str("text") ?? (outcome.Speech.Length > 0 ? outcome.Speech : $"#{Card.WorkItem} is done."), NoticeKind.Success);
            else if (outcome.Status == ActionStatus.Failed) services.Notices.Show(outcome.Speech.Length > 0 ? outcome.Speech : "That didn't work.", NoticeKind.Problem);
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
        finally
        {
            IsAnswering = false;
        }
        if (outcome is { Ok: true }) await reload();
    }

    public const string FinishAction = "factory.item.done";

    [RelayCommand]
    private void OpenPreviews()
    {
        if (Previews is { } p) services.Navigator.OpenPreview(p.Id, "index.html", "Options");
    }

    /// <summary>Says at once what it does, then the engine's answer in the notice bar (failures as problems), and reloads the board.</summary>
    private async Task<ActionOutcome?> AnswerAsync(string decision, string? note = null)
    {
        if (IsAnswering) return null;
        IsAnswering = true;
        services.Notices.Show(FactoryReview.Pending(decision, Card.WorkItem));
        ActionOutcome? outcome = null;
        try
        {
            outcome = await services.Api.RunAsync(FactoryReview.Action, FactoryReview.Params(Factory, Card.WorkItem, decision, note));
            if (outcome.Ok) services.Notices.Show(outcome.Speech.Length > 0 ? outcome.Speech : "Done.", NoticeKind.Success);
            else if (outcome.Status == ActionStatus.Failed) services.Notices.Show(outcome.Speech.Length > 0 ? outcome.Speech : "That didn't work.", NoticeKind.Problem);
            else services.Notices.Dismiss();
        }
        catch (Exception e)
        {
            services.Notices.Problem(e);
        }
        finally
        {
            IsAnswering = false;
        }
        if (outcome is { Ok: true }) await reload();
        return outcome;
    }
}
