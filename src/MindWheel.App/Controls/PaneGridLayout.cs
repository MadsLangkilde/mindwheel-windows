using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.ViewModels.Layout;
using Windows.Foundation;

namespace MindWheel.App.Controls;

/// <summary>
/// Places session panes in rows (<see cref="RowCounts"/>), side by side while each gets its width, else one below
/// the other. The arithmetic is <see cref="PaneGridMath"/>.
/// </summary>
public sealed class PaneGridLayout : NonVirtualizingLayout
{
    public static readonly DependencyProperty RowCountsProperty =
        DependencyProperty.Register(nameof(RowCounts), typeof(IReadOnlyList<int>), typeof(PaneGridLayout), new PropertyMetadata(null, (d, _) => ((PaneGridLayout)d).InvalidateMeasure()));

    public IReadOnlyList<int>? RowCounts
    {
        get => (IReadOnlyList<int>?)GetValue(RowCountsProperty);
        set => SetValue(RowCountsProperty, value);
    }

    private IReadOnlyList<ItemRect> _rects = [];

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        var counts = RowCounts is { Count: > 0 } c && c.Sum() == context.Children.Count ? c : [context.Children.Count];
        var width = double.IsInfinity(availableSize.Width) ? 800 : availableSize.Width;
        var (rects, height) = PaneGridMath.Arrange(counts, width, availableSize.Height);
        _rects = rects;
        for (var i = 0; i < context.Children.Count && i < rects.Count; i++)
            context.Children[i].Measure(new Size(rects[i].Width, rects[i].Height));
        return new Size(width, height);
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
