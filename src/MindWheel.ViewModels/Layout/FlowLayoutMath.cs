namespace MindWheel.ViewModels.Layout;

public readonly record struct ItemSize(double Width, double Height);

public readonly record struct ItemRect(double X, double Y, double Width, double Height);

/// <summary>
/// Where wrapping chips go: left to right, a new row when the next whole chip doesn't fit. A chip wider than the
/// row gets a row of its own at the row's width (its text wraps inside it), so nothing is cut off and nothing
/// scrolls sideways. The WinUI <c>WrapLayout</c> calls this from Measure and Arrange.
/// </summary>
public static class FlowLayoutMath
{
    public static (IReadOnlyList<ItemRect> Rects, double Width, double Height) Arrange(
        IReadOnlyList<ItemSize> sizes, double availableWidth, double spacing = 6, double lineSpacing = 6)
    {
        var rects = new List<ItemRect>(sizes.Count);
        if (double.IsInfinity(availableWidth) || double.IsNaN(availableWidth) || availableWidth <= 0)
            availableWidth = double.PositiveInfinity;
        double x = 0, y = 0, rowHeight = 0, widest = 0;
        foreach (var s in sizes)
        {
            var w = Math.Min(Math.Max(0, s.Width), availableWidth);
            if (x > 0 && x + w > availableWidth + 0.5)
            {
                y += rowHeight + lineSpacing;
                x = 0;
                rowHeight = 0;
            }
            rects.Add(new ItemRect(x, y, w, s.Height));
            rowHeight = Math.Max(rowHeight, s.Height);
            widest = Math.Max(widest, x + w);
            x += w + spacing;
        }
        return (rects, widest, sizes.Count == 0 ? 0 : y + rowHeight);
    }
}

/// <summary>
/// Cards decide their layout by their own width, never a window threshold: side by side only when both parts get
/// their minimum, otherwise stacked.
/// </summary>
public static class AdaptiveCardRule
{
    public static bool SideBySide(double cardWidth, double mainMinimum = 260, double asideMinimum = 160, double spacing = 12) =>
        cardWidth >= mainMinimum + asideMinimum + spacing;
}
