using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace MindWheel.Client.Phones;

/// <summary>Where phones can reach this PC (<c>platform.network.addresses</c>) and when that changes (<c>platform.network.changed</c>).</summary>
public interface INetworkInfo
{
    NetworkAddresses Current();
    /// <summary>The network changed: a key that differs per network state, and whether there is any network.</summary>
    event Action<string, bool>? Changed;
}

public sealed record NetworkAddresses(IReadOnlyList<string> Addresses, string? TailscaleName)
{
    public string Key => string.Join(",", Addresses);
    public bool Up => Addresses.Count > 0;

    /// <summary>Private LAN addresses first, then Tailscale's (100.64.0.0/10), then the MagicDNS name; others last.</summary>
    public static NetworkAddresses From(IEnumerable<(IPAddress Address, string? DnsSuffix)> interfaces, string machineName)
    {
        var list = interfaces.Where(i => i.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(i.Address))
            .DistinctBy(i => i.Address.ToString()).ToList();
        string? tailscale = null;
        foreach (var (address, suffix) in list)
        {
            if (IsTailscale(address) && !string.IsNullOrWhiteSpace(suffix) && suffix.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase))
                tailscale = $"{machineName.ToLowerInvariant()}.{suffix.Trim('.')}";
        }
        var ordered = list.OrderBy(i => Rank(i.Address)).Select(i => i.Address.ToString()).ToList();
        if (tailscale is not null) ordered.Add(tailscale);
        return new NetworkAddresses(ordered, tailscale);
    }

    private static int Rank(IPAddress a) => IsPrivate(a) ? 0 : IsTailscale(a) ? 1 : IsLinkLocal(a) ? 3 : 2;

    public static bool IsPrivate(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static bool IsTailscale(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 100 && b[1] >= 64 && b[1] <= 127;
    }

    private static bool IsLinkLocal(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return b[0] == 169 && b[1] == 254;
    }
}

/// <summary>The machine's interfaces, and <see cref="NetworkChange"/> for changes (sent once per new state).</summary>
public sealed class SystemNetworkInfo : INetworkInfo, IDisposable
{
    private string? _lastKey;

    public SystemNetworkInfo()
    {
        NetworkChange.NetworkAddressChanged += OnChanged;
        NetworkChange.NetworkAvailabilityChanged += OnAvailability;
    }

    public event Action<string, bool>? Changed;

    public NetworkAddresses Current()
    {
        var found = new List<(IPAddress, string?)>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties props;
            try
            {
                props = nic.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }
            string? suffix = null;
            try
            {
                suffix = props.DnsSuffix;
            }
            catch (PlatformNotSupportedException)
            {
            }
            foreach (var u in props.UnicastAddresses) found.Add((u.Address, suffix));
        }
        return NetworkAddresses.From(found, Environment.MachineName);
    }

    private void OnAvailability(object? sender, NetworkAvailabilityEventArgs e) => OnChanged(sender, e);

    private void OnChanged(object? sender, EventArgs e)
    {
        var now = Current();
        if (now.Key == _lastKey) return;
        _lastKey = now.Key;
        Changed?.Invoke(now.Key, now.Up);
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnAvailability;
    }
}
