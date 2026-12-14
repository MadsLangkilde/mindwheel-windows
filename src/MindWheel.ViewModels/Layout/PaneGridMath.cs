namespace MindWheel.ViewModels.Layout;

/// <summary>
/// Where each pane goes: rows top to bottom, a row's panes side by side when each gets at least
/// <c>minWidth</c>, else one below the other. Every line shares the height, but never gets less than
/// <c>minHeight</c> (the panes then scroll as a whole). Nothing is squeezed.
/// </summary>
public static class PaneGridMath
{
    public static (IReadOnlyList<ItemRect> Rects, double Height) Arrange(IReadOnlyList<int> rowCounts, double width, double height,
        double minWidth = 320, double minHeight = 280, double gap = 8)
    {
        var lines = new List<(int First, int Count)>();
        var index = 0;
        foreach (var count in rowCounts.Where(c => c > 0))
        {
            var side = count == 1 || (width - gap * (count - 1)) / count >= minWidth;
            if (side) lines.Add((index, count));
            else for (var i = 0; i < count; i++) lines.Add((index + i, 1));
            index += count;
        }
        if (lines.Count == 0) return ([], 0);
        var available = double.IsInfinity(height) || height <= 0 ? minHeight * lines.Count + gap * (lines.Count - 1) : height;
        var lineHeight = Math.Max(minHeight, (available - gap * (lines.Count - 1)) / lines.Count);
        var rects = new List<ItemRect>();
        var y = 0.0;
        foreach (var (first, count) in lines)
        {
            var w = (width - gap * (count - 1)) / count;
            for (var i = 0; i < count; i++) rects.Add(new ItemRect(i * (w + gap), y, w, lineHeight));
            y += lineHeight + gap;
        }
        return (rects, y - gap);
    }
}
