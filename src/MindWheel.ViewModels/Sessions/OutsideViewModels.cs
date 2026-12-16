using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Sessions;

/// <summary>A session started outside MindWheel, in a scope's list: where it was started and when it was last active.</summary>
public sealed record OutsideRowItem(OutsideSession Session, string Subtitle)
{
    public string Title => Session.Title;
    /// <summary>A Segoe Fluent glyph: a terminal, a window, or two linked apps.</summary>
    public string Glyph => Session.Origin switch { "terminal" => "", "desktop" => "", _ => "" };

    public static OutsideRowItem Of(OutsideSession s, DateTimeOffset now) =>
        new(s, "Started in " + s.OriginTitle + (s.UpdatedAt is { } at ? " · " + SessionListViewModel.Ago(now - at) : ""));
}

/// <summary>
/// An outside session opened from the list: what was said in it, and how to carry it on. Together, it stays one
/// session shared with where it was started; taking it over, MindWheel goes on with a copy. Writing below works on it
/// together.
/// </summary>
public sealed partial class OutsideSessionViewModel : PageViewModel
{
    private readonly Action<SessionInfo> _opened;
    private readonly Action _changed;

    public OutsideSessionViewModel(AppServices services, OutsideSession session, Action<SessionInfo> opened, Action changed) : base(services, session.Title)
    {
        Session = session;
        _opened = opened;
        _changed = changed;
    }

    public OutsideSession Session { get; private set; }
    public ObservableCollection<OutsideLine> Lines { get; } = [];

    [ObservableProperty] private string _draft = "";
    [ObservableProperty] private bool _isWorking;

    public string Caption => $"Started in {Session.OriginTitle} · {Session.Cwd}";
    public string Explanation => $"Together, it stays one session shared with {Session.OriginTitle}, which shows what you write here once the session is opened there again. Taking it over, MindWheel goes on with a copy and the session in {Session.OriginTitle} stays as it was. Writing below works on it together.";
    public string? ActiveWarning => Session.ActiveNow ? $"{Session.OriginTitle} wrote to it in the last two minutes. While it works there, wait for it to finish before writing here." : null;
    public bool IsIgnored => Session.Ignored;
    public bool IsShown => !Session.Ignored;
    public bool CanSend => Draft.Trim().Length > 0 && !IsWorking;
    public override string EmptyText => "Nothing was said in it yet.";
    public override bool IsEmpty => HasLoaded && Lines.Count == 0;

    partial void OnDraftChanged(string value) => OnPropertyChanged(nameof(CanSend));
    partial void OnIsWorkingChanged(bool value) => OnPropertyChanged(nameof(CanSend));

    protected override async Task LoadCoreAsync()
    {
        var r = await Api.RunAsync("outside.get", Wire.Of(("id", Session.Id)));
        if (!r.Ok) throw new InvalidOperationException(string.IsNullOrWhiteSpace(r.Speech) ? "It isn't there any more." : r.Speech);
        if (r.Data.Obj("session") is { } s) Session = OutsideSession.Parse(s);
        Replace(Lines, r.Data.Objects("items").Select(OutsideLine.Parse).ToList());
        OnPropertyChanged(nameof(Caption));
        OnPropertyChanged(nameof(ActiveWarning));
        OnPropertyChanged(nameof(IsIgnored));
        OnPropertyChanged(nameof(IsShown));
    }

    [RelayCommand] private Task TogetherAsync() => ContinueAsync("together", null);
    [RelayCommand] private Task TakeOverAsync() => ContinueAsync("takeOver", null);

    [RelayCommand]
    private Task SendAsync()
    {
        var text = Draft.Trim();
        if (text.Length == 0) return Task.CompletedTask;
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
}
