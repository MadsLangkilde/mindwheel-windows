using System.Security.Cryptography;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Structure;

public enum UpdatePhase { Downloading, Verifying, Installing, Restarting, Failed }

/// <summary>One step of an update (<c>app.update.progress</c>): <see cref="Fraction"/> 0…1 while downloading, once the size is known.</summary>
public sealed record UpdateProgress(string Version, UpdatePhase Phase, double? Fraction, string Message)
{
    public string PhaseName => Phase.ToString().ToLowerInvariant();
    public bool IsFailed => Phase == UpdatePhase.Failed;

    public JsonObject ToJson()
    {
        var o = Wire.Of(("version", Version), ("phase", PhaseName), ("message", Message));
        if (Fraction is { } f) o["fraction"] = Math.Clamp(f, 0, 1);
        return o;
    }

    public static UpdateProgress? Parse(JsonObject? o)
    {
        if (o?.Str("version") is not { Length: > 0 } version) return null;
        if (!Enum.TryParse<UpdatePhase>(o.Str("phase") ?? "", true, out var phase)) return null;
        return new UpdateProgress(version, phase, o.Double("fraction"), o.Str("message") ?? "");
    }
}

/// <summary>What a look at the release feed found: the newest Windows release newer than this one, and whether it can install it itself.</summary>
public sealed record UpdateCheck(string? Running, ReleaseFeed.Release? Latest, bool CanInstall, string? Reason)
{
    public bool Available => Latest is not null;

    /// <summary>The answer to the engine's <c>platform.update.check</c> (and so the phones' <c>app.update.check</c>).</summary>
    public JsonObject ToJson()
    {
        var o = new JsonObject
        {
            ["running"] = Running,
            ["available"] = Available,
            ["canInstall"] = CanInstall,
            ["latest"] = Latest is { } r
                ? Wire.Of(("version", r.Version), ("title", r.Title), ("notes", r.Notes.ToList()), ("beta", r.Beta))
                : null,
        };
        if (!CanInstall && Reason is not null) o["reason"] = Reason;
        return o;
    }
}

/// <summary>Why an update couldn't be looked for, in words for the person who asked.</summary>
public sealed class UpdateCheckException(string message) : Exception(message);

/// <summary>What the PC does for an update: whether this copy can replace itself, the signature check, the setup file and quitting.</summary>
public interface IUpdateHost
{
    /// <summary>Why this MindWheel can't replace itself (a development build, a folder it can't write to); null when it can.</summary>
    string? CannotUpdate();
    /// <summary>Where downloaded setup files go.</summary>
    string UpdatesFolder { get; }
    /// <summary>Why the downloaded setup file's signature isn't one to install (not the running one's publisher); null when it is.</summary>
    string? SignatureProblem(string installer);
    /// <summary>Starts the setup file silently: it waits for MindWheel to quit, installs and opens MindWheel again.</summary>
    void StartInstaller(string installer, IReadOnlyList<string> arguments);
    /// <summary>Quits MindWheel (the window, the engine with it) so the setup file can replace it.</summary>
    Task QuitForUpdateAsync();
}

