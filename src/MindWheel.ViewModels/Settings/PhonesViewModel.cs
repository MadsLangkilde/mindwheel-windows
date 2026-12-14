using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Connection;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

/// <summary>
/// Settings → Phones and onboarding's phone step: phone access on or off, its port, the pairing code and its QR
/// (<c>invite.url</c>, which comes once the shell's TLS front listens, by <c>remote.changed</c>), and paired phones.
/// </summary>
public sealed partial class PhonesViewModel : PageViewModel
{
    public PhonesViewModel(AppServices services) : base(services, "Phones")
    {
        On("remote.changed", e => Apply(RemoteStatus.Parse(e.Data)));
    }

    public ObservableCollection<RemoteDevice> Devices { get; } = [];

    [ObservableProperty] private RemoteStatus? _status;
    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private int _port = 7878;
    [ObservableProperty] private string? _pairingCode;
    [ObservableProperty] private string? _inviteUrl;
    [ObservableProperty] private string? _outcome;

    public string StatusTitle => Status?.StatusTitle ?? "";
    public bool IsPairing => PairingCode is not null;
    public bool WaitingForInvite => PairingCode is not null && InviteUrl is null;
    public override bool IsEmpty => Devices.Count == 0;
    public override string EmptyText => "No phone is paired.";

    partial void OnStatusChanged(RemoteStatus? value) => OnPropertyChanged(nameof(StatusTitle));
    partial void OnPairingCodeChanged(string? value) => Changed();
    partial void OnInviteUrlChanged(string? value) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(IsPairing));
        OnPropertyChanged(nameof(WaitingForInvite));
    }

    protected override async Task LoadCoreAsync() => Apply(RemoteStatus.Parse(await Services.Rpc.CallAsync("remote.status")));

    public void Apply(RemoteStatus s)
    {
        Status = s;
        Enabled = s.Enabled;
        Port = s.Port;
        PairingCode = s.Pairing?.Code is { Length: > 0 } code ? code : null;
        InviteUrl = s.Pairing?.InviteUrl;
        Outcome = s.Paired is { } name ? $"{name} paired." : s.Failed;
        Replace(Devices, s.Devices);
        OnPropertyChanged(nameof(IsEmpty));
    }

    private async Task CallAsync(string method, System.Text.Json.Nodes.JsonObject? p = null)
    {
        try
        {
            Apply(RemoteStatus.Parse(await Services.Rpc.CallAsync(method, p)));
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }

    /// <summary>A new 6-digit code; turns phone access on. The QR appears when <c>remote.changed</c> brings the invite.</summary>
    [RelayCommand] private Task ShowPairingAsync() => CallAsync("remote.pairing.show");
    [RelayCommand] private Task HidePairingAsync() => CallAsync("remote.pairing.hide");

    [RelayCommand]
    private async Task RenameAsync(RemoteDevice device)
    {
        var name = await Services.Dialogs.PromptAsync("Rename phone", "Name", device.Name);
        if (!string.IsNullOrWhiteSpace(name)) await CallAsync("remote.device.rename", Wire.Of(("id", device.Id), ("name", name.Trim())));
    }

    [RelayCommand]
    private async Task RemoveAsync(RemoteDevice device)
    {
        if (!await Services.Dialogs.ConfirmAsync($"Remove {device.Name}? It will have to pair again.", "Remove")) return;
        await CallAsync("remote.device.remove", Wire.Of(("id", device.Id)));
    }

    [RelayCommand]
    private async Task SaveAccessAsync()
    {
        if (await Try(async () =>
            {
                await Services.Rpc.SettingsSetAsync("remote.port", Port);
                await Services.Rpc.SettingsSetAsync("remote.enabled", Enabled);
            }))
            await LoadAsync();
    }
}
