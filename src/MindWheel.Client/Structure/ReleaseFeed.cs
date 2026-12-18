using System.Net;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Structure;

/// <summary>
/// MindWheel's <c>releases.json</c> (KBCore's ReleaseFeed): releases newest first, each with a download per platform.
/// Read leniently: a release without a version, or a download that isn't a web link, is left out.
/// </summary>
public sealed record ReleaseFeed(string? Page, IReadOnlyList<ReleaseFeed.Release> Releases)
{
    public static readonly Uri FeedUrl = new("https://software.guldfisklabs.com/mindwheel/releases.json");
    public const string ProductPage = "https://software.guldfisklabs.com/mindwheel/";

    /// <summary>A platform's download: with <see cref="Sha256"/> (64 hex digits, lower case) MindWheel can fetch and check it itself.</summary>
    public sealed record Download(string? Url, string? Store, string? Sha256 = null, long? Size = null);

    public sealed record Release(string Version, bool Beta, string? Title, IReadOnlyList<string> Notes, IReadOnlyDictionary<string, Download> Platforms);

    public static ReleaseFeed Parse(string json)
    {
        var o = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("Not a JSON object.");
        var releases = new List<Release>();
        foreach (var r in o.Objects("releases"))
        {
            if (r.Str("version")?.Trim() is not { Length: > 0 } version) continue;
            var platforms = new Dictionary<string, Download>();
            if (r.Obj("platforms") is { } ps)
                foreach (var (key, value) in ps)
                    if (value is JsonObject d) platforms[key] = new Download(WebUrl(d.Str("url")), WebUrl(d.Str("store")), Sha256(d.Str("sha256")), d.Long("size"));
            releases.Add(new Release(version, r.Bool("beta") == true, NonEmpty(r.Str("title")),
                r.Strings("notes").Select(NonEmpty).OfType<string>().ToList(), platforms));
        }
        return new ReleaseFeed(WebUrl(o.Str("page")), releases);
    }

    /// <summary>The releases for a platform newer than <paramref name="running"/>, newest first, one per version.</summary>
    public IReadOnlyList<Release> Newer(string platform, AppVersion running) => Releases
        .Where(r => r.Platforms.ContainsKey(platform))
        .Select(r => (r, v: AppVersion.Parse(r.Version)))
        .Where(x => x.v is not null && x.v.CompareTo(running) > 0)
        .GroupBy(x => x.v!).Select(g => g.First())
        .OrderByDescending(x => x.v!).Select(x => x.r).ToList();

    /// <summary>A SHA-256 in hex, lower-cased; null for anything else.</summary>
    public static string? Sha256(string? text)
    {
        var t = text?.Trim().ToLowerInvariant() ?? "";
        return t.Length == 64 && t.All(char.IsAsciiHexDigit) ? t : null;
    }

    private static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string? WebUrl(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http") && u.Host.Length > 0 ? u.ToString() : null;

    public static string UserAgent(string? version) => $"MindWheel/{(string.IsNullOrWhiteSpace(version) ? "0" : version.Trim())}";

    /// <summary>Why a check failed, in words for the person who asked.</summary>
    public static string FailureMessage(Exception e, string host = "software.guldfisklabs.com") => e switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => $"{host} has no update information for MindWheel (HTTP 404).",
        HttpRequestException { StatusCode: { } code } => $"{host} answered with an error (HTTP {(int)code}).",
        HttpRequestException => $"MindWheel couldn't reach {host}.",
        TaskCanceledException => $"MindWheel couldn't reach {host}.",
        _ => $"The update information from {host} couldn't be read.",
    };
}

/// <summary>A dotted version (1.2 equals 1.2.0; 0.10 is newer than 0.9.9).</summary>
public sealed class AppVersion : IComparable<AppVersion>, IEquatable<AppVersion>
{
    private AppVersion(IReadOnlyList<int> parts, string text)
    {
        Parts = parts;
        Text = text;
    }

    public IReadOnlyList<int> Parts { get; }
    public string Text { get; }

    public static AppVersion? Parse(string? text)
    {
        var t = text?.Trim() ?? "";
        if (t.Length == 0) return null;
        var parts = new List<int>();
        foreach (var piece in t.Split('.'))
        {
            if (piece.Length == 0 || !piece.All(char.IsAsciiDigit) || !int.TryParse(piece, out var n)) return null;
            parts.Add(n);
        }
        return new AppVersion(parts, t);
    }

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < Math.Max(Parts.Count, other.Parts.Count); i++)
        {
            var x = i < Parts.Count ? Parts[i] : 0;
            var y = i < other.Parts.Count ? other.Parts[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    public bool Equals(AppVersion? other) => other is not null && CompareTo(other) == 0;
    public override bool Equals(object? obj) => obj is AppVersion v && Equals(v);
    public override int GetHashCode() => string.Join('.', Parts.Reverse().SkipWhile(p => p == 0).Reverse()).GetHashCode(StringComparison.Ordinal);
    public override string ToString() => Text;
}
