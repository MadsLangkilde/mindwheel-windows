namespace MindWheel.ViewModels.Layout;

/// <summary>Where a movable panel sits in a session: docked into the layout, never over the content.</summary>
public enum PanelDock { Top, Bottom, Trailing }

/// <summary>The docks' names, titles and the drop rule (the Mac's <c>PanelDock</c>).</summary>
public static class PanelDocks
{
    public const PanelDock Standard = PanelDock.Bottom;

    public const string TopTitle = "Top";
    public const string BottomTitle = "Bottom, Above the Input";
    public const string TrailingTitle = "Right Side";
    public const string DefaultPlaceTitle = "Back to the Default Place";

    public static string Title(PanelDock dock) => dock switch
    {
        PanelDock.Top => TopTitle,
        PanelDock.Trailing => TrailingTitle,
        _ => BottomTitle,
    };

    /// <summary>Top and bottom run the whole width, so a row has room for its buttons side by side.</summary>
    public static bool IsWide(PanelDock dock) => dock != PanelDock.Trailing;

    /// <summary>
    /// Where a panel dropped at (<paramref name="x"/>, <paramref name="y"/>) in a view of the given size goes: the
    /// right quarter is the right side, otherwise the upper half is the top and the lower half the bottom.
    /// </summary>
    public static PanelDock Drop(double x, double y, double width, double height)
    {
        if (x > width * 0.75) return PanelDock.Trailing;
        return y < height / 2 ? PanelDock.Top : PanelDock.Bottom;
    }

    /// <summary>The saved name (the values the Mac saves); anything else, older places included, is the default.</summary>
    public static PanelDock Parse(string? saved) => saved switch
    {
        "top" => PanelDock.Top,
        "bottom" => PanelDock.Bottom,
        "trailing" => PanelDock.Trailing,
        _ => Standard,
    };

    public static string Name(PanelDock dock) => dock switch
    {
        PanelDock.Top => "top",
        PanelDock.Trailing => "trailing",
        _ => "bottom",
    };

    public static string Key(string panel) => $"layout.{panel}";
}

/// <summary>
/// The size of one side of a split the user drags: never smaller than <c>least</c>, and always leaving <c>keep</c> of
/// <c>total</c> to the other side (so a panel never takes more room than the area has).
/// </summary>
public static class SplitSize
{
    public static double Clamp(double value, double total, double least, double keep) => Math.Max(least, Math.Min(value, total - keep));
}

/// <summary>Where each part of a session goes around a docked panel.</summary>
public readonly record struct DockedFrames(ItemRect Transcript, ItemRect Input, ItemRect Panel, ItemRect Handle);

/// <summary>
/// A panel docked in a session (the "Waiting on you" panel): its sizes, the room it leaves the conversation and the
/// input, and where everything goes. The WinUI <c>DockedSessionLayout</c> calls this from Measure and Arrange.
/// </summary>
public static class DockedPanelMath
{
    public const double LeastHeight = 100;
    /// <summary>Room the conversation and the input keep beside the panel.</summary>
    public const double KeepHeight = 240;
    public const double LeastWidth = 260;
    public const double KeepWidth = 340;
    public const double StandardHeight = 280;
    public const double StandardWidth = 400;

    /// <summary>Where the panel shows: where the user put it, except that the right side falls back to the bottom while the view is too narrow for both.</summary>
    public static PanelDock Shown(PanelDock dock, double viewWidth) =>
        dock == PanelDock.Trailing && viewWidth < LeastWidth + KeepWidth ? PanelDock.Bottom : dock;

    /// <summary>The most height the panel takes at the top or bottom.</summary>
    public static double Height(double saved, double viewHeight) => SplitSize.Clamp(saved, viewHeight, LeastHeight, KeepHeight);

    /// <summary>The panel's width on the right side.</summary>
    public static double Width(double saved, double viewWidth) => SplitSize.Clamp(saved, viewWidth, LeastWidth, KeepWidth);

    /// <summary>
    /// Places the conversation, the input, the panel and the line between panel and conversation. <paramref name="shown"/>
    /// is null without a panel. At the top or bottom the panel is <paramref name="panelHeight"/> high (its content, up
    /// to <see cref="Height"/>) and runs the whole width; on the right side it is <paramref name="panelWidth"/> wide and
    /// the whole height, beside the conversation and the input. <paramref name="gap"/> separates the input from what is above it.
    /// </summary>
    public static DockedFrames Arrange(PanelDock? shown, double width, double height, double inputHeight, double panelHeight, double panelWidth,
        double handle = 6, double gap = 6)
    {
        var none = new ItemRect(0, 0, 0, 0);
        var input = Math.Max(0, inputHeight);
        switch (shown)
        {
            case PanelDock.Top:
            {
                var p = Math.Max(0, panelHeight);
                var t = Math.Max(0, height - p - handle - gap - input);
                return new(new ItemRect(0, p + handle, width, t), new ItemRect(0, p + handle + t + gap, width, input),
                    new ItemRect(0, 0, width, p), new ItemRect(0, p, width, handle));
            }
            case PanelDock.Bottom:
            {
                var p = Math.Max(0, panelHeight);
                var t = Math.Max(0, height - p - handle - gap - input);
                return new(new ItemRect(0, 0, width, t), new ItemRect(0, t + handle + p + gap, width, input),
                    new ItemRect(0, t + handle, width, p), new ItemRect(0, t, width, handle));
            }
            case PanelDock.Trailing:
            {
                var left = Math.Max(0, width - panelWidth - handle);
                var t = Math.Max(0, height - gap - input);
                return new(new ItemRect(0, 0, left, t), new ItemRect(0, t + gap, left, input),
                    new ItemRect(left + handle, 0, Math.Max(0, panelWidth), height), new ItemRect(left, 0, handle, height));
            }
            default:
            {
                var t = Math.Max(0, height - gap - input);
                return new(new ItemRect(0, 0, width, t), new ItemRect(0, t + gap, width, input), none, none);
            }
        }
    }
}
