using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

/// <summary>A kind of notification as a switch, with its line under it.</summary>
public sealed partial class NotificationKindRow(NotificationKindInfo kind, Action<NotificationKindRow> changed) : ObservableObject
{
    public string Id { get; } = kind.Id;
    public string Title { get; } = kind.Title;
    public string Detail { get; } = kind.Detail;
    public bool HasDetail => Detail.Length > 0;
    [ObservableProperty] private bool _isOn = kind.On;
    internal bool Quiet;

    partial void OnIsOnChanged(bool value)
    {
        if (!Quiet) changed(this);
    }
}

/// <summary>A project that can be muted: nothing is shown for its sessions and pull requests.</summary>
public sealed partial class MutedProjectRow(NotificationProject project, bool muted, Action<MutedProjectRow> changed) : ObservableObject
{
    public string Scope { get; } = project.Scope;
    public string Title { get; } = project.Title;
    [ObservableProperty] private bool _isMuted = muted;
    internal bool Quiet;

    partial void OnIsMutedChanged(bool value)
    {
        if (!Quiet) changed(this);
    }
}

/// <summary>
/// Settings → Notifications (<c>notifications.rules</c>): which kinds MindWheel tells you about, only while it isn't in
/// front, at most one per session in a while, quiet hours and muted projects. Each change is saved at once. Hidden with
/// an engine from before the rules.
/// </summary>
public sealed partial class NotificationSettingsViewModel : PageViewModel
{
    private readonly Func<bool> _toastsOn;
    private bool _showing;

    public NotificationSettingsViewModel(AppServices services, Func<bool>? toastsOn = null) : base(services, "Notifications") =>
        _toastsOn = toastsOn ?? (() => true);

    public const string Intro = "MindWheel tells you when something needs you while you're elsewhere. Only what matters is on to begin with.";
    public const string OnlyInBackgroundTitle = "Only when MindWheel isn't the window in front";
    public const string PerSessionTitle = "At most one per session";
    public const string PerSessionNote = "A newer question from the same session replaces the one still showing.";
    public const string QuietHoursTitle = "Hold notifications back at night";
    public const string QuietHoursNote = "Everything waits except the usage limit.";
    public const string MutedNote = "Nothing is shown for a muted project's sessions and pull requests.";
    public const string NoProjects = "No projects yet.";
    public const string TestTitle = "Send a Test Notification";
    public const string UnavailableText = "This PC can't show MindWheel's notifications now.";

    public ObservableCollection<NotificationKindRow> Kinds { get; } = [];
    public ObservableCollection<Choice> MinuteChoices { get; } = [];
    public ObservableCollection<MutedProjectRow> Projects { get; } = [];

    /// <summary>The engine has the rules: the section shows.</summary>
    [ObservableProperty] private bool _isAvailable;
    /// <summary>The engine can't show notifications on this computer.</summary>
    [ObservableProperty] private bool _cantNotify;
    [ObservableProperty] private bool _onlyInBackground = true;
    /// <summary>The per-session limit's picker value: minutes as text ("0" for no limit).</summary>
    [ObservableProperty] private string _perSessionMinutes = "10";
    [ObservableProperty] private bool _quietHours;
    [ObservableProperty] private TimeSpan _quietFrom = TimeSpan.FromHours(22);
    [ObservableProperty] private TimeSpan _quietTo = TimeSpan.FromHours(7);

    public bool HasNoProjects => Projects.Count == 0;

    protected override async Task LoadCoreAsync()
    {
        try
        {
            var r = await Api.RunAsync("notifications.rules");
            if (r.Ok) Show(NotificationRules.Parse(r.Data));
            else IsAvailable = false;
        }
        catch (Exception)
        {
            // An engine from before the rules: the section stays hidden.
            IsAvailable = false;
        }
    }

