using System.Text.Json.Nodes;
using MindWheel.Client.Engine;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Transport;

namespace MindWheel.Client.Connection;

/// <summary>
/// The shell's one connection to the engine: finds or starts it, connects, says <c>hello</c> with the local token,
/// and reconnects with backoff when the socket drops. A refused token means the engine restarted with a new one, so
/// engine.json is read again once before giving up.
/// </summary>
public interface IConnectionStatus
{
    ConnectionState State { get; }
    HelloInfo? LastHello { get; }
    event Action<ConnectionState>? StateChanged;
    void RetryNow();
    Task<HelloInfo?> RefreshHelloAsync(CancellationToken ct = default);
}

public sealed class EngineConnection : IConnectionStatus, IAsyncDisposable
{
    private readonly EngineLocator _locator;
    private readonly ISocketConnector _connector;
    private readonly ConnectionMachine _machine;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ConnectionState _state = new ConnectionState.Stopped();

    public EngineConnection(
        EngineLocator locator,
        ISocketConnector connector,
        RpcChannel? rpc = null,
        ConnectionMachine? machine = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        TimeProvider? time = null)
    {
        _locator = locator;
        _connector = connector;
        Rpc = rpc ?? new RpcChannel();
        _machine = machine ?? new ConnectionMachine();
        _delay = delay ?? ((d, ct) => Task.Delay(d, ct));
        _time = time ?? TimeProvider.System;
    }

    public RpcChannel Rpc { get; }
    public TimeSpan HelloTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public string Platform { get; init; } = "windows";

    public ConnectionState State
    {
        get { lock (_gate) return _state; }
        private set
        {
            lock (_gate) _state = value;
            StateChanged?.Invoke(value);
        }
    }

    /// <summary>The engine connected to now, for the phones' relay (its port and token).</summary>
    public EngineInfo? CurrentEngine => State is ConnectionState.Connected c ? c.Engine : null;

    /// <summary>What the engine said last; kept while disconnected so its scopes stay pickable.</summary>
    public HelloInfo? LastHello { get; private set; }

    public event Action<ConnectionState>? StateChanged;

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is { IsCompleted: false }) return;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _loop = Task.Run(() => RunLoopAsync(ct), ct);
        }
    }

    public async Task StopAsync()
    {
        Task? loop;
        lock (_gate)
        {
            _cts?.Cancel();
            loop = _loop;
        }
        await Rpc.CloseAsync().ConfigureAwait(false);
        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }
        State = new ConnectionState.Stopped();
    }

    /// <summary>Try again now instead of waiting out the backoff.</summary>
    public void RetryNow()
    {
        _machine.Reset();
        TaskCompletionSource wake;
        lock (_gate) wake = _wake;
        wake.TrySetResult();
    }

    /// <summary>Asks for <c>state</c> again (after <c>projects.changed</c>), keeping <see cref="LastHello"/> current.</summary>
    public async Task<HelloInfo?> RefreshHelloAsync(CancellationToken ct = default)
    {
        var r = await Rpc.CallAsync("state", null, null, ct).ConfigureAwait(false);
        var hello = HelloInfo.Parse(r);
        LastHello = hello;
        if (State is ConnectionState.Connected c) State = c with { Hello = hello };
        return hello;
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        EngineInfo? refused = null;
        while (!ct.IsCancellationRequested)
        {
            ConnectionProblem problem;
            try
            {
                State = new ConnectionState.Starting(SafeRunning() is null);
                var (info, _) = await _locator.FindOrStartAsync(ct, refused).ConfigureAwait(false);
                State = _machine.Trying();
                var socket = await _connector.ConnectAsync(info.Uri, ct).ConfigureAwait(false);
                await using (socket.ConfigureAwait(false))
                {
                    var run = Rpc.RunAsync(socket, ct);
                    HelloInfo hello;
                    try
                    {
                        var p = Wire.Of(("token", info.Token), ("client", "desktop"), ("platform", Platform));
                        hello = HelloInfo.Parse(await Rpc.CallAsync("hello", p, HelloTimeout, ct).ConfigureAwait(false));
                    }
                    catch (RemoteException e) when (e.IsUnauthorized)
                    {
                        await socket.CloseAsync().ConfigureAwait(false);
                        await run.ConfigureAwait(false);
                        if (refused != info)
                        {
                            refused = info;
                            continue;
                        }
                        throw;
                    }
                    catch
                    {
                        await socket.CloseAsync().ConfigureAwait(false);
                        await run.ConfigureAwait(false);
                        throw;
                    }
                    refused = null;
                    LastHello = hello;
                    State = _machine.Connected(hello, info);
                    await run.ConfigureAwait(false);
                    problem = new ConnectionProblem(ConnectionProblem.Kinds.Dropped);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                problem = ConnectionProblem.From(e);
            }
            if (ct.IsCancellationRequested) return;

            var (state, delay) = _machine.Failed(problem, _time.GetUtcNow());
            State = state;
            TaskCompletionSource wake;
            lock (_gate)
            {
                _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wake = _wake;
            }
            try
            {
                await Task.WhenAny(_delay(delay, ct), wake.Task).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private EngineInfo? SafeRunning()
    {
        try
        {
            return _locator.Running();
        }
        catch (EngineProblemException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}

/// <summary>Typed calls for the desktop additions of engine-host.md.</summary>
public static class DesktopCalls
{
    public static async Task<DesktopState> DesktopStateAsync(this IRpc rpc, CancellationToken ct = default) =>
        DesktopState.Parse(await rpc.CallAsync("desktop.state", null, null, ct).ConfigureAwait(false));

    public static Task<JsonObject> DesktopModeAsync(this IRpc rpc, string mode, CancellationToken ct = default) =>
        rpc.CallAsync("desktop.mode", Wire.Of(("mode", mode)), null, ct);

    public static Task<JsonObject> SettingsGetAsync(this IRpc rpc, string? key = null, CancellationToken ct = default) =>
        rpc.CallAsync("settings.get", Wire.Of(("key", key)), null, ct);

    public static Task<JsonObject> SettingsSetAsync(this IRpc rpc, string key, JsonNode? value, CancellationToken ct = default) =>
        rpc.CallAsync("settings.set", new JsonObject { ["key"] = key, ["value"] = value?.DeepClone() }, null, ct);
}
