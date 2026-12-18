namespace MindWheel.Client.Structure;

/// <summary>The options a reply ends with, from its last <c>```choices</c> (or <c>```choices multi</c>) or <c>```strategy</c> block.</summary>
public sealed record TrailingChoices(bool Multi, IReadOnlyList<string> Options, bool IsStrategy);

/// <summary>
/// The fenced blocks a session's replies use to ask (remote-api.md, Session replies): <c>choices</c>,
/// <c>strategy</c> and <c>previews</c>. As KBCore's MarkdownBlocks, ChoiceAnswer and ChoicePreview.
/// </summary>
public static class ChoiceBlocks
{
    private sealed record Block(string Kind, bool Multi, IReadOnlyList<string> Lines);

    /// <summary>The paragraphs and fenced blocks of a reply, in order: (kind, options) for a fence, the text for a paragraph.</summary>
    internal static IEnumerable<(string? Fence, IReadOnlyList<string> Lines, string? Paragraph)> Blocks(string markdown) =>
        Parse(markdown).Select(b => (b.Fence?.Kind, b.Fence?.Lines ?? (IReadOnlyList<string>)[], b.Paragraph));

    private static List<(Block? Fence, string? Paragraph)> Parse(string markdown)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var out_ = new List<(Block?, string?)>();
        var paragraph = new List<string>();
        void Flush()
        {
            var text = string.Join("\n", paragraph).Trim();
            if (text.Length > 0) out_.Add((null, text));
            paragraph.Clear();
        }
        var i = 0;
        while (i < lines.Length)
        {
            var t = lines[i].Trim();
            if (t.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                var words = t[3..].Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var body = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal)) body.Add(lines[i++]);
                i++;
                var first = words.FirstOrDefault() ?? "";
                if (first is "choices")
                {
                    var options = body.Select(CleanOption).Where(o => o.Length > 0).ToList();
                    if (options.Count > 0) out_.Add((new Block("choices", words.Contains("multi"), options), null));
                }
                else if (first is "strategy" or "strategies")
                {
                    var options = body.Select(CleanOption).Where(o => o.Length > 0).ToList();
                    if (options.Count > 0) out_.Add((new Block("strategy", false, options), null));
                }
                else if (first is "previews" or "preview") out_.Add((new Block("previews", false, body), null));
                else out_.Add((new Block("code", false, body), null));
                continue;
            }
            if (t.Length == 0) Flush();
            else paragraph.Add(lines[i]);
            i++;
        }
        Flush();
        return out_;
    }

    public static string CleanOption(string line)
    {
        var t = line.Trim();
        foreach (var prefix in new[] { "- [ ] ", "- ", "* ", "• " })
        {
            if (!t.StartsWith(prefix, StringComparison.Ordinal)) continue;
            t = t[prefix.Length..];
            break;
        }
        var d = 0;
        while (d < t.Length && char.IsDigit(t[d])) d++;
        if (d > 0 && d < t.Length && t[d] is '.' or ')') t = t[(d + 1)..].Trim();
        return t;
    }

    /// <summary>An option as its button shows it and as a click sends it: without "(Recommended)".</summary>
    public static string Label(string option) =>
        option.Replace("(Recommended)", "", StringComparison.Ordinal).Replace("(recommended)", "", StringComparison.Ordinal).Trim();

    public static bool IsRecommended(string option) => option.Contains("(Recommended)", StringComparison.OrdinalIgnoreCase);

    /// <summary>The options of the last choices or strategy block, when the reply ends by asking.</summary>
    public static TrailingChoices? Trailing(string markdown)
    {
        var blocks = Parse(markdown);
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            var (fence, _) = blocks[i];
            if (fence is null) continue;
            switch (fence.Kind)
            {
                case "choices": return new TrailingChoices(fence.Multi, fence.Lines, false);
                case "strategy": return new TrailingChoices(false, fence.Lines, true);
                case "previews": continue;
                default: return null;
            }
        }
        return null;
    }

    /// <summary>The options a reply ends with: its choices block, or a plain list it asks the user to pick from (KBCore's OpenQuestion.choices).</summary>
    public static TrailingChoices? Choices(string markdown) =>
        Trailing(markdown) ?? (ProseChoices(markdown) is { } prose ? new TrailingChoices(false, prose.Options, false) : null);

    /// <summary>
    /// A reply that asks the user to pick from a plain list instead of a choices block ("Which way should it go?" and a
    /// numbered or bulleted list, or a list and "Which one do you want?"): its question in a line and the options, so
    /// it can be answered with buttons. Null for a list that only reports something. As KBCore's OpenQuestion.proseChoices.
    /// </summary>
    public static (string Question, IReadOnlyList<string> Options)? ProseChoices(string markdown)
    {
        var blocks = MarkdownLines.Parse(markdown);
        string? closing = null;
        if (blocks.Count > 0 && blocks[^1].Kind == MarkdownLines.Paragraph)
        {
            var line = blocks[^1].Text.Trim();
            if (!line.EndsWith('?') || line.Length > 200 || !Asks(line)) return null;
            closing = line;
            blocks.RemoveAt(blocks.Count - 1);
        }
        var items = new List<string>();
        while (blocks.Count > 0 && blocks[^1].Kind == MarkdownLines.ListItem)
        {
            var item = blocks[^1];
            blocks.RemoveAt(blocks.Count - 1);
            if (item.Indent > 0) continue;
            if (item.Checked is not null) return null;
            items.Insert(0, item.Text);
        }
        if (items.Count is < 2 or > 8) return null;
        string? intro = blocks.Count > 0 && blocks[^1].Kind is MarkdownLines.Paragraph or MarkdownLines.Heading ? blocks[^1].Text.Trim() : null;
        string asking;
        if (closing is not null) asking = closing;
        else if (intro is not null && (intro.EndsWith('?') || (intro.EndsWith(':') && Asks(intro)))) asking = intro;
        else return null;
        var options = items.Select(ProseLabel).ToList();
        if (!options.All(o => o.Length is > 0 and <= 160) || options.Distinct().Count() != options.Count) return null;
        var question = asking.Split('\n').LastOrDefault(l => l.Trim().Length > 0) ?? asking;
        return (question.Replace("**", "", StringComparison.Ordinal).Trim(), options);
    }

    private static readonly string[] AskingWords =
    [
        "which", "what would you", "what do you", "should i", "shall i", "do you want", "would you like", "would you prefer", "prefer",
        "pick", "choose", "choice", "decide", "let me know", "how do you want", "how should", "your call", "up to you", "of these",
        "of them", "one of", "go with",
    ];

    private static bool Asks(string text)
    {
        var t = text.ToLowerInvariant();
        return AskingWords.Any(t.Contains);
    }

    /// <summary>An option as a button says it: its bold label when it starts with one ("**Memory**: faster…"), else the item without markdown.</summary>
    internal static string ProseLabel(string item)
    {
        var t = item.Trim();
        if (t.StartsWith("**", StringComparison.Ordinal) && t.IndexOf("**", 2, StringComparison.Ordinal) is var end and > 2)
        {
            var bold = t[2..end].Trim();
            if (bold.Length > 0) return bold;
        }
        return t.Replace("**", "", StringComparison.Ordinal).Replace("`", "", StringComparison.Ordinal).Trim();
    }

    /// <summary>
    /// The links of a reply's <c>```capture</c> blocks: pages Claude can't open, for the user to open in the app's own
    /// browser, where they are signed in, and share (<c>session.capture</c>). As KBCore's MarkdownBlocks.captures.
    /// </summary>
    public static IReadOnlyList<string> Captures(string markdown)
    {
        var urls = new List<string>();
        var inCapture = false;
        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var t = line.Trim();
            if (inCapture)
            {
                if (t.StartsWith("```", StringComparison.Ordinal)) inCapture = false;
                else if (t.StartsWith("http", StringComparison.OrdinalIgnoreCase)) urls.Add(t);
                continue;
            }
            if (t.StartsWith("```", StringComparison.Ordinal) && IsCaptureFence(t)) inCapture = true;
        }
        return urls;
    }

    private static bool IsCaptureFence(string trimmed) =>
        trimmed[3..].Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() == "capture";

    /// <summary>The reply without its choices, strategy, previews and capture blocks, for views that draw them themselves.</summary>
    public static string WithoutBlocks(string markdown)
    {
        var out_ = new List<string>();
        var skipping = false;
        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var t = line.Trim();
            if (skipping)
            {
                if (t.StartsWith("```", StringComparison.Ordinal)) skipping = false;
                continue;
            }
            if (t.StartsWith("```", StringComparison.Ordinal))
            {
                var info = t[3..].Trim().ToLowerInvariant();
                if (new[] { "choices", "previews", "preview", "strategy" }.Any(info.StartsWith) || IsCaptureFence(t))
                {
                    skipping = true;
                    continue;
                }
            }
            out_.Add(line);
        }
        return string.Join("\n", out_).Trim();
    }

    /// <summary>The options <paramref name="answer"/> picks from the reply's last choices block; null when it isn't an answer to them.</summary>
    public static IReadOnlySet<string>? Picked(string answer, string reply)
    {
        var c = Trailing(reply) ?? LastChoices(reply);
        if (c is null) return null;
        var labels = c.Options.Select(Label).ToList();
        var a = answer.Trim();
        if (labels.Contains(a)) return new HashSet<string> { a };
        if (c.Multi)
        {
            var parts = a.Split(", ");
            if (parts.Length > 1 && parts.All(labels.Contains)) return parts.ToHashSet();
        }
        return null;
    }

    private static TrailingChoices? LastChoices(string reply)
    {
        var last = Parse(reply).LastOrDefault(b => b.Fence?.Kind == "choices").Fence;
        return last is null ? null : new TrailingChoices(last.Multi, last.Lines, false);
    }

    /// <summary>What a click on choices sends: the labels, several joined with ", ".</summary>
    public static string Answer(IEnumerable<string> picked) => string.Join(", ", picked.Select(Label));

    /// <summary>What picking a strategy sends.</summary>
    public static string StrategyAnswer(string slug, string? title) =>
        string.IsNullOrWhiteSpace(slug) || slug.Equals("none", StringComparison.OrdinalIgnoreCase) ? "No strategy." : $"Use the “{title ?? slug}” strategy ({slug}).";
}
