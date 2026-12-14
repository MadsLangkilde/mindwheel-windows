using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using MindWheel.Client.Api;
using MindWheel.Client.Actions;
using MindWheel.Client.Connection;
using MindWheel.Client.Engine;
using MindWheel.Client.Json;
using MindWheel.Client.Phones;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Knowledge;
using MindWheel.ViewModels.Settings;
using MindWheel.ViewModels.Shell;

namespace MindWheel.Integration.Tests;

/// <summary>The shell's real client and view models against the real engine (MINDWHEEL_ENGINE).</summary>
public class RealEngineTests
{

    private static async Task<EngineFixture> StartAsync(bool tls = true)
    {
        var f = new EngineFixture(tls);
        await f.StartAsync();
        return f;
    }

    private static MindWheelApi Api(EngineFixture f) => new(f.Rpc, new ActionRunner(f.Rpc, _ => Task.FromResult(true)));

    [EngineFact]
    public async Task FindsOrStartsTheEngineAndSaysHelloAsADesktop()
    {
        await using var f = await StartAsync();
        Assert.True(f.StartedByLocator);
        var info = EngineInfo.Parse(File.ReadAllText(f.EngineJson))!;
        Assert.Equal(64, info.Token.Length);
        Assert.Equal(EngineInfo.KnownVersion, info.Version);
        var hello = ((ConnectionState.Connected)f.Connection.State).Hello;
        Assert.True(hello.Desktop);
        Assert.Contains(hello.Scopes, s => s.Id == "demo");
        Assert.Empty(PlatformServiceDispatcher.Missing(hello.Services));
        Assert.Equal(info, f.Locator.Running());
        var (again, started) = await f.Locator.FindOrStartAsync(CancellationToken.None);
        Assert.False(started);
        Assert.Equal(info.Port, again.Port);
    }

    [EngineFact]
    public async Task KnowledgeBaseMethods()
    {
        await using var f = await StartAsync();
        var api = Api(f);
        var structure = (await api.StructureAsync("demo"))!;
        Assert.Contains(structure.Sections(Mode.Plan), s => s.Id == "facts");
        var facts = await api.EntriesAsync("demo", "facts");
        Assert.Contains(facts, e => e.Title == "The engine runs on Windows");
        var id = await api.NewEntryAsync("demo", "decisions", "Ship the Windows shell", "From the integration test");
        Assert.False(string.IsNullOrEmpty(id));
        EntryDetail entry;
        try
        {
            entry = await api.EntryAsync(id);
        }
        catch (RemoteException e)
        {
            throw new Xunit.Sdk.XunitException($"entry.new answered id \"{id}\", which entry.get refuses ({e.Code}: {e.Message}).");
        }
        Assert.Equal("Ship the Windows shell", entry.Title);
        var saved = await api.SaveEntryAsync(id, new JsonObject(), "New body.");
        Assert.Equal(id, saved.Text("id") ?? id);
        Assert.Contains("New body.", (await api.EntryAsync(id)).Body);
        Assert.Contains(await api.EntriesAsync("demo", "decisions"), e => e.Id == id);
    }

    [EngineFact]
    public async Task DesktopStateAndSettings()
    {
        await using var f = await StartAsync();
        var state = await f.Rpc.DesktopStateAsync();
        Assert.Contains(state.Mode, new[] { "plan", "build" });
        Assert.Null(state.LoadError);
        Assert.True(state.NeedsYou.Count >= 0);

        var all = await f.Rpc.SettingsGetAsync();
        Assert.True(all.ContainsKey(DesktopKeys.KeepWorkingInBackground), all.ToJsonString());
        var set = await f.Rpc.SettingsSetAsync("user.name", "Integration Test");
        Assert.Equal("Integration Test", set.Str("value"));
        Assert.Equal("Integration Test", (await f.Rpc.SettingsGetAsync("user.name")).Str("value"));
        await Assert.ThrowsAsync<RemoteException>(() => f.Rpc.SettingsSetAsync("remote.port", "not a port"));

        await f.Rpc.DesktopModeAsync("build");
        var ev = await f.EventAsync("desktop.state", e => e.Data.Str("mode") == "build");
        Assert.Equal("build", DesktopState.Parse(ev.Data).Mode);

        var tools = DesktopTools.Parse(await f.Rpc.CallAsync("desktop.tools"));
        Assert.True(tools.KnowledgeBase.Ok, tools.KnowledgeBase.Detail);
    }

    [EngineFact]
    public async Task TheEngineCallsTheShellsServices()
    {
        await using var f = await StartAsync();
        await EngineFixture.Until(() => f.Services.Calls.Contains("voices"), TimeSpan.FromSeconds(10), () => "The engine never asked platform.voices.");
        var outcome = await Api(f).RunAsync("app.show", Wire.Of(("screen", "facts")));
        Assert.True(outcome.Ok, outcome.Speech);
        var show = await f.EventAsync("desktop.show");
        Assert.Equal("facts", show.Data.Str("screen"));
    }

