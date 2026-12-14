namespace MindWheel.Client.Structure;

/// <summary>
/// A long text pasted into a message box: shown as a chip ("Pasted text · 42 lines") instead of filling the box, and
/// sent after what was typed (remote-api.md, Long pastes). As KBCore's PastedText.
/// </summary>
public sealed class PastedText(string text)
{
    public const int MinLines = 8;
    public const int MinCharacters = 800;

    /// <summary>With Windows line ends made <c>\n</c>.</summary>
    public string Text { get; } = Normalize(text);

    public int Lines => LineCount(Text);
    public string Label => Lines == 1 ? "Pasted text · 1 line" : $"Pasted text · {Lines} lines";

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

    /// <summary>The message to send: what was typed, then each pasted text, a blank line between.</summary>
    public static string Message(string typed, IEnumerable<PastedText> pastes) =>
        string.Join("\n\n", new[] { typed.Trim() }.Concat(pastes.Select(p => p.Text.Trim('\n'))).Where(s => s.Length > 0));

    /// <summary>What the conversation shows for it: what was typed, and a line per pasted text instead of its contents.</summary>
    public static string Display(string typed, IEnumerable<PastedText> pastes) =>
        string.Join("\n", new[] { typed.Trim() }.Concat(pastes.Select(p => "📋 " + p.Label)).Where(s => s.Length > 0));
}
