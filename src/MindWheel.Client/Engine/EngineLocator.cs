using System.Diagnostics;
using MindWheel.Client.Json;

namespace MindWheel.Client.Engine;

/// <summary>What <c>engine.json</c> says (engine-host.md, Finding and starting the engine).</summary>
public sealed record EngineInfo(int Port, string Token, int Pid, int Version)
{
    /// <summary>The newest engine.json version this shell understands.</summary>
    public const int KnownVersion = 1;

    public bool IsNewerThanShell => Version > KnownVersion;

    public Uri Uri => new($"ws://127.0.0.1:{Port}/");

    /// <summary>Null when the file isn't a usable engine.json.</summary>
    public static EngineInfo? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var o = Wire.ParseObject(text);
        var port = o.Int("port");
        var token = o.Str("token");
        var pid = o.Int("pid");
        if (port is null or <= 0 or > 65535 || string.IsNullOrEmpty(token) || pid is null or <= 0) return null;
        return new EngineInfo(port.Value, token, pid.Value, o.Int("version") ?? 1);
    }
}

/// <summary>Everything the locator touches outside itself, so it can be tested without files or processes.</summary>
public interface IEngineEnvironment
{
    string EngineJsonPath { get; }
    string EngineExecutablePath { get; }
    int CurrentProcessId { get; }
    string? ReadAllText(string path);
    bool FileExists(string path);
    bool IsProcessRunning(int pid);
    /// <summary>Something accepts connections on 127.0.0.1:<paramref name="port"/>.</summary>
    bool PortAnswers(int port);
    /// <summary>Starts the engine; returns its pid.</summary>
    int StartEngine(string executable, IReadOnlyList<string> arguments);
    Task DelayAsync(TimeSpan delay, CancellationToken ct);
}

public enum EngineProblemKind
{
    /// <summary><c>mindwheel-engine.exe</c> isn't next to the shell.</summary>
    Missing,
    /// <summary>engine.json has a newer version than this shell knows: update the shell.</summary>
    TooNew,
    /// <summary>It was started but didn't write engine.json in time.</summary>
    DidNotStart,
    /// <summary>Starting it failed outright.</summary>
    StartFailed,
}

public sealed class EngineProblemException(EngineProblemKind kind, string message) : Exception(message)
{
    public EngineProblemKind Kind { get; } = kind;
}

/// <summary>Finds the running engine from engine.json, or starts one and waits for it to say where it listens.</summary>
public sealed class EngineLocator(IEngineEnvironment env)
{
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The engine that is running now (its pid alive and its port answering), or null.</summary>
    public EngineInfo? Running()
    {
        var info = EngineInfo.Parse(env.ReadAllText(env.EngineJsonPath));
        if (info is null || !env.IsProcessRunning(info.Pid)) return null;
        if (info.IsNewerThanShell)
            throw new EngineProblemException(EngineProblemKind.TooNew, "MindWheel's engine is newer than this window. Update MindWheel.");
        return env.PortAnswers(info.Port) ? info : null;
    }

    /// <param name="avoid">An engine.json known to be bad (its token was refused): wait for a newer one.</param>
    public async Task<(EngineInfo Info, bool Started)> FindOrStartAsync(CancellationToken ct, EngineInfo? avoid = null)
    {
        var running = Running();
        if (running is not null && running != avoid) return (running, false);
        if (running is not null)
        {
            var fresh = await WaitForFileAsync(avoid, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
            if (fresh is not null) return (fresh, false);
            return (running, false);
        }

        var exe = env.EngineExecutablePath;
        if (!env.FileExists(exe))
            throw new EngineProblemException(EngineProblemKind.Missing, $"MindWheel's engine isn't installed next to the app ({Path.GetFileName(exe)} is missing). Reinstall MindWheel.");
        var stale = EngineInfo.Parse(env.ReadAllText(env.EngineJsonPath));
        try
        {
            env.StartEngine(exe, ["--parent", env.CurrentProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }
        catch (Exception e)
        {
            throw new EngineProblemException(EngineProblemKind.StartFailed, $"Couldn't start MindWheel's engine: {e.Message}");
        }
        var info = await WaitForFileAsync(stale, StartTimeout, ct).ConfigureAwait(false);
        return info is null
            ? throw new EngineProblemException(EngineProblemKind.DidNotStart, "MindWheel's engine didn't start within 10 seconds.")
            : (info, true);
    }

    private async Task<EngineInfo?> WaitForFileAsync(EngineInfo? notThis, TimeSpan timeout, CancellationToken ct)
    {
        for (var waited = TimeSpan.Zero; waited <= timeout; waited += PollInterval)
        {
            ct.ThrowIfCancellationRequested();
            var info = Running();
            if (info is not null && info != notThis) return info;
            await env.DelayAsync(PollInterval, ct).ConfigureAwait(false);
        }
        return null;
    }
}

/// <summary>The real files and processes. On Windows <c>%APPDATA%\MindWheel</c>; on a Mac the KB app's folder, for trying the client against a Mac engine.</summary>
public sealed class SystemEngineEnvironment : IEngineEnvironment
{
    public SystemEngineEnvironment(string? engineJsonPath = null, string? engineExecutablePath = null, IReadOnlyList<string>? extraArguments = null,
        IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        ExtraEnvironment = extraEnvironment ?? new Dictionary<string, string>();
        EngineJsonPath = engineJsonPath ?? DefaultEngineJsonPath();
        EngineExecutablePath = engineExecutablePath ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "mindwheel-engine.exe" : "mindwheel-engine");
        ExtraArguments = extraArguments ?? [];
    }

    /// <summary>Set for the engine's process when the shell starts it (tests: an isolated home folder).</summary>
    public IReadOnlyDictionary<string, string> ExtraEnvironment { get; }

    /// <summary>Added when the shell starts the engine (development: <c>--kb</c>, <c>--data</c>, <c>--stay</c>).</summary>
    public IReadOnlyList<string> ExtraArguments { get; }

    public string EngineJsonPath { get; }
    public string EngineExecutablePath { get; }
    public int CurrentProcessId => Environment.ProcessId;

    /// <summary>engine-host.md: <c>%APPDATA%\MindWheel</c>, the KB app's folder on a Mac, or <c>MINDWHEEL_DATA</c>.</summary>
    public static string DefaultEngineJsonPath()
    {
        if (Environment.GetEnvironmentVariable("MINDWHEEL_DATA") is { Length: > 0 } data) return Path.Combine(data, "engine.json");
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MindWheel", "engine.json");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, "Library", "Application Support", "KB", "engine.json");
    }

    public string? ReadAllText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool FileExists(string path) => File.Exists(path);

    public bool PortAnswers(int port)
    {
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            return client.ConnectAsync(System.Net.IPAddress.Loopback, port).Wait(TimeSpan.FromMilliseconds(800)) && client.Connected;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool IsProcessRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public int StartEngine(string executable, IReadOnlyList<string> arguments)
    {
        var psi = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
        };
        foreach (var a in arguments.Concat(ExtraArguments)) psi.ArgumentList.Add(a);
        if (Path.GetDirectoryName(EngineJsonPath) is { Length: > 0 } dataFolder && !ExtraArguments.Contains("--data"))
            psi.Environment["MINDWHEEL_DATA"] = dataFolder;
        foreach (var (k, v) in ExtraEnvironment) psi.Environment[k] = v;
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("The process didn't start.");
        return p.Id;
    }

    public Task DelayAsync(TimeSpan delay, CancellationToken ct) => Task.Delay(delay, ct);
}
