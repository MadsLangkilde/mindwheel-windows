using System.Text.RegularExpressions;

namespace MindWheel.Client.Structure;

/// <summary>A piece of a message: text, or a web address to click.</summary>
public sealed record TextPiece(string Text, Uri? Link)
{
    public bool Bold { get; init; }
    public bool Italic { get; init; }
    /// <summary>Inline code or a code block: in a fixed-width font.</summary>
    public bool Code { get; init; }
}

/// <summary>Web addresses in plain text (as the Mac's data detector finds them), so a message can show them as links.</summary>
public static partial class TextLinks
{
    public static IReadOnlyList<TextPiece> Split(string text)
    {
        var pieces = new List<TextPiece>();
        var at = 0;
        foreach (Match m in Address().Matches(text))
        {
            var found = m.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'', '"', '”', '’');
            if (found.EndsWith(')') && !found.Contains('(')) found = found[..^1];
            var url = found.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + found : found;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) continue;
            if (m.Index > at) pieces.Add(new TextPiece(text[at..m.Index], null));
            pieces.Add(new TextPiece(found, uri));
            at = m.Index + found.Length;
        }
        if (at < text.Length) pieces.Add(new TextPiece(text[at..], null));
        return pieces;
    }

    public static bool HasLinks(string text) => Split(text).Any(p => p.Link is not null);

    [GeneratedRegex(@"\b(?:https?://|www\.)[^\s<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
}
