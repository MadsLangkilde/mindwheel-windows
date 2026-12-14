using MindWheel.Client.Connection;
using MindWheel.Client.Engine;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Tests.Shared;

namespace MindWheel.Client.Tests;

/// <summary>Files and processes in memory. Starting the engine writes engine.json after <see cref="StartsAfterPolls"/> polls.</summary>
internal sealed class FakeEnvironment : IEngineEnvironment
{
    public string EngineJsonPath => "/appdata/MindWheel/engine.json";
    public string EngineExecutablePath => "/app/mindwheel-engine.exe";
    public int CurrentProcessId => 100;
    public string? Json;
    public bool ExeExists = true;
    public HashSet<int> Running = [];
    public List<IReadOnlyList<string>> Starts = [];
    public int StartsAfterPolls = 3;
    public string? JsonAfterStart;
    public int NextPid = 500;
    public int Polls;
    public TimeSpan Waited;
    private int _countdown = -1;

    public string? ReadAllText(string path) => path == EngineJsonPath ? Json : null;
    public bool FileExists(string path) => path == EngineExecutablePath && ExeExists;
    public bool IsProcessRunning(int pid) => Running.Contains(pid);
    public HashSet<int> DeadPorts = [];
    public bool PortAnswers(int port) => !DeadPorts.Contains(port);

    public int StartEngine(string executable, IReadOnlyList<string> arguments)
    {
        Starts.Add(arguments);
        _countdown = StartsAfterPolls;
        return NextPid;
    }

    public Task DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        Polls++;
        Waited += delay;
        if (_countdown > 0 && --_countdown == 0 && JsonAfterStart is not null)
        {
            Json = JsonAfterStart;
            Running.Add(NextPid);
        }
        return Task.CompletedTask;
    }

    public static string EngineJson(int port, string token, int pid) => $$"""{"port": {{port}}, "token": "{{token}}", "pid": {{pid}}, "version": 1}""";
}

public class EngineLocatorTests
{
    [Fact]
    public void ParsesEngineJson()
    {
        var info = EngineInfo.Parse("""{"port": 51234, "token": "ab12", "pid": 4321, "version": 1}""")!;
        Assert.Equal(new Uri("ws://127.0.0.1:51234/"), info.Uri);
        Assert.Null(EngineInfo.Parse("""{"port": 0, "token": "x", "pid": 1}"""));
        Assert.Null(EngineInfo.Parse("""{"port": 5, "pid": 1}"""));
        Assert.Null(EngineInfo.Parse("garbage"));
        Assert.Null(EngineInfo.Parse(null));
    }

    [Fact]
    public async Task UsesTheRunningEngine()
    {
        var env = new FakeEnvironment { Json = FakeEnvironment.EngineJson(5000, "t", 42), Running = [42] };
        var (info, started) = await new EngineLocator(env).FindOrStartAsync(CancellationToken.None);
        Assert.False(started);
        Assert.Equal(5000, info.Port);
        Assert.Empty(env.Starts);
    }

    [Fact]
    public async Task StartsTheEngineWhenItsPidIsGone()
    {
        var env = new FakeEnvironment { Json = FakeEnvironment.EngineJson(5000, "old", 42), JsonAfterStart = FakeEnvironment.EngineJson(6000, "new", 500) };
        var (info, started) = await new EngineLocator(env).FindOrStartAsync(CancellationToken.None);
        Assert.True(started);
        Assert.Equal("new", info.Token);
        Assert.Equal(["--parent", "100"], env.Starts.Single());
    }

    [Fact]
    public async Task StartsTheEngineWhenItsPortDoesNotAnswer()
    {
        var env = new FakeEnvironment { Json = FakeEnvironment.EngineJson(5000, "old", 42), Running = [42], DeadPorts = [5000], JsonAfterStart = FakeEnvironment.EngineJson(6000, "new", 500) };
        var (info, started) = await new EngineLocator(env).FindOrStartAsync(CancellationToken.None);
        Assert.True(started);
        Assert.Equal(6000, info.Port);
    }

