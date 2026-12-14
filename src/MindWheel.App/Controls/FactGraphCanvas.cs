using System.Collections.Specialized;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using MindWheel.ViewModels.Knowledge;

namespace MindWheel.App.Controls;

/// <summary>Draws the fact graph: nodes laid out by <see cref="FactGraphBuilder"/> on a unit square, scaled to this control.</summary>
public sealed partial class FactGraphCanvas : Canvas
{
    private static readonly Windows.UI.Color[] Palette =
    [
        ColorHelper.FromArgb(255, 0x1F, 0x3A, 0x6E), ColorHelper.FromArgb(255, 0x2E, 0x8B, 0x57), ColorHelper.FromArgb(255, 0xC0, 0x6C, 0x1E),
        ColorHelper.FromArgb(255, 0x8E, 0x44, 0xAD), ColorHelper.FromArgb(255, 0xB0, 0x3A, 0x2E), ColorHelper.FromArgb(255, 0x16, 0x7D, 0x8C),
    ];

    public static readonly DependencyProperty GraphProperty =
        DependencyProperty.Register(nameof(Graph), typeof(FactGraphViewModel), typeof(FactGraphCanvas), new PropertyMetadata(null, (d, e) => ((FactGraphCanvas)d).Attach(e.OldValue as FactGraphViewModel, e.NewValue as FactGraphViewModel)));

    public FactGraphCanvas()
    {
        SizeChanged += (_, _) => Draw();
        MinHeight = 240;
    }

    public FactGraphViewModel? Graph
    {
        get => (FactGraphViewModel?)GetValue(GraphProperty);
        set => SetValue(GraphProperty, value);
    }

    private void Attach(FactGraphViewModel? old, FactGraphViewModel? now)
    {
        if (old is not null) old.Nodes.CollectionChanged -= OnChanged;
        if (now is not null) now.Nodes.CollectionChanged += OnChanged;
        Draw();
    }

    private void OnChanged(object? sender, NotifyCollectionChangedEventArgs e) => Draw();

    private void Draw()
    {
        Children.Clear();
        var g = Graph;
        if (g is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        var size = Math.Min(ActualWidth, ActualHeight);
        var ox = (ActualWidth - size) / 2;
        var oy = (ActualHeight - size) / 2;
        var at = g.Nodes.ToDictionary(n => n.Id, n => (X: ox + n.X * size, Y: oy + n.Y * size));
        var stroke = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
        foreach (var e in g.Edges)
        {
            if (!at.TryGetValue(e.From, out var a) || !at.TryGetValue(e.To, out var b)) continue;
            Children.Add(new Line { X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y, Stroke = stroke, StrokeThickness = 1 });
        }
        foreach (var n in g.Nodes)
        {
            var (x, y) = at[n.Id];
            var dot = new Button
            {
                Width = 16,
                Height = 16,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Palette[Math.Max(0, n.ColourIndex) % Palette.Length]),
                Command = g.OpenCommand,
                CommandParameter = n,
            };
            ToolTipService.SetToolTip(dot, n.Tag is null ? n.Title : $"{n.Title} · {n.Tag}");
            SetLeft(dot, x - 8);
            SetTop(dot, y - 8);
            Children.Add(dot);
        }
    }
}
