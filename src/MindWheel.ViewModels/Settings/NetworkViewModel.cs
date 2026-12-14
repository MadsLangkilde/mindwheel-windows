using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

public sealed record NetworkPerson(string Id, string Name, string Email, string Status, string Words, IReadOnlyList<string> Devices, bool Connected)
{
    public string Caption => string.Join(" · ", new[] { Email, Status switch { "owner" => "Owner", "blocked" => "Blocked", _ => "Approved" }, Connected ? "Connected now" : "" }.Where(x => x.Length > 0));
    public bool IsBlocked => Status == "blocked";
    public static NetworkPerson Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("name") ?? "", o.Str("email") ?? "", o.Str("status") ?? "approved",
        o.Str("words") ?? "", o.Strings("devices"), o.Strings("connected").Count > 0 || o.Objects("connected").Any());
}

public sealed record JoinRequest(string Id, string Name, string Email, string Device, string Words, bool Waiting)
{
    /// <summary>The words both screens show, to check it is really them.</summary>
    public string Caption => string.Join(" · ", new[] { Email, Device, Words.Length > 0 ? $"“{Words}”" : "" }.Where(x => x.Length > 0));
    public static JoinRequest Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("name") ?? "", o.Str("email") ?? "", o.Str("device") ?? "", o.Str("words") ?? "", o.Bool("waiting") ?? true);
}

public sealed record NetworkInvite(string Code, string Note, string Link, string? Expires, int UsesLeft)
{
    public static NetworkInvite Parse(JsonObject o) => new(o.Text("code") ?? "", o.Str("note") ?? "", o.Str("link") ?? "", o.Text("expires"), o.Int("usesLeft") ?? 1);
}

/// <summary>
/// Settings → Other people (the owner's side of sharing factories with other people's MindWheels): who may join,
/// people and their requests, invites. Connecting to someone else's MindWheel needs the Mac's network dialer and
/// isn't offered on Windows.
/// </summary>
public sealed partial class NetworkViewModel : PageViewModel
{
    public NetworkViewModel(AppServices services) : base(services, "Other People") => ReloadOn("network.changed");

    public ObservableCollection<NetworkPerson> People { get; } = [];
    public ObservableCollection<JoinRequest> Requests { get; } = [];
    public ObservableCollection<NetworkInvite> Invites { get; } = [];
    public ObservableCollection<Choice> JoiningChoices { get; } = [];

    [ObservableProperty] private string _joining = "";
    [ObservableProperty] private bool _advertise;
    [ObservableProperty] private string _ownerName = "";
    [ObservableProperty] private string _ownerEmail = "";
    [ObservableProperty] private string _ownerWords = "";
    [ObservableProperty] private string _inviteNote = "";
    private bool _loading;

    public override bool IsEmpty => false;
    public bool HasRequests => Requests.Count > 0;

    protected override async Task LoadCoreAsync()
    {
        _loading = true;
        try
        {
            Apply(await Api.NetworkAsync());
        }
        finally
        {
            _loading = false;
        }
    }

    private void Apply(JsonObject r)
    {
        OwnerName = r.Obj("owner").Str("name") ?? "";
        OwnerEmail = r.Obj("owner").Str("email") ?? "";
        OwnerWords = r.Obj("owner").Str("words") ?? "";
        Joining = r.Obj("settings").Str("joining") ?? "";
        Advertise = r.Obj("settings").Bool("advertise") == true;
        Replace(JoiningChoices, r.Objects("joiningChoices").Select(c => new Choice(c.Text("id") ?? "", c.Str("title") ?? "")));
        Replace(People, r.Objects("people").Select(NetworkPerson.Parse));
        Replace(Requests, r.Objects("requests").Select(JoinRequest.Parse).Where(q => q.Waiting));
        Replace(Invites, r.Objects("invites").Select(NetworkInvite.Parse));
        OnPropertyChanged(nameof(HasRequests));
    }

    partial void OnJoiningChanged(string value) => SaveSetting(("joining", value));
    partial void OnAdvertiseChanged(bool value) => SaveSetting(("advertise", value));

    private void SaveSetting((string, object?) change)
    {
        if (_loading) return;
        _ = Try(async () => Apply(await Api.NetworkSaveAsync(Wire.Of(change))));
    }

    [RelayCommand]
    private async Task SaveOwnerAsync()
    {
        await Try(async () => Apply(await Api.NetworkSaveAsync(Wire.Of(("name", OwnerName.Trim()), ("email", OwnerEmail.Trim())))), "Saved.");
    }

    [RelayCommand] private Task AllowAsync(JoinRequest r) => DecideAsync(r, "allow");
    [RelayCommand] private Task DenyAsync(JoinRequest r) => DecideAsync(r, "deny");
    [RelayCommand] private Task BlockRequestAsync(JoinRequest r) => DecideAsync(r, "block");

    private async Task DecideAsync(JoinRequest r, string decision)
    {
        if (await Try(() => Api.NetworkDecideAsync(r.Id, decision))) await LoadAsync();
    }

    [RelayCommand]
    private async Task BlockAsync(NetworkPerson p)
    {
        if (await Try(() => Api.NetworkPersonAsync(p.Id, p.IsBlocked ? "approved" : "blocked", false))) await LoadAsync();
    }

    [RelayCommand]
    private async Task ForgetAsync(NetworkPerson p)
    {
        if (!await Services.Dialogs.ConfirmAsync($"Forget {p.Name}?", "Forget")) return;
        if (await Try(() => Api.NetworkPersonAsync(p.Id, null, true))) await LoadAsync();
    }

    [RelayCommand]
    private async Task InviteAsync()
    {
        try
        {
            var r = await Api.NetworkInviteAsync(InviteNote.Trim().Length > 0 ? InviteNote.Trim() : null, null);
            InviteNote = "";
            Services.Notices.Show($"Invite made: {r.Str("link") ?? r.Text("code")}", NoticeKind.Success);
            await LoadAsync();
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    [RelayCommand]
    private async Task RevokeAsync(NetworkInvite invite)
    {
        if (await Try(() => Api.NetworkInviteRevokeAsync(invite.Code))) await LoadAsync();
    }
}