    [Fact]
    public void ANewerEngineFileMeansUpdateTheShell()
    {
        var env = new FakeEnvironment { Json = "{\"port\": 5000, \"token\": \"t\", \"pid\": 42, \"version\": 2}", Running = [42] };
        var e = Assert.Throws<EngineProblemException>(() => new EngineLocator(env).Running());
        Assert.Equal(EngineProblemKind.TooNew, e.Kind);
        Assert.Equal(ConnectionProblem.Kinds.ShellTooOld, ConnectionProblem.From(e).Kind);
        Assert.True(ConnectionProblem.From(e).NeedsUser);
    }

    [Fact]
    public async Task StartsTheEngineWhenThereIsNoFile()
    {
        var env = new FakeEnvironment { JsonAfterStart = FakeEnvironment.EngineJson(6000, "new", 500) };
        var (info, _) = await new EngineLocator(env).FindOrStartAsync(CancellationToken.None);
        Assert.Equal(6000, info.Port);
    }

    [Fact]
    public async Task GivesUpAfterTenSeconds()
    {
        var env = new FakeEnvironment();
        var e = await Assert.ThrowsAsync<EngineProblemException>(() => new EngineLocator(env).FindOrStartAsync(CancellationToken.None));
        Assert.Equal(EngineProblemKind.DidNotStart, e.Kind);
        Assert.InRange(env.Waited, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10.5));
    }

    [Fact]
    public async Task SaysSoWhenTheEngineIsMissing()
    {
        var env = new FakeEnvironment { ExeExists = false };
        var e = await Assert.ThrowsAsync<EngineProblemException>(() => new EngineLocator(env).FindOrStartAsync(CancellationToken.None));
        Assert.Equal(EngineProblemKind.Missing, e.Kind);
        Assert.Equal(ConnectionProblem.Kinds.EngineMissing, ConnectionProblem.From(e).Kind);
    }
}

public class ConnectionMachineTests
{
    [Fact]
    public void BackoffFollowsTheProtocol()
    {
        var b = Backoff.Default;
        Assert.Equal([1, 2, 5, 10, 10], Enumerable.Range(1, 5).Select(i => (int)b.Delay(i).TotalSeconds));
    }

    [Fact]
    public void TurnsUnreachableAfterFourFailuresAndResetsOnConnect()
    {
        var m = new ConnectionMachine();
        var now = DateTimeOffset.UnixEpoch;
        var problem = new ConnectionProblem(ConnectionProblem.Kinds.Refused);
        for (var i = 1; i <= 3; i++) Assert.IsType<ConnectionState.Reconnecting>(m.Failed(problem, now).State);
        var (state, delay) = m.Failed(problem, now);
        Assert.IsType<ConnectionState.Unreachable>(state);
        Assert.Equal(TimeSpan.FromSeconds(10), delay);
        m.Connected(new FakeEngine().Hello, new EngineInfo(1, "t", 1, 1));
        Assert.Equal(0, m.Failures);
        Assert.True(m.EverConnected);
    }

    [Fact]
    public void ProblemsTheUserMustFixWaitLongest()
    {
        var m = new ConnectionMachine();
        var (state, delay) = m.Failed(new ConnectionProblem(ConnectionProblem.Kinds.EngineMissing, "gone"), DateTimeOffset.UnixEpoch);
        Assert.IsType<ConnectionState.Unreachable>(state);
        Assert.Equal(TimeSpan.FromSeconds(10), delay);
    }
}

public class EngineConnectionTests
{
    private static (EngineConnection Conn, FakeEngine Engine, FakeConnector Connector, FakeEnvironment Env, List<TimeSpan> Delays) Make(string token = "secret")
    {
        var engine = new FakeEngine(token);
        var connector = new FakeConnector(engine);
        var env = new FakeEnvironment { Json = FakeEnvironment.EngineJson(7000, "secret", 42), Running = [42] };
        var delays = new List<TimeSpan>();
        var conn = new EngineConnection(new EngineLocator(env), connector, delay: (d, ct) =>
        {
            lock (delays) delays.Add(d);
            return Task.Delay(5, ct);
        });
        return (conn, engine, connector, env, delays);
    }

