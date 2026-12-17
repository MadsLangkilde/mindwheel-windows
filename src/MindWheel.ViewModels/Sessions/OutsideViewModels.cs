using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Sessions;

/// <summary>A session started outside MindWheel, in a scope's list: where it was started and when it was last active.</summary>
public sealed record OutsideRowItem(OutsideSession Session, string Subtitle)
{
    public RowSelection Selection { get; init; } = RowSelection.None;
    /// <summary>Its id in the list's <see cref="RowSelection"/>: highlighted like a session row when picked.</summary>
    public string Key => "outside:" + Session.Id;
    public bool IsSelected => Selection.SelectedId == Key;
    public string Title => Session.Title;
    /// <summary>A Segoe Fluent glyph: a terminal, a window, or two linked apps.</summary>
    public string Glyph => Session.Origin switch { "terminal" => "", "desktop" => "", _ => "" };

    public static OutsideRowItem Of(OutsideSession s, DateTimeOffset now) =>
        new(s, "Started in " + s.OriginTitle + (s.UpdatedAt is { } at ? " · " + SessionListViewModel.Ago(now - at) : ""));
}

/// <summary>
/// An outside session opened from the list: what was said in it, followed live (read again every couple of seconds
/// while it shows) and drawn like a session's conversation (the user's words on the right with where they were
/// written, replies as Markdown, steps folded, day headings and times), and how to carry it on. Together, it stays
/// one session shared with where it was started; taking it over, MindWheel goes on with a copy. Writing below works
/// on it together.
/// </summary>
public sealed partial class OutsideSessionViewModel : PageViewModel
{
    private readonly Action<SessionInfo> _opened;
    private readonly Action _changed;
    private readonly TimeSpan _every;
    private CancellationTokenSource? _following;

    public OutsideSessionViewModel(AppServices services, OutsideSession session, Action<SessionInfo> opened, Action changed, TimeSpan? every = null) : base(services, session.Title)
    {
        Session = session;
        _opened = opened;
        _changed = changed;
        _every = every ?? TimeSpan.FromSeconds(2);
        Services.Usage.PropertyChanged += OnUsageChanged;
    }

    public OutsideSession Session { get; private set; }
    public ObservableCollection<OutsideLine> Lines { get; } = [];
    /// <summary>The conversation as a session draws it.</summary>
    public ObservableCollection<ChatRowViewModel> Rows { get; } = [];

    [ObservableProperty] private string _draft = "";
    [ObservableProperty] private bool _isWorking;

    public string Caption => $"Started in {Session.OriginTitle} · {Session.Cwd}";
    public string Explanation => $"What's written in {Session.OriginTitle} shows here as it happens. {Session.OriginTitle} itself only shows what you write here once the session is opened there again.";
    public string? ActiveWarning => Session.ActiveNow ? $"{Session.OriginTitle} wrote to it in the last two minutes. While it works there, wait for it to finish before writing here." : null;
    public string Placeholder => $"Reply… (works on it together with {Session.OriginTitle})";
    public bool IsIgnored => Session.Ignored;
    public bool IsShown => !Session.Ignored;
    public bool IsLimited => Services.Usage.Limited;
    public bool CanSend => Draft.Trim().Length > 0 && !IsWorking && !IsLimited;
    public override string EmptyText => "Nothing to show from its conversation.";
    public override bool IsEmpty => HasLoaded && Lines.Count == 0;

    partial void OnDraftChanged(string value) => OnPropertyChanged(nameof(CanSend));
    partial void OnIsWorkingChanged(bool value) => OnPropertyChanged(nameof(CanSend));

    private void OnUsageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => Services.Ui.Post(() =>
    {
        OnPropertyChanged(nameof(IsLimited));
        OnPropertyChanged(nameof(CanSend));
    });

