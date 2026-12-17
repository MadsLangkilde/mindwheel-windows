using System.Text;
using System.Text.RegularExpressions;

namespace MindWheel.Client.Structure;

/// <summary>
/// Markdown as runs of text for one text block: headings and <c>**bold**</c> in bold, <c>*italic*</c>, <c>`code`</c> and
/// fenced code blocks in a fixed-width font, bullets as "•", <c>[title](url)</c> and bare web addresses as links.
/// Links to files (not web addresses) keep their title as plain text.
/// </summary>
public static partial class MarkdownText
{
    public static IReadOnlyList<TextPiece> Pieces(string text)
    {
        var pieces = new List<TextPiece>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var inCode = false;
        var code = new StringBuilder();
        var first = true;
        void Break()
        {
            if (!first) Plain(pieces, "\n");
            first = false;
        }
        foreach (var raw in lines)
        {
            if (raw.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (inCode)
                {
                    Break();
                    pieces.Add(new TextPiece(code.ToString().TrimEnd('\n'), null) { Code = true });
                    code.Clear();
                }
                inCode = !inCode;
                continue;
            }
            if (inCode)
            {
                code.Append(raw).Append('\n');
                continue;
            }
            var line = raw.TrimEnd();
            if (Rule().IsMatch(line)) continue;
            Break();
            if (Heading().Match(line) is { Success: true } h)
            {
                foreach (var p in Inline(h.Groups[1].Value)) pieces.Add(p with { Bold = true });
                continue;
            }
            if (Bullet().Match(line) is { Success: true } b)
            {
                Plain(pieces, b.Groups[1].Value + "• ");
                line = b.Groups[2].Value;
            }
            else if (Quote().Match(line) is { Success: true } q)
            {
                Plain(pieces, "│ ");
                line = q.Groups[1].Value;
            }
            pieces.AddRange(Inline(line));
        }
        if (inCode && code.Length > 0)
        {
            Break();
            pieces.Add(new TextPiece(code.ToString().TrimEnd('\n'), null) { Code = true });
        }
        return Merge(pieces);
    }

    /// <summary>One line's emphasis, code and links.</summary>
    private static IEnumerable<TextPiece> Inline(string line)
    {
        var at = 0;
        foreach (Match m in Span().Matches(line))
        {
            if (m.Index > at) foreach (var p in TextLinks.Split(line[at..m.Index])) yield return p;
            if (m.Groups["code"].Success) yield return new TextPiece(m.Groups["code"].Value, null) { Code = true };
            else if (m.Groups["title"].Success)
            {
                var url = m.Groups["url"].Value;
                yield return Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto)
                    ? new TextPiece(m.Groups["title"].Value, uri)
                    : new TextPiece(m.Groups["title"].Value, null);
            }
            else if (m.Groups["bold"].Success) foreach (var p in Inline(m.Groups["bold"].Value)) yield return p with { Bold = true };
            else if (m.Groups["bold2"].Success) foreach (var p in Inline(m.Groups["bold2"].Value)) yield return p with { Bold = true };
            else if (m.Groups["it"].Success) foreach (var p in Inline(m.Groups["it"].Value)) yield return p with { Italic = true };
            else if (m.Groups["it2"].Success) foreach (var p in Inline(m.Groups["it2"].Value)) yield return p with { Italic = true };
            at = m.Index + m.Length;
        }
        if (at < line.Length) foreach (var p in TextLinks.Split(line[at..])) yield return p;
    }

    private static void Plain(List<TextPiece> pieces, string text) => pieces.Add(new TextPiece(text, null));

    /// <summary>Plain runs next to each other become one.</summary>
    private static IReadOnlyList<TextPiece> Merge(List<TextPiece> pieces)
    {
        var out_ = new List<TextPiece>(pieces.Count);
        foreach (var p in pieces)
        {
            if (p.Text.Length == 0) continue;
            if (out_.Count > 0 && out_[^1] is { Link: null } last && p.Link is null && last.Bold == p.Bold && last.Italic == p.Italic && last.Code == p.Code)
                out_[^1] = last with { Text = last.Text + p.Text };
            else out_.Add(p);
        }
        return out_;
    }

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(.*?)\s*#*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(\s*)[-*+]\s+(.*)$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"^\s{0,3}>\s?(.*)$")]
    private static partial Regex Quote();

    [GeneratedRegex(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"`(?<code>[^`]+)`|\[(?<title>[^\]]+)\]\((?<url>[^)\s]+)(?:\s+""[^""]*"")?\)|\*\*(?<bold>[^*]+?)\*\*|__(?<bold2>[^_]+?)__|(?<![\w*])\*(?<it>[^*\s](?:[^*]*[^*\s])?)\*(?![\w*])|(?<![\w_])_(?<it2>[^_\s](?:[^_]*[^_\s])?)_(?![\w_])")]
    private static partial Regex Span();
}
