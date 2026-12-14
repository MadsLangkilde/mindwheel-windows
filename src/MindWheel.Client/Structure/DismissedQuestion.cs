using System.Text.RegularExpressions;

namespace MindWheel.Client.Structure;

/// <summary>A question the user dismissed, as the conversation keeps it: short and quiet (KBCore's DismissedQuestion).</summary>
public static partial class DismissedQuestion
{
    /// <summary>The reply's words with its options as "• label" lines; code, tables, rules and previews left out.</summary>
    public static string Condensed(string markdown)
    {
        var lines = new List<string>();
        foreach (var (fence, options, paragraph) in ChoiceBlocks.Blocks(markdown))
        {
            if (fence is "choices" or "strategy") lines.AddRange(options.Select(o => "• " + ChoiceBlocks.Label(o)));
            if (paragraph is null) continue;
            foreach (var raw in paragraph.Split('\n'))
            {
                var t = raw.Trim();
                if (t.Length == 0 || t.StartsWith('|') || Rule().IsMatch(t)) continue;
                t = Heading().Replace(t, "");
                if (t.StartsWith('>')) t = t.TrimStart('>').Trim();
                lines.Add(t);
            }
        }
        return string.Join("\n", lines);
    }

    [GeneratedRegex(@"^(-{3,}|\*{3,}|_{3,})$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^#{1,6}\s+")]
    private static partial Regex Heading();
}