    protected override async Task LoadCoreAsync()
    {
        var r = await Api.RunAsync("outside.get", Wire.Of(("id", Session.Id)));
        if (!r.Ok) throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.Speech) ? "It isn't there any more." : r.Speech);
        Show(r.Data);
    }

    /// <summary>Reads it again every couple of seconds while it shows, so what is written where it was started appears here.</summary>
    public void Follow()
    {
        if (_following is not null) return;
        _following = new CancellationTokenSource();
        _ = FollowAsync(_following.Token);
    }

    private async Task FollowAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_every, Services.Time, ct);
                var r = await Api.RunAsync("outside.get", Wire.Of(("id", Session.Id)), ct);
                if (r.Ok && !ct.IsCancellationRequested) Services.Ui.Post(() => { if (!ct.IsCancellationRequested) Show(r.Data); });
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // A missed read; the next one tries again.
            }
        }
    }

    private void Show(JsonObject data)
    {
        if (data.Obj("session") is { } s) Session = OutsideSession.Parse(s);
        var lines = data.Objects("items").Select(OutsideLine.Parse).ToList();
        if (!lines.SequenceEqual(Lines))
        {
            Replace(Lines, lines);
            Merge(Rows, TranscriptRows.Build(lines.Select(l => ToItem(l, Session.OriginTitle)).ToList(), Services.Time.GetUtcNow()));
        }
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(Explanation));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(ActiveWarning));
        OnPropertyChanged(nameof(IsIgnored));
        OnPropertyChanged(nameof(IsShown));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>A line as a session item: the user's words are theirs, written in <paramref name="origin"/>.</summary>
    public static ChatItem ToItem(OutsideLine line, string origin) => new(line.IsUser ? "user" : line.IsTool ? "tool" : "assistant", line.Text)
    {
        At = line.At is { } at and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(at * 1000)) : null,
        From = line.IsUser ? new ChatSender(origin, "outside") : null,
    };

    /// <summary>
    /// Keeps the rows that stay the same and replaces only from the first that changed, so new lines arrive at the end
    /// without the list starting over (and the reader's place in it stays).
    /// </summary>
    private static void Merge(ObservableCollection<ChatRowViewModel> rows, IReadOnlyList<TranscriptRow> fresh)
    {
        var same = 0;
        while (same < rows.Count && same < fresh.Count && Same(rows[same].Row, fresh[same])) same++;
        var expanded = rows.Skip(same).Where(r => r.IsExpanded).Select(r => r.Row.Index).ToHashSet();
        while (rows.Count > same) rows.RemoveAt(rows.Count - 1);
        foreach (var r in fresh.Skip(same)) rows.Add(new ChatRowViewModel(r) { IsExpanded = expanded.Contains(r.Index) });
    }

    private static bool Same(TranscriptRow a, TranscriptRow b) =>
        a.Index == b.Index && a.Kind == b.Kind && a.Text == b.Text && a.Day == b.Day && a.Time == b.Time && a.Steps.SequenceEqual(b.Steps);

    [RelayCommand] private Task TogetherAsync() => ContinueAsync("together", null);
    [RelayCommand] private Task TakeOverAsync() => ContinueAsync("takeOver", null);

    [RelayCommand]
    private Task SendAsync()
    {
        var text = Draft.Trim();
        if (text.Length == 0) return Task.CompletedTask;
        if (IsLimited)
        {
            Services.Notices.Show(Services.Usage.ComposerLine(false), NoticeKind.Problem);
            return Task.CompletedTask;
        }
        Draft = "";
        return ContinueAsync("together", text);
    }

    private async Task ContinueAsync(string carry, string? message)
    {
        IsWorking = true;
        try
        {
            var r = await RunActionAsync("outside.continue", Wire.Of(("id", Session.Id), ("carry", carry), ("message", message)), reload: false);
            if (r?.Ok == true && r.Data.Text("session") is { } id)
            {
                _changed();
                _opened(new SessionInfo(id, Session.Title, "build", "solo", message is null ? "idle" : "working", message is not null, 0, Lines.Count, Session.Scope) { Carry = carry });
            }
        }
        finally
        {
            IsWorking = false;
        }
    }

    [RelayCommand]
    private async Task IgnoreAsync()
    {
        var r = await RunActionAsync("outside.ignore", Wire.Of(("id", Session.Id)), reload: false, announce: false);
        if (r?.Ok != true) return;
        Session = Session with { Ignored = true };
        Services.Notices.Show($"“{Session.Title}” is under Ignored; Show Again there brings it back.", NoticeKind.Success);
        OnPropertyChanged(nameof(IsIgnored));
        OnPropertyChanged(nameof(IsShown));
        _changed();
    }

    [RelayCommand]
    private async Task ShowAgainAsync()
    {
        var r = await RunActionAsync("outside.ignore", Wire.Of(("id", Session.Id), ("ignored", false)), reload: false, announce: false);
        if (r?.Ok != true) return;
        Session = Session with { Ignored = false };
        Services.Notices.Show($"“{Session.Title}” shows with the project's sessions again.", NoticeKind.Success);
        OnPropertyChanged(nameof(IsIgnored));
        OnPropertyChanged(nameof(IsShown));
        _changed();
    }

    public override void Dispose()
    {
        _following?.Cancel();
        _following?.Dispose();
        _following = null;
        Services.Usage.PropertyChanged -= OnUsageChanged;
        base.Dispose();
    }
}
