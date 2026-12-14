using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.ViewModels.Layout;
using Windows.Foundation;

namespace MindWheel.App.Controls;

/// <summary>
/// An ItemsRepeater layout that wraps whole items onto new rows. An item wider than the row is measured at the row's
/// width so its text wraps inside it. The arithmetic is <see cref="FlowLayoutMath"/>, tested on its own.
/// </summary>
public sealed class WrapLayout : NonVirtualizingLayout
{
    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(WrapLayout), new PropertyMetadata(6.0, (d, _) => ((WrapLayout)d).InvalidateMeasure()));

    public static readonly DependencyProperty LineSpacingProperty =
        DependencyProperty.Register(nameof(LineSpacing), typeof(double), typeof(WrapLayout), new PropertyMetadata(6.0, (d, _) => ((WrapLayout)d).InvalidateMeasure()));

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    public double LineSpacing
    {
        get => (double)GetValue(LineSpacingProperty);
        set => SetValue(LineSpacingProperty, value);
    }

    private IReadOnlyList<ItemRect> _rects = [];

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        var sizes = new List<ItemSize>(context.Children.Count);
        foreach (var child in context.Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            var desired = child.DesiredSize;
            if (desired.Width > availableSize.Width)
            {
                child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                desired = new Size(availableSize.Width, child.DesiredSize.Height);
            }
            sizes.Add(new ItemSize(desired.Width, desired.Height));
        }
        var (rects, width, height) = FlowLayoutMath.Arrange(sizes, availableSize.Width, Spacing, LineSpacing);
        _rects = rects;
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        for (var i = 0; i < context.Children.Count && i < _rects.Count; i++)
        {
            var r = _rects[i];
            context.Children[i].Arrange(new Rect(r.X, r.Y, r.Width, r.Height));
        }
        return finalSize;
    }
}
