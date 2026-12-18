namespace MindWheel.Client.Structure;

/// <summary>
/// The blocks of a reply as KBCore's MarkdownBlocks.parse sees them, only as far as telling a question with a plain
/// list of options apart needs: paragraphs, headings and list items, everything else as "other".
/// </summary>
internal static class MarkdownLines
{
    public const string Paragraph = "paragraph";
    public const string Heading = "heading";
    public const string ListItem = "listItem";
    public const string Other = "other";

    public sealed record Block(string Kind, string Text, int Indent = 0, bool? Checked = null);

    public static List<Block> Parse(string markdown)
    {
        var blocks = new List<Block>();
        var paragraph = new List<string>();
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        void Flush()
        {
            var text = string.Join("\n", paragraph).Trim();
            if (text.Length > 0) blocks.Add(new Block(Paragraph, text));
            paragraph.Clear();
        }
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i];
            var t = line.Trim();
            if (t.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                i++;
                while (i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal)) i++;
                i++;
                blocks.Add(new Block(Other, ""));
                continue;
            }
            if (t.Length == 0)
            {
                Flush();
                i++;
                continue;
            }
            if (HeadingText(t) is { } h)
            {
                Flush();
                blocks.Add(new Block(Heading, h));
                i++;
                continue;
            }
            if (t is "---" or "***" or "___")
            {
                Flush();
                blocks.Add(new Block(Other, ""));
                i++;
                continue;
            }
            if (t.StartsWith('|') && i + 1 < lines.Length && IsTableSeparator(lines[i + 1]))
            {
                Flush();
                i += 2;
                while (i < lines.Length && lines[i].Trim().StartsWith('|')) i++;
                blocks.Add(new Block(Other, ""));
                continue;
            }
            if (t.StartsWith('>'))
            {
                Flush();
                while (i < lines.Length && lines[i].Trim().StartsWith('>')) i++;
                blocks.Add(new Block(Other, ""));
                continue;
            }
            if (Item(line) is { } item)
            {
                Flush();
                i++;
                // Lazy continuation lines belong to the item.
                while (i < lines.Length)
                {
                    var next = lines[i];
                    var nt = next.Trim();
                    if (nt.Length == 0 || Item(next) is not null || HeadingText(nt) is not null || nt.StartsWith("```", StringComparison.Ordinal)
                        || !(next.StartsWith("  ", StringComparison.Ordinal) || next.StartsWith('\t'))) break;
                    item = item with { Text = item.Text + " " + nt };
                    i++;
                }
                blocks.Add(item);
                continue;
            }
            paragraph.Add(line);
            i++;
        }
        Flush();
        return blocks;
    }

    private static string? HeadingText(string t)
    {
        var hashes = t.TakeWhile(c => c == '#').Count();
        return hashes is >= 1 and <= 6 && t.Length > hashes && t[hashes] == ' ' ? t[hashes..].Trim() : null;
    }

    private static Block? Item(string line)
    {
        var leading = line.TakeWhile(c => c is ' ' or '\t').ToList();
        var indent = leading.Sum(c => c == '\t' ? 4 : 1) / 2;
        var t = line[leading.Count..];
        string rest;
        if (t.Length >= 2 && "-*+".Contains(t[0]) && t[1] == ' ')
        {
            rest = t[2..];
        }
        else
        {
            var digits = t.TakeWhile(char.IsDigit).Count();
            if (digits is 0 or >= 4 || t.Length < digits + 2 || t[digits] is not ('.' or ')') || t[digits + 1] != ' ') return null;
            rest = t[(digits + 2)..];
        }
        bool? isChecked = null;
        if (rest.StartsWith("[ ] ", StringComparison.Ordinal)) { isChecked = false; rest = rest[4..]; }
        else if (rest.StartsWith("[x] ", StringComparison.Ordinal) || rest.StartsWith("[X] ", StringComparison.Ordinal)) { isChecked = true; rest = rest[4..]; }
        return new Block(ListItem, rest.Trim(), indent, isChecked);
    }

    private static bool IsTableSeparator(string line)
    {
        var t = line.Trim();
        return t.StartsWith('|') && t.Contains('-') && t.All(c => "|-: ".Contains(c));
    }
}
