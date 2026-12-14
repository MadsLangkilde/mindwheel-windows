using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.ViewModels.Layout;
using Windows.Foundation;

namespace MindWheel.App.Controls;

/// <summary>
/// A list and its detail. Side by side when this control itself is wide enough for both minimums
/// (<see cref="AdaptiveCardRule"/>), never by a window threshold; otherwise one at a time: the detail while
/// <see cref="IsDetailShown"/>, else the list.
/// </summary>
public sealed class AdaptiveSplit : Panel
{
    public static readonly DependencyProperty IsDetailShownProperty =
        DependencyProperty.Register(nameof(IsDetailShown), typeof(bool), typeof(AdaptiveSplit), new PropertyMetadata(false, (d, _) => ((AdaptiveSplit)d).InvalidateMeasure()));

    public static readonly DependencyProperty ListWidthProperty =
        DependencyProperty.Register(nameof(ListWidth), typeof(double), typeof(AdaptiveSplit), new PropertyMetadata(340.0, (d, _) => ((AdaptiveSplit)d).InvalidateMeasure()));

    public bool IsDetailShown
    {
        get => (bool)GetValue(IsDetailShownProperty);
        set => SetValue(IsDetailShownProperty, value);
    }

    public double ListWidth
    {
        get => (double)GetValue(ListWidthProperty);
        set => SetValue(ListWidthProperty, value);
    }

    public double DetailMinimum { get; set; } = 320;
    public double Gap { get; set; } = 12;

    /// <summary>True while both parts are shown; the detail's Back button is hidden then.</summary>
    public bool IsSideBySide { get; private set; }

    private UIElement? List => Children.Count > 0 ? Children[0] : null;
    private UIElement? Detail => Children.Count > 1 ? Children[1] : null;

    protected override Size MeasureOverride(Size availableSize)
    {
        IsSideBySide = AdaptiveCardRule.SideBySide(availableSize.Width, DetailMinimum, ListWidth, Gap);
        if (IsSideBySide)
        {
            List?.Measure(new Size(ListWidth, availableSize.Height));
            Detail?.Measure(new Size(Math.Max(0, availableSize.Width - ListWidth - Gap), availableSize.Height));
        }
        else
        {
            List?.Measure(IsDetailShown ? new Size(0, 0) : availableSize);
            Detail?.Measure(IsDetailShown ? availableSize : new Size(0, 0));
        }
        return new Size(double.IsInfinity(availableSize.Width) ? ListWidth : availableSize.Width, double.IsInfinity(availableSize.Height) ? 400 : availableSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (IsSideBySide)
        {
            List?.Arrange(new Rect(0, 0, ListWidth, finalSize.Height));
            Detail?.Arrange(new Rect(ListWidth + Gap, 0, Math.Max(0, finalSize.Width - ListWidth - Gap), finalSize.Height));
        }
        else
        {
            List?.Arrange(IsDetailShown ? new Rect(0, 0, 0, 0) : new Rect(0, 0, finalSize.Width, finalSize.Height));
            Detail?.Arrange(IsDetailShown ? new Rect(0, 0, finalSize.Width, finalSize.Height) : new Rect(0, 0, 0, 0));
        }
        return finalSize;
    }
}
