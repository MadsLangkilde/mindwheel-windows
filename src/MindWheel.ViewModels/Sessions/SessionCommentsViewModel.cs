using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Sessions;

/// <summary>
/// "Comments (n)" in a Build session's header while its pull request has open comment threads, drafts included. A
/// click opens its comments in the session, above the conversation, to read, reply and resolve; the arrow hands them
/// to Claude (<c>pr.comments.handle</c>).
/// </summary>
public sealed partial class SessionCommentsViewModel : PageViewModel
{
    /// <summary>Reloads after <c>index.changed</c> no more often than this: <c>prs.list</c> asks the tracker.</summary>
    public static readonly TimeSpan EventInterval = TimeSpan.FromSeconds(60);
    private DateTimeOffset _lastLoad = DateTimeOffset.MinValue;
    private SessionInfo _session;

    public SessionCommentsViewModel(AppServices services, SessionInfo session) : base(services, "Comments")
    {
        _session = session;
        On("index.changed", e =>
        {
            if (!IsLoading && DateTimeOffset.UtcNow - _lastLoad >= EventInterval) _ = LoadAsync();
        });
    }

    public const string ShowTitle = "Show Comments…";
    public const string HandTitle = "Hand to Claude";
    public const string DoneTitle = "Done";
    public const string RefreshTip = "Read the comments again";

    public ObservableCollection<PrThread> OpenThreads { get; } = [];
    public ObservableCollection<PrThread> ResolvedThreads { get; } = [];

    [ObservableProperty] private PullRequest? _pr;
    /// <summary>The comments are shown in the session.</summary>
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _isLoadingThreads;
    [ObservableProperty] private bool _threadsLoaded;
    [ObservableProperty] private bool _showsResolved;

    public int Count => Pr?.OpenThreads ?? 0;
    /// <summary>The header button: only while there are open threads.</summary>
    public bool IsShown => Count > 0;
    public string ButtonTitle => $"Comments ({Count})";
    public string ButtonTooltip => Pr is { } pr
        ? $"{Count} open comment thread{(Count == 1 ? "" : "s")} on !{pr.Id}: click to read and answer them, or use the arrow to hand them to Claude"
        : "";
    public string Heading => Pr is { } pr ? $"Comments on !{pr.Id}" : "Comments";
    public string PrTitle => Pr?.Title ?? "";
    public string OpenLine => !ThreadsLoaded ? "Loading…" : OpenThreads.Count == 0 ? "No open comments" : $"{OpenThreads.Count} open";
    public bool HasResolved => ResolvedThreads.Count > 0;
    public string ResolvedTitle => $"Resolved · {ResolvedThreads.Count}";
    public bool ShowsResolvedList => ShowsResolved && HasResolved;
    public bool HasUrl => Pr?.Url is { Length: > 0 };

    /// <summary>The session changed: look again when its pull request may be another.</summary>
    public void Update(SessionInfo session)
    {
        var moved = session.PrUrl != _session.PrUrl || session.Landing?.PrNumber != _session.Landing?.PrNumber;
        _session = session;
        if (moved) _ = LoadAsync();
    }

    /// <summary>A session can have one: a Build session (not a helper under a lead) with a pull request.</summary>
    public static bool Applies(SessionInfo s) =>
        s.Space == "build" && s.Role != "member" && !s.Archived && (s.PrUrl is not null || s.Landing?.PrNumber is not null);

    protected override async Task LoadCoreAsync()
    {
        _lastLoad = DateTimeOffset.UtcNow;
        var data = await Api.DataAsync("prs.list");
        Pr = PullRequest.LinkedTo(data.Objects("prs").Select(PullRequest.Parse), _session);
        if (Pr is null) IsOpen = false;
        else if (IsOpen) await LoadThreadsAsync();
    }

    partial void OnPrChanged(PullRequest? value)
    {
        foreach (var n in new[] { nameof(Count), nameof(IsShown), nameof(ButtonTitle), nameof(ButtonTooltip), nameof(Heading), nameof(PrTitle), nameof(HasUrl) })
            OnPropertyChanged(n);
    }

    partial void OnShowsResolvedChanged(bool value) => OnPropertyChanged(nameof(ShowsResolvedList));
    partial void OnThreadsLoadedChanged(bool value) => OnPropertyChanged(nameof(OpenLine));

    private async Task LoadThreadsAsync()
    {
        if (Pr is not { } pr) return;
        IsLoadingThreads = true;
        try
        {
            var full = PullRequest.Parse(await Api.DataAsync("pr.get", Wire.Of(("id", pr.Id))));
            Replace(OpenThreads, full.Threads.Where(t => t.IsOpen));
            Replace(ResolvedThreads, full.Threads.Where(t => !t.IsOpen));
            ThreadsLoaded = true;
            foreach (var n in new[] { nameof(OpenLine), nameof(HasResolved), nameof(ResolvedTitle), nameof(ShowsResolvedList) }) OnPropertyChanged(n);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
        finally
        {
            IsLoadingThreads = false;
        }
    }

    /// <summary>The button's click: shows the comments, or hides them when they show.</summary>
    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (IsOpen) IsOpen = false;
        else await ShowAsync();
    }

    [RelayCommand]
    private async Task ShowAsync()
    {
        if (Pr is null) return;
        IsOpen = true;
        await LoadThreadsAsync();
    }

    [RelayCommand] private void Close() => IsOpen = false;
    [RelayCommand] private void ToggleResolved() => ShowsResolved = !ShowsResolved;
    [RelayCommand] private Task RefreshAsync() => LoadAsync();
    [RelayCommand] private void OpenInBrowser() { if (Pr?.Url is { Length: > 0 } u) Services.Navigator.OpenUrl(u); }

    /// <summary>Hands the comments to Claude in one of the ways (<c>withMe</c>, <c>simpleOnly</c>, <c>all</c>); the comments close.</summary>
    [RelayCommand]
    private async Task HandleAsync(string mode)
    {
        if (Pr is not { } pr || PrCommentsMode.Find(mode) is not { } m) return;
        var r = await RunActionAsync("pr.comments.handle", Wire.Of(("id", pr.Id), ("mode", m.Id)), reload: false);
        if (r?.Ok == true) IsOpen = false;
    }

    [RelayCommand]
    private async Task ReplyAsync(PrThread thread)
    {
        if (Pr is not { } pr) return;
        var text = await Services.Dialogs.PromptAsync($"Reply on {thread.Place}", "Your reply", multiline: true);
        if (string.IsNullOrWhiteSpace(text)) return;
        if ((await RunActionAsync("pr.reply", Wire.Of(("id", pr.Id), ("thread", thread.Id), ("text", text.Trim())), reload: false))?.Ok == true)
            await LoadAsync();
    }

    [RelayCommand] private Task ResolveAsync(PrThread thread) => SetStatusAsync(thread, "fixed");
    [RelayCommand] private Task WontFixAsync(PrThread thread) => SetStatusAsync(thread, "wontFix");
    [RelayCommand] private Task ReopenAsync(PrThread thread) => SetStatusAsync(thread, "active");

    private async Task SetStatusAsync(PrThread thread, string status)
    {
        if (Pr is not { } pr) return;
        if ((await RunActionAsync("pr.thread", Wire.Of(("id", pr.Id), ("thread", thread.Id), ("status", status)), reload: false))?.Ok == true)
            await LoadAsync();
    }
}