    private static async Task<ConnectionState.Connected> Connected(EngineConnection c)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until)
        {
            if (c.State is ConnectionState.Connected s) return s;
            await Task.Delay(5);
        }
        throw new TimeoutException($"Still {c.State}");
    }

    [Fact]
    public async Task SaysHelloAsADesktopWithTheToken()
    {
        var (conn, engine, connector, _, _) = Make();
        conn.Start();
        var s = await Connected(conn);
        Assert.True(s.Hello.Desktop);
        var hello = engine.Requests.First(r => r.Method == "hello").Params;
        Assert.Equal(("secret", "desktop", "windows"), (hello.Str("token"), hello.Str("client"), hello.Str("platform")));
        Assert.Equal(new Uri("ws://127.0.0.1:7000/"), connector.Uris[0]);
        await conn.StopAsync();
        Assert.IsType<ConnectionState.Stopped>(conn.State);
    }

    [Fact]
    public async Task ReconnectsAfterADrop()
    {
        var (conn, engine, _, _, delays) = Make();
        conn.Start();
        await Connected(conn);
        var seen = new List<ConnectionState>();
        conn.StateChanged += s => { lock (seen) seen.Add(s); };
        await engine.DropAsync();
        await engine.WaitForAsync(() => engine.Connections >= 2 ? "yes" : null);
        await Connected(conn);
        lock (seen) Assert.Contains(seen, s => s is ConnectionState.Reconnecting { Problem.Kind: ConnectionProblem.Kinds.Dropped, WasConnected: true });
        Assert.Equal(TimeSpan.FromSeconds(1), delays[0]);
        await conn.StopAsync();
    }

    [Fact]
    public async Task BacksOffWhileRefused()
    {
        var (conn, _, connector, _, delays) = Make();
        connector.RefuseNext = 3;
        conn.Start();
        await Connected(conn);
        Assert.Equal(4, connector.Attempts);
        Assert.Equal([1, 2, 5], delays.Select(d => (int)d.TotalSeconds));
        await conn.StopAsync();
    }

    [Fact]
    public async Task ReadsEngineJsonAgainWhenTheTokenIsRefused()
    {
        var (conn, engine, _, env, _) = Make();
        engine.Token = "rotated";
        env.Json = FakeEnvironment.EngineJson(7000, "secret", 42);
        var swapped = false;
        conn.StateChanged += s =>
        {
            if (!swapped && engine.Requests.Any(r => r.Method == "hello"))
            {
                swapped = true;
                env.Json = FakeEnvironment.EngineJson(7001, "rotated", 42);
            }
        };
        conn.Start();
        var s = await Connected(conn);
        Assert.Equal(7001, s.Engine.Port);
        await conn.StopAsync();
    }

    [Fact]
    public async Task ARefusedTokenThatStaysRefusedNeedsTheUser()
    {
        var (conn, engine, _, _, delays) = Make();
        engine.Token = "something else";
        conn.Start();
        var until = DateTime.UtcNow.AddSeconds(10);
        while (conn.State is not ConnectionState.Unreachable && DateTime.UtcNow < until) await Task.Delay(5);
        var u = Assert.IsType<ConnectionState.Unreachable>(conn.State);
        Assert.Equal(ConnectionProblem.Kinds.Unauthorized, u.Problem.Kind);
        while (DateTime.UtcNow < until && delays.Count == 0) await Task.Delay(5);
        lock (delays) Assert.Equal(TimeSpan.FromSeconds(10), delays[0]);
        await conn.StopAsync();
    }

    [Fact]
    public async Task RefreshHelloUpdatesScopes()
    {
        var (conn, engine, _, _, _) = Make();
        conn.Start();
        await Connected(conn);
        engine.Hello = engine.Hello with { Scopes = [new Scope("new", "New")] };
        await conn.RefreshHelloAsync();
        Assert.Equal("new", Assert.IsType<ConnectionState.Connected>(conn.State).Hello.Scopes.Single().Id);
        await conn.StopAsync();
    }

    [Fact]
    public async Task DesktopCallsUseTheirMethods()
    {
        var (conn, engine, _, _, _) = Make();
        engine.On("desktop.state", _ => Wire.ParseObject("""{"mode":"build","needsYou":2}"""));
        engine.On("settings.set", p => Wire.Of(("ok", p.Str("key"))));
        conn.Start();
        await Connected(conn);
        Assert.Equal("build", (await conn.Rpc.DesktopStateAsync()).Mode);
        Assert.Equal("keepInBackground", (await conn.Rpc.SettingsSetAsync("keepInBackground", true)).Str("ok"));
        await conn.StopAsync();
    }
}