    [EngineFact]
    public async Task UnavailableFeaturesSayWhy()
    {
        await using var f = await StartAsync();
        var e = await Assert.ThrowsAsync<RemoteException>(() => f.Rpc.CallAsync("meeting.get", Wire.Of(("meeting", "x"))));
        Assert.Equal(ErrorCodes.Unavailable, e.Code);
        Assert.False(string.IsNullOrWhiteSpace(e.UserMessage()));
    }

    [EngineFact]
    public async Task APhonePairsThroughTheShellsTlsFront()
    {
        await using var f = await StartAsync(tls: true);
        var port = EngineFixture.FreePort();
        await f.Rpc.SettingsSetAsync("remote.port", port);
        await f.Rpc.SettingsSetAsync("remote.enabled", true);
        await EngineFixture.Until(() => f.Phones.IsListening, TimeSpan.FromSeconds(10), () => "The engine never asked platform.phones.listen.");
        Assert.Equal(port, f.Phones.Port);

        var shown = RemoteStatus.Parse(await f.Rpc.CallAsync("remote.pairing.show"));
        var code = shown.Pairing?.Code;
        Assert.Matches("^[0-9]{6}$", code);
        RemoteStatus status = shown;
        await EngineFixture.Until(() =>
        {
            var latest = f.Events.LastOrDefault(e => e.Name == "remote.changed");
            if (latest is not null) status = RemoteStatus.Parse(latest.Data);
            return status.Pairing?.InviteUrl is not null || shown.Pairing?.InviteUrl is not null;
        }, TimeSpan.FromSeconds(10), () => "No invite URL came.");
        var invite = status.Pairing?.InviteUrl ?? shown.Pairing!.InviteUrl!;
        Assert.StartsWith("kb://pair?", invite);
        var fingerprint = System.Web.HttpUtility.ParseQueryString(new Uri(invite.Replace("kb://pair", "https://x/pair")).Query)["fp"];
        Assert.Equal(PhoneCertificates.Fingerprint(new EphemeralCertificateSource().GetOrCreate()).Length, fingerprint!.Length);

        using var phone = new ClientWebSocket();
        phone.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
            cert is not null && PhoneCertificates.Fingerprint(new X509Certificate2(cert)) == fingerprint;
        await phone.ConnectAsync(new Uri($"wss://127.0.0.1:{port}/"), new CancellationTokenSource(10000).Token);
        var paired = await CallAsync(phone, "1", "pair", Wire.Of(("code", code), ("name", "Test Phone"), ("platform", "android")));
        var token = paired.Obj("result").Str("token");
        Assert.False(string.IsNullOrEmpty(token), paired.ToJsonString());
        var hello = await CallAsync(phone, "2", "hello", Wire.Of(("token", token), ("platform", "android")));
        Assert.NotNull(hello.Obj("result"));
        Assert.NotEqual(true, hello.Obj("result").Bool("desktop"));

        var after = RemoteStatus.Parse(await f.Rpc.CallAsync("remote.status"));
        Assert.Contains(after.Devices, d => d.Name == "Test Phone" && d.Connected);
        await phone.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);

        await f.Rpc.SettingsSetAsync("remote.enabled", false);
        await EngineFixture.Until(() => !f.Phones.IsListening, TimeSpan.FromSeconds(10), () => "The engine never asked platform.phones.stop.");
    }

    [EngineFact]
    public async Task TheWindowsViewModelsWorkAgainstTheEngine()
    {
        await using var f = new EngineFixture();
        var shell = new ShellViewModel(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), f.Connection, frames: f.Connection.Rpc);
        await f.StartAsync();
        await EngineFixture.Until(() => shell.IsConnected && shell.Sidebar.Count > 0 && shell.Page is not null, TimeSpan.FromSeconds(10), () => "The window didn't come up.");
        Assert.Equal("demo", shell.Services.Scope);

        var facts = new FactsViewModel(shell.Services);
        await facts.LoadAsync();
        Assert.Null(facts.Error);
        Assert.Contains(facts.Entries, e => e.Title == "The engine runs on Windows");

        var decisions = new EntryListViewModel(shell.Services, "decisions", "Decisions") { NewTitle = "Keep the relay portable" };
        await decisions.CreateCommand.ExecuteAsync(null);
        Assert.Contains(decisions.Entries, e => e.Title == "Keep the relay portable");

        var settings = new SettingsViewModel(shell.Services);
        await settings.LoadAsync();
        Assert.Null(settings.Error);
        Assert.NotNull(settings.Phones.Status);

        var onboarding = new OnboardingViewModel(shell.Services);
        await onboarding.LoadAsync();
        Assert.Equal(5, onboarding.Tools.Count);

        shell.Dispose();
    }

    private static async Task<JsonObject> CallAsync(ClientWebSocket ws, string id, string method, JsonObject p)
    {
        var bytes = Encoding.UTF8.GetBytes(new RemoteMessage.Request(id, method, p).Encode());
        await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        var buffer = new byte[256 * 1024];
        using var timeout = new CancellationTokenSource(10000);
        while (true)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buffer, timeout.Token);
                ms.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage);
            if (r.MessageType != WebSocketMessageType.Text) continue;
            var o = Wire.ParseObject(Encoding.UTF8.GetString(ms.ToArray()));
            if (o?.Text("id") == id) return o;
        }
    }
}
