using Mindmill.Client.Engine;
using Mindmill.Client.Protocol;

namespace Mindmill.Client.Connection;

/// <summary>Why the shell can't talk to the engine, in words the user can act on.</summary>
public sealed record ConnectionProblem(ConnectionProblem.Kinds Kind, string? Detail = null)
{
    public enum Kinds { ShellTooOld, EngineMissing, EngineDidNotStart, Refused, Dropped, Unauthorized, Timeout, Other }

    public string Message => Kind switch
    {
        Kinds.ShellTooOld => Detail ?? "Mindmill's engine is newer than this window. Update Mindmill.",
        Kinds.EngineMissing => Detail ?? "Mindmill's engine isn't installed.",
        Kinds.EngineDidNotStart => Detail ?? "Mindmill's engine didn't start.",
        Kinds.Refused => "Mindmill's engine isn't listening.",
        Kinds.Dropped => "The connection to Mindmill's engine dropped.",
        Kinds.Unauthorized => "Mindmill's engine refused this window's token.",
        Kinds.Timeout => "Mindmill's engine didn't answer.",
        _ => string.IsNullOrWhiteSpace(Detail) ? "Couldn't connect to Mindmill's engine." : $"Couldn't connect to Mindmill's engine: {Detail}",
    };

    public IReadOnlyList<string> Tips => Kind switch
    {
        Kinds.EngineMissing => ["Reinstall Mindmill: mindmill-engine.exe belongs next to Mindmill.exe."],
        Kinds.ShellTooOld => ["Install the latest Mindmill."],
        Kinds.EngineDidNotStart or Kinds.Refused =>
            ["Quit Mindmill from the notification area and open it again.", "If it keeps happening, check that security software isn't blocking mindmill-engine.exe."],
        Kinds.Unauthorized => ["Close every Mindmill window and open Mindmill again."],
        _ => ["Mindmill tries again by itself."],
    };

    /// <summary>Retrying fast won't help: the user has to change something.</summary>
    public bool NeedsUser => Kind is Kinds.EngineMissing or Kinds.Unauthorized or Kinds.ShellTooOld;

    public static ConnectionProblem From(Exception? e) => e switch
    {
        null => new(Kinds.Timeout),
        EngineProblemException { Kind: EngineProblemKind.Missing } m => new(Kinds.EngineMissing, m.Message),
        EngineProblemException { Kind: EngineProblemKind.TooNew } m => new(Kinds.ShellTooOld, m.Message),
        EngineProblemException m => new(Kinds.EngineDidNotStart, m.Message),
        RemoteException { IsUnauthorized: true } => new(Kinds.Unauthorized),
        RemoteException { Code: ErrorCodes.Timeout } => new(Kinds.Timeout),
        RemoteException { Code: ErrorCodes.Offline } => new(Kinds.Dropped),
        System.Net.WebSockets.WebSocketException w when w.InnerException is System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException => new(Kinds.Refused),
        System.Net.Sockets.SocketException => new(Kinds.Refused),
        System.Net.Http.HttpRequestException => new(Kinds.Refused),
        OperationCanceledException or TimeoutException => new(Kinds.Timeout),
        IOException => new(Kinds.Dropped),
        _ => new(Kinds.Other, e.Message),
    };
}

public abstract record ConnectionState
{
    /// <summary>Finding or starting the engine.</summary>
    public sealed record Starting(bool StartingEngine) : ConnectionState;
    public sealed record Connecting(int Attempt, bool WasConnected) : ConnectionState;
    public sealed record Connected(HelloInfo Hello, EngineInfo Engine) : ConnectionState;
    public sealed record Reconnecting(ConnectionProblem Problem, int Attempt, DateTimeOffset RetryAt, bool WasConnected) : ConnectionState;
    /// <summary>Several tries failed: say why and how to fix it. Still retries.</summary>
    public sealed record Unreachable(ConnectionProblem Problem, int Attempt, DateTimeOffset RetryAt) : ConnectionState;
    public sealed record Stopped : ConnectionState;

    public bool IsConnected => this is Connected;
}

/// <summary>remote-api.md: reconnect with 1 s, 2 s, 5 s, then every 10 s.</summary>
public sealed class Backoff(params TimeSpan[] steps)
{
    public static Backoff Default => new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));

    private readonly TimeSpan[] _steps = steps.Length == 0 ? [TimeSpan.FromSeconds(1)] : steps;

    /// <summary>The wait after the <paramref name="failures"/>th failure in a row (1 is the first).</summary>
    public TimeSpan Delay(int failures) => _steps[Math.Clamp(failures - 1, 0, _steps.Length - 1)];

    public TimeSpan Longest => _steps[^1];
}

/// <summary>What the connection shows and how long it waits, from what happened. No I/O, so it is tested on its own.</summary>
public sealed class ConnectionMachine(Backoff? backoff = null, int unreachableAfter = 4)
{
    private readonly Backoff _backoff = backoff ?? Backoff.Default;

    public int Failures { get; private set; }
    public bool EverConnected { get; private set; }

    public ConnectionState Trying() => new ConnectionState.Connecting(Failures, EverConnected);

    public ConnectionState Connected(HelloInfo hello, EngineInfo engine)
    {
        Failures = 0;
        EverConnected = true;
        return new ConnectionState.Connected(hello, engine);
    }

    public (ConnectionState State, TimeSpan Delay) Failed(ConnectionProblem problem, DateTimeOffset now)
    {
        Failures++;
        var delay = problem.NeedsUser ? _backoff.Longest : _backoff.Delay(Failures);
        var at = now + delay;
        ConnectionState state = Failures >= unreachableAfter || problem.NeedsUser
            ? new ConnectionState.Unreachable(problem, Failures, at)
            : new ConnectionState.Reconnecting(problem, Failures, at, EverConnected);
        return (state, delay);
    }

    public void Reset() => Failures = 0;
}