    private void Show(NotificationRules rules)
    {
        if (!rules.IsKnown)
        {
            IsAvailable = false;
            return;
        }
        _showing = true;
        try
        {
            if (Kinds.Select(k => k.Id).SequenceEqual(rules.Kinds.Select(k => k.Id)))
            {
                foreach (var (row, kind) in Kinds.Zip(rules.Kinds))
                {
                    row.Quiet = true;
                    row.IsOn = kind.On;
                    row.Quiet = false;
                }
            }
            else
            {
                Replace(Kinds, rules.Kinds.Select(k => new NotificationKindRow(k, KindChanged)));
            }
            Replace(MinuteChoices, NotificationRules.ChoicesIncluding(rules.MinuteChoices, rules.PerSessionMinutes)
                .Select(m => new Choice(m.ToString(System.Globalization.CultureInfo.InvariantCulture), NotificationRules.MinutesTitle(m))));
            PerSessionMinutes = rules.PerSessionMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            OnlyInBackground = rules.OnlyInBackground;
            QuietHours = rules.QuietHours;
            QuietFrom = rules.QuietFrom;
            QuietTo = rules.QuietTo;
            var projects = rules.Projects.ToList();
            foreach (var muted in rules.MutedScopes)
                if (projects.All(p => p.Scope != muted)) projects.Add(new NotificationProject(muted, muted));
            Replace(Projects, projects.Select(p => new MutedProjectRow(p, rules.MutedScopes.Contains(p.Scope), ProjectChanged)));
            OnPropertyChanged(nameof(HasNoProjects));
            CantNotify = !rules.Available;
            IsAvailable = true;
        }
        finally
        {
            _showing = false;
        }
        Services.Desktop?.NotificationRulesChanged(rules.OnlyInBackground);
    }

    private void KindChanged(NotificationKindRow row) => _ = SetAsync(new JsonObject { ["kinds"] = new JsonObject { [row.Id] = row.IsOn } });

    private void ProjectChanged(MutedProjectRow row) =>
        _ = SetAsync(new JsonObject { ["mutedScopes"] = new JsonArray(Projects.Where(p => p.IsMuted).Select(p => (JsonNode)JsonValue.Create(p.Scope)!).ToArray()) });

    partial void OnOnlyInBackgroundChanged(bool value) => Change("onlyInBackground", value);
    partial void OnQuietHoursChanged(bool value) => Change("quietHours", value);
    partial void OnQuietFromChanged(TimeSpan value) => Change("quietFrom", NotificationRules.Clock(value));
    partial void OnQuietToChanged(TimeSpan value) => Change("quietTo", NotificationRules.Clock(value));

    partial void OnPerSessionMinutesChanged(string? oldValue, string newValue)
    {
        // A list's selection goes empty while its items are replaced, and its two-way binding writes that back: keep the value.
        if (newValue is null)
        {
            var showing = _showing;
            _showing = true;
            PerSessionMinutes = oldValue ?? "10";
            _showing = showing;
            return;
        }
        if (int.TryParse(newValue, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m)) Change("perSessionMinutes", m);
    }

    private void Change(string key, JsonNode? value)
    {
        if (_showing || !IsAvailable) return;
        _ = SetAsync(new JsonObject { [key] = value });
    }

    /// <summary>Saves the fields given (<c>set</c>); the rest keep their value.</summary>
    private async Task SetAsync(JsonObject set)
    {
        var r = await RunActionAsync("notifications.rules", Wire.Of(("set", set)), reload: false, announce: false);
        if (r?.Ok == true) Show(NotificationRules.Parse(r.Data));
        else await LoadAsync();
    }

    /// <summary>A sample past the rules (<c>test: true</c>), so you see how one looks.</summary>
    [RelayCommand]
    private async Task SendTestAsync()
    {
        if (!_toastsOn())
        {
            Services.Notices.Show("Windows notifications are off for MindWheel. Turn them on under This PC, then try again.", NoticeKind.Problem);
            return;
        }
        Services.Desktop?.ExpectTestNotification();
        var r = await RunActionAsync("notifications.rules", Wire.Of(("test", true)), reload: false, announce: false);
        if (r?.Ok != true) return;
        if (r.Data.Bool("available") == false) Services.Notices.Show(string.IsNullOrWhiteSpace(r.Speech) ? UnavailableText : r.Speech, NoticeKind.Problem);
        else Services.Notices.Show(string.IsNullOrWhiteSpace(r.Speech) ? "Sent a test notification." : r.Speech, NoticeKind.Success);
    }
}
