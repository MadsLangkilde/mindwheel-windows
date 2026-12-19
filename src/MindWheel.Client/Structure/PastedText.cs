using System.Text;
using System.Text.RegularExpressions;

namespace MindWheel.Client.Structure;

/// <summary>
/// A long text pasted into a message box (remote-api.md, Long pastes; as KBCore's PastedText). In the box it is a token
/// at the cursor, <c>[Pasted text #1 · 23 lines]</c>, numbered per message. On send each token is replaced in place,
/// on lines of its own, by
/// <code>
/// &lt;pasted-text lines="23"&gt;
/// …the text as pasted…
/// &lt;/pasted-text&gt;
/// </code>
/// and a message shows each block where it was, collapsed, to expand (<see cref="Segments"/>).
/// </summary>
public sealed partial class PastedText(string text)
{
    public const int MinLines = 8;
    public const int MinCharacters = 800;
    private const string Close = "</pasted-text>";
    private const string EscapedClose = "<\\/pasted-text>";

    /// <summary>With Windows line ends made <c>\n</c>.</summary>
    public string Text { get; } = Normalize(text);

    public int Lines => LineCount(Text);
    public string Label => LinesLabel(Lines);

    public static string LinesLabel(int lines) => lines == 1 ? "Pasted text · 1 line" : $"Pasted text · {lines} lines";

    public static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    public static bool IsLong(string text)
    {
        var t = Normalize(text);
        return LineCount(t) >= MinLines || t.Length >= MinCharacters;
    }

    public static int LineCount(string text)
    {
        var trimmed = Normalize(text).Trim('\n');
        return trimmed.Length == 0 ? 0 : trimmed.Split('\n').Length;
    }

    /// <summary>The token that stands for paste number <paramref name="number"/> (from 1) in the message box.</summary>
    public string Token(int number) => $"[Pasted text #{number} · {(Lines == 1 ? "1 line" : $"{Lines} lines")}]";

    /// <summary>The block that is sent in its place.</summary>
    public string Block => $"<pasted-text lines=\"{Lines}\">\n{Text.Trim('\n').Replace(Close, EscapedClose)}\n{Close}";

    /// <summary>
    /// The message to send: <paramref name="withTokens"/> with each paste's token (<c>pastes[0]</c> is #1) replaced by its
    /// block on lines of its own (spaces beside the token dropped). A paste whose token was deleted isn't sent.
    /// </summary>
    public static string Message(string withTokens, IReadOnlyList<PastedText> pastes)
    {
        var text = Normalize(withTokens);
        if (pastes.Count == 0) return text.Trim();
        var tokens = pastes.Select((p, i) => (Token: p.Token(i + 1), Paste: p)).ToList();
        var sb = new StringBuilder();
        var at = 0;
        while (at < text.Length)
        {
            var hit = tokens.Select(t => (t.Token, t.Paste, At: text.IndexOf(t.Token, at, StringComparison.Ordinal)))
                .Where(t => t.At >= 0).OrderBy(t => t.At).FirstOrDefault();
            if (hit.Token is null)
            {
                sb.Append(text, at, text.Length - at);
                break;
            }
            sb.Append(text, at, hit.At - at);
            while (sb.Length > 0 && sb[^1] is ' ' or '\t') sb.Length--;
            if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
            sb.Append(hit.Paste.Block);
            at = hit.At + hit.Token.Length;
            while (at < text.Length && text[at] is ' ' or '\t') at++;
            if (at < text.Length && text[at] != '\n') sb.Append('\n');
        }
        return sb.ToString().Trim();
    }

    /// <summary>A message's parts in order: text as written, and each pasted block's text and line count.</summary>
    public static IReadOnlyList<PasteSegment> Segments(string message)
    {
        var parts = new List<PasteSegment>();
        var text = Normalize(message);
        var at = 0;
        foreach (Match m in BlockPattern().Matches(text))
        {
            AddText(parts, text[at..m.Index]);
            var content = m.Groups["text"].Value.Replace(EscapedClose, Close);
            var lines = int.TryParse(m.Groups["lines"].Value, out var n) ? n : LineCount(content);
            parts.Add(new PasteSegment(content, true, lines));
            at = m.Index + m.Length;
        }
        AddText(parts, text[at..]);
        return parts;
    }

    public static bool HasBlocks(string message) => BlockPattern().IsMatch(Normalize(message));

    /// <summary>
    /// A sent message back in the box (Cancel and Edit): each block a token again, numbered from
    /// <paramref name="firstNumber"/>, and the pastes to go with them.
    /// </summary>
    public static (string Draft, IReadOnlyList<PastedText> Pastes) Tokenize(string message, int firstNumber = 1)
    {
        var pastes = new List<PastedText>();
        var parts = new List<string>();
        foreach (var s in Segments(message))
        {
            if (!s.IsPaste)
            {
                parts.Add(s.Text);
                continue;
            }
            var paste = new PastedText(s.Text);
            pastes.Add(paste);
            parts.Add(paste.Token(firstNumber + pastes.Count - 1));
        }
        return (string.Join("\n", parts), pastes);
    }

    /// <summary>
    /// The token the caret is at the edge of (or inside), so Backspace after it or Delete before it removes it whole.
    /// <paramref name="backward"/>: Backspace; otherwise Delete.
    /// </summary>
    public static (int Start, int Length)? TokenAt(string text, int caret, bool backward)
    {
        foreach (Match m in TokenPattern().Matches(text))
        {
            var end = m.Index + m.Length;
            if (backward ? caret > m.Index && caret <= end : caret >= m.Index && caret < end) return (m.Index, m.Length);
        }
        return null;
    }

    private static void AddText(List<PasteSegment> parts, string text)
    {
        var t = parts.Count > 0 && parts[^1].IsPaste ? text.TrimStart() : text;
        t = t.TrimEnd();
        if (t.Length > 0) parts.Add(new PasteSegment(t, false, 0));
    }

    [GeneratedRegex("<pasted-text lines=\"(?<lines>\\d+)\">\\n(?<text>[\\s\\S]*?)\\n</pasted-text>")]
    private static partial Regex BlockPattern();

    [GeneratedRegex("\\[Pasted text #\\d+ · \\d+ lines?\\]")]
    private static partial Regex TokenPattern();
}

/// <summary>A part of a message: text as written, or a pasted text (<see cref="IsPaste"/>) with its line count.</summary>
public sealed record PasteSegment(string Text, bool IsPaste, int Lines)
{
    public string Label => PastedText.LinesLabel(Lines);
    public string FirstLine => Text.TrimStart('\n').Split('\n')[0];
}
