using System.Security.Cryptography;
using System.Text;
using MindWheel.Client.Structure;

namespace MindWheel.Tests.Shared;

/// <summary>The PC's side of an update for tests: records the setup file it would run and the quit.</summary>
public sealed class FakeUpdateHost : IUpdateHost
{
    public string? Cannot { get; set; }
    public string? Signature { get; set; }
    public string UpdatesFolder { get; } = Directory.CreateTempSubdirectory("mindwheel-updates-").FullName;
    public List<(string File, IReadOnlyList<string> Arguments)> Started { get; } = [];
    public int Quits;

    public string? CannotUpdate() => Cannot;
    public string? SignatureProblem(string installer) => Signature;
    public void StartInstaller(string installer, IReadOnlyList<string> arguments) => Started.Add((installer, arguments));

    public Task QuitForUpdateAsync()
    {
        Interlocked.Increment(ref Quits);
        return Task.CompletedTask;
    }
}

/// <summary>A release feed with one Windows release and its setup file's bytes, for <see cref="AppUpdater"/> tests.</summary>
public sealed class FakeReleases(string version = "0.4.0", string content = "MZ setup file")
{
    public byte[] Bytes { get; } = Encoding.UTF8.GetBytes(content);
    public string Sha256 => Convert.ToHexStringLower(SHA256.HashData(Bytes));
    public string? ShaInFeed { get; set; }
    public List<string> Downloads { get; } = [];

    public string Feed =>
        "{\"releases\": [" +
        $"{{\"version\": \"{version}\", \"title\": \"Faster boards\", \"notes\": [\"Cards pulse while they work\"], " +
        $"\"platforms\": {{\"windows\": {{\"url\": \"https://example.com/MindWheel-Setup-{version}-x64.exe\", \"sha256\": \"{ShaInFeed ?? Sha256}\"}}}}}}, " +
        "{\"version\": \"0.1.0\", \"platforms\": {\"windows\": {\"url\": \"https://example.com/old.exe\"}}}]}";

    public Task<string> FetchAsync(Uri url, string userAgent, CancellationToken ct) => Task.FromResult(Feed);

    public async Task DownloadAsync(Uri url, string path, Action<double?> progress, CancellationToken ct)
    {
        Downloads.Add(url.ToString());
        progress(0.5);
        await File.WriteAllBytesAsync(path, Bytes, ct);
        progress(1);
    }

    public AppUpdater Updater(string? running, FakeUpdateHost host) =>
        new(running, host, FetchAsync, DownloadAsync) { RestartPause = TimeSpan.Zero };
}