/// <summary>
/// MindWheel for Windows updating itself from the release feed (kb's docs/engine-host.md, Updating MindWheel): the
/// check, then download, SHA-256 against the feed, the signature, the silent setup and the restart, each step to
/// <see cref="Progress"/>, which the shell sends to the engine (and so to the phones) and shows itself.
/// </summary>
public sealed class AppUpdater(
    string? runningVersion, IUpdateHost host,
    Func<Uri, string, CancellationToken, Task<string>> fetch,
    Func<Uri, string, Action<double?>, CancellationToken, Task> download)
{
    public const string Platform = "windows";

    /// <summary>The setup file's switches for an update: no windows, no questions, the extra tools not offered again, and opening MindWheel when done.</summary>
    public static readonly IReadOnlyList<string> InstallerArguments =
        ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/NOCANCEL", "/CLOSEAPPLICATIONS", "/MERGETASKS=!tools", "/UPDATE=1"];

    /// <summary>How long "restarting" has to reach the phones before MindWheel quits.</summary>
    public TimeSpan RestartPause { get; init; } = TimeSpan.FromMilliseconds(800);

    private readonly Dictionary<string, string> _refused = [];
    private readonly object _gate = new();
    private ReleaseFeed.Release? _found;

    public string? RunningVersion => runningVersion;

    /// <summary>Each step of a running update, from whichever thread it happens on.</summary>
    public event Action<UpdateProgress>? Progress;

    /// <summary>The last step while one runs; null when none does.</summary>
    public UpdateProgress? Last { get; private set; }
    public bool IsRunning { get; private set; }

    /// <summary>Reads the feed now.</summary>
    public async Task<UpdateCheck> CheckAsync(CancellationToken ct = default)
    {
        if (AppVersion.Parse(runningVersion) is not { } running)
            return new UpdateCheck(null, null, false, DevelopmentBuild);
        ReleaseFeed feed;
        try
        {
            feed = ReleaseFeed.Parse(await fetch(ReleaseFeed.FeedUrl, ReleaseFeed.UserAgent(runningVersion), ct));
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            throw new UpdateCheckException(ReleaseFeed.FailureMessage(e));
        }
        var newest = feed.Newer(Platform, running).FirstOrDefault();
        _found = newest;
        var reason = CannotInstall(newest);
        return new UpdateCheck(runningVersion, newest, reason is null, reason);
    }

    public const string DevelopmentBuild = "This MindWheel is a development build, so it doesn't update itself. Build it again instead.";

    /// <summary>Why <paramref name="release"/> can't be installed here by MindWheel itself; null when it can.</summary>
    public string? CannotInstall(ReleaseFeed.Release? release)
    {
        if (AppVersion.Parse(runningVersion) is null) return DevelopmentBuild;
        if (host.CannotUpdate() is { } why) return why;
        if (release is null) return null;
        if (!release.Platforms.TryGetValue(Platform, out var d) || d.Url is null || d.Sha256 is null)
            return $"MindWheel {release.Version} has no download for Windows that MindWheel can check, so it can't install it by itself. Get it from the product page.";
        lock (_gate) return _refused.GetValueOrDefault(release.Version);
    }

    /// <summary>
    /// Installs <paramref name="version"/>, which must be the newest the feed offers (the engine's <c>app.update.install</c>);
    /// false when one runs already. It goes on in the background.
    /// </summary>
    public bool Install(string version)
    {
        lock (_gate)
        {
            if (IsRunning) return false;
            IsRunning = true;
        }
        _ = RunAsync(version, null);
        return true;
    }

    /// <summary>Installs the release the shell offers (Update and Restart); false when one runs already.</summary>
    public bool Install(ReleaseFeed.Release release)
    {
        lock (_gate)
        {
            if (IsRunning) return false;
            IsRunning = true;
        }
        _ = RunAsync(release.Version, release);
        return true;
    }

    /// <summary>The whole update; ends either quitting after <c>restarting</c>, or with one <c>failed</c> that says why.</summary>
    public async Task RunAsync(string version, ReleaseFeed.Release? release, CancellationToken ct = default)
    {
        lock (_gate) IsRunning = true;
        var quitting = false;
        try
        {
            if (release is null || !Same(release.Version, version))
            {
                var found = _found is { } f && Same(f.Version, version) ? f : (await CheckAsync(ct)).Latest;
                if (found is null || !Same(found.Version, version))
                {
                    Fail(version, found is null ? "There is no newer MindWheel to install now." : $"MindWheel {found.Version} is the newest version now, not {version}. Check again.");
                    return;
                }
                release = found;
            }
            if (CannotInstall(release) is { } why)
            {
                Fail(version, why);
                return;
            }
            var d = release.Platforms[Platform];
            var url = new Uri(d.Url!);
            Directory.CreateDirectory(host.UpdatesFolder);
            var file = Path.Combine(host.UpdatesFolder, FileName(url, version));
            var partial = file + ".download";
            var downloading = $"Downloading MindWheel {version}…";
            Report(new UpdateProgress(version, UpdatePhase.Downloading, null, downloading));
            try
            {
                await download(url, partial, fraction => Report(new UpdateProgress(version, UpdatePhase.Downloading, fraction, downloading)), ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                TryDelete(partial);
                Fail(version, $"MindWheel {version} couldn't be downloaded: {ReleaseFeed.FailureMessage(e)}");
                return;
            }
            Report(new UpdateProgress(version, UpdatePhase.Verifying, null, $"Checking that MindWheel {version} is intact and signed…"));
            if (!Matches(partial, d.Sha256!))
            {
                TryDelete(partial);
                Fail(version, $"The download of MindWheel {version} didn't match its checksum, so it wasn't installed. Try again.");
                return;
            }
            TryDelete(file);
            File.Move(partial, file);
            if (host.SignatureProblem(file) is { } problem)
            {
                lock (_gate) _refused[version] = problem;
                TryDelete(file);
                Fail(version, problem);
                return;
            }
            Report(new UpdateProgress(version, UpdatePhase.Installing, null, $"Installing MindWheel {version}…"));
            host.StartInstaller(file, InstallerArguments);
            Report(new UpdateProgress(version, UpdatePhase.Restarting, null, "Restarting MindWheel to finish the update…"));
            quitting = true;
            await Task.Delay(RestartPause, ct);
            await host.QuitForUpdateAsync();
        }
        catch (OperationCanceledException)
        {
            Fail(version, "The update was cancelled on the PC.");
        }
        catch (Exception e)
        {
            Fail(version, quitting ? $"MindWheel couldn't restart to finish the update: {e.Message}" : $"The update stopped: {e.Message}");
        }
        finally
        {
            lock (_gate)
            {
                if (!quitting || Last?.IsFailed == true) IsRunning = false;
            }
        }
    }

    private static bool Same(string a, string b) => AppVersion.Parse(a) is { } x && x.Equals(AppVersion.Parse(b));

    /// <summary>The file's SHA-256 is <paramref name="sha256"/>.</summary>
    public static bool Matches(string file, string sha256)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexStringLower(SHA256.HashData(stream)) == sha256.Trim().ToLowerInvariant();
    }

    /// <summary>The setup file's name: the last part of its address, or MindWheel-Setup-&lt;version&gt;.exe.</summary>
    public static string FileName(Uri url, string version)
    {
        var last = Path.GetFileName(Uri.UnescapeDataString(url.AbsolutePath));
        return last.Length > 0 && last.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && last.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            ? last : $"MindWheel-Setup-{version}.exe";
    }

    /// <summary>Streams <paramref name="url"/> to <paramref name="path"/>, telling how far it got once the size is known.</summary>
    public static Func<Uri, string, Action<double?>, CancellationToken, Task> HttpDownload(HttpClient http, string? runningVersion) => async (url, path, progress, ct) =>
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(ReleaseFeed.UserAgent(runningVersion));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        await using var from = await response.Content.ReadAsStreamAsync(ct);
        await using var to = File.Create(path);
        var buffer = new byte[81920];
        long done = 0;
        var lastShown = -1.0;
        int n;
        while ((n = await from.ReadAsync(buffer, ct)) > 0)
        {
            await to.WriteAsync(buffer.AsMemory(0, n), ct);
            done += n;
            if (total is > 0 && (double)done / total.Value is var f && f - lastShown >= 0.02)
            {
                lastShown = f;
                progress(f);
            }
        }
    };

    private void Report(UpdateProgress p)
    {
        Last = p.IsFailed ? null : p;
        Progress?.Invoke(p);
    }

    private void Fail(string version, string message)
    {
        lock (_gate) _found = null;
        Report(new UpdateProgress(version, UpdatePhase.Failed, null, message));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
