using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using System.Text.Json.Nodes;

namespace MindWheel.Client.Platform;

/// <summary>
/// engine-host.md, Voice on the desktop: one owner of the microphone at a time. The Voice screen and a meeting's
/// capture claim it; the engine's <c>platform.speech.start</c> is then answered <c>unavailable</c>.
/// </summary>
public sealed class MicrophoneOwner
{
    public const string InUse = "The microphone is in use";
    private readonly object _gate = new();

    public string? Owner { get; private set; }
    public bool IsBusy => Owner is not null;

    /// <summary>True when <paramref name="owner"/> holds the microphone now (it was free or already its).</summary>
    public bool TryClaim(string owner)
    {
        lock (_gate)
        {
            if (Owner is not null && Owner != owner) return false;
            Owner = owner;
            return true;
        }
    }

    public void Release(string owner)
    {
        lock (_gate)
        {
            if (Owner == owner) Owner = null;
        }
    }
}

/// <summary>A toast's <c>action</c>: <c>&lt;screen&gt;</c> or <c>&lt;screen&gt;:&lt;id&gt;</c>, the id being everything after the first colon.</summary>
public sealed record ToastAction(string Screen, string? Id)
{
    public static ToastAction? Parse(string? action)
    {
        if (string.IsNullOrWhiteSpace(action)) return null;
        var i = action.IndexOf(':');
        return i < 0 ? new ToastAction(action.Trim(), null) : new ToastAction(action[..i].Trim(), action[(i + 1)..]);
    }
}

/// <summary>
/// Whether a <c>platform.notify</c> becomes a toast: Windows notifications on (This PC), and not while the window is
/// in front when the rules say "only when MindWheel isn't in front" (the engine on Windows can't tell). A test
/// notification asked for in Settings shows even then.
/// </summary>
public sealed class ToastGate(Func<DateTimeOffset>? clock = null)
{
    public static readonly TimeSpan TestWindow = TimeSpan.FromSeconds(10);
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly object _lock = new();
    private DateTimeOffset _testUntil = DateTimeOffset.MinValue;

    public bool ToastsOn { get; set; } = true;
    public bool OnlyInBackground { get; set; } = true;
    public bool WindowInFront { get; set; }

    public void ExpectTest()
    {
        lock (_lock) _testUntil = _now() + TestWindow;
    }

    public bool Allows()
    {
        if (!ToastsOn) return false;
        lock (_lock)
        {
            if (_now() < _testUntil)
            {
                _testUntil = DateTimeOffset.MinValue;
                return true;
            }
        }
        return !(OnlyInBackground && WindowInFront);
    }
}

/// <summary><c>platform.screen.text</c> <c>display</c>: missing or "all" (every display, primary first), "primary", or "1"…"n".</summary>
public sealed record DisplaySelection(bool All, int? Number)
{
    public static readonly DisplaySelection Every = new(true, null);
    public static readonly DisplaySelection Primary = new(false, null);

    public static DisplaySelection Parse(string? display) => display?.Trim().ToLowerInvariant() switch
    {
        null or "" or "all" => Every,
        "primary" => Primary,
        var n when int.TryParse(n, out var k) && k >= 1 => new DisplaySelection(false, k),
        var other => throw new RemoteException(ErrorCodes.BadParams, $"display \"{other}\" isn't all, primary or a display number."),
    };

    /// <summary>Which of <paramref name="count"/> displays (index 0 = primary) to read, in order.</summary>
    public IReadOnlyList<int> Indexes(int count)
    {
        if (All) return Enumerable.Range(0, count).ToList();
        if (Number is null) return count > 0 ? [0] : [];
        return Number.Value <= count ? [Number.Value - 1] : throw new RemoteException(ErrorCodes.BadParams, $"There is no display {Number}; this PC has {count}.");
    }
}

/// <summary><c>remote.status</c> and the <c>remote.changed</c> event: phone access.</summary>
public sealed record RemoteStatus(
    bool Enabled, string Status, string? Reason, int Port, string? Fingerprint, IReadOnlyList<string> Addresses,
    RemotePairing? Pairing, string? Paired, string? Failed, IReadOnlyList<RemoteDevice> Devices)
{
    public static RemoteStatus Parse(JsonObject o)
    {
        var pairing = o.Obj("pairing");
        var invite = pairing.Obj("invite");
        var outcome = o.Obj("outcome");
        return new RemoteStatus(
            o.Bool("enabled") == true, o.Str("status") ?? "off", o.Str("reason"), o.Int("port") ?? 7878, o.Str("fingerprint"), o.Strings("addresses"),
            pairing is null ? null : new RemotePairing(pairing.Text("code") ?? "", pairing.Str("expires"), invite?.Str("url")),
            outcome.Str("paired"), outcome.Str("failed"),
            o.Objects("devices").Select(d => new RemoteDevice(d.Text("id") ?? "", d.Str("name") ?? "Phone", d.Str("platform"), d.Str("paired"),
                d.Str("lastSeen"), d.Bool("connected") == true, d.Bool("push") == true)).ToList());
    }

    public string StatusTitle => Status switch
    {
        "running" => "Phones can connect",
        "starting" => "Starting…",
        "waiting" => Reason ?? "Waiting",
        "failed" => Reason ?? "Phone access failed",
        _ => "Off",
    };
}

/// <summary>A pairing code; <see cref="InviteUrl"/> is null until the shell's TLS front listens.</summary>
public sealed record RemotePairing(string Code, string? Expires, string? InviteUrl);

public sealed record RemoteDevice(string Id, string Name, string? Platform, string? Paired, string? LastSeen, bool Connected, bool Push);

/// <summary><c>desktop.tools</c>: what this PC has for MindWheel to work.</summary>
public sealed record DesktopTools(ToolCheck Claude, ToolCheck Git, ToolCheck Python, ToolCheck Plugin, ToolCheck KnowledgeBase, bool Ready)
{
    public static DesktopTools Parse(JsonObject o)
    {
        var claude = o.Obj("claude");
        var kb = o.Obj("knowledgeBase");
        return new DesktopTools(
            new ToolCheck("Claude Code", claude.Bool("found") == true && claude.Bool("signedIn") != false, claude.Str("path"),
                claude.Str("problem") ?? (claude.Bool("found") == true && claude.Bool("signedIn") == false ? "Not signed in. Run claude and sign in." : null), claude.Str("account")),
            Check("Git for Windows", o.Obj("git")),
            Check("Python", o.Obj("python")),
            Check("MindWheel plugin", o.Obj("plugin")),
            new ToolCheck("Knowledge base", kb.Bool("loaded") == true, kb.Str("path"), kb.Str("problem"), null),
            o.Bool("ready") == true);
    }

    private static ToolCheck Check(string title, JsonObject? o) => new(title, o.Bool("found") == true, o.Str("path"), o.Str("problem"), null);

    public IReadOnlyList<ToolCheck> All => [Claude, Git, Python, Plugin, KnowledgeBase];
}

public sealed record ToolCheck(string Title, bool Ok, string? Path, string? Problem, string? Account)
{
    public string Detail => Problem ?? Account ?? Path ?? (Ok ? "Found" : "Missing");
}
