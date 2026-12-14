using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.ViewModels.Layout;
using Windows.Foundation;

namespace MindWheel.App.Controls;

/// <summary>A panel that wraps whole children onto new rows, for toolbars and button rows that must never clip.</summary>
public sealed class WrapPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(WrapPanel), new PropertyMetadata(8.0, (d, _) => ((WrapPanel)d).InvalidateMeasure()));

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private IReadOnlyList<ItemRect> _rects = [];

    protected override Size MeasureOverride(Size availableSize)
    {
        var sizes = new List<ItemSize>();
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            sizes.Add(child.Visibility == Visibility.Collapsed ? new ItemSize(0, 0) : new ItemSize(child.DesiredSize.Width, child.DesiredSize.Height));
        }
        var (rects, width, height) = FlowLayoutMath.Arrange(sizes, availableSize.Width, Spacing, Spacing);
        _rects = rects;
        return new Size(double.IsInfinity(availableSize.Width) ? width : Math.Min(width, availableSize.Width), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        for (var i = 0; i < Children.Count && i < _rects.Count; i++)
        {
            var r = _rects[i];
            Children[i].Arrange(new Rect(r.X, r.Y, r.Width, r.Height));
        }
        return finalSize;
    }
}
