using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using MindWheel.Client.Structure;

namespace MindWheel.App.Views;

/// <summary>A TextBlock's text with every web address in it a link to click (<see cref="TextLinks"/>).</summary>
public static class Linked
{
    public static readonly DependencyProperty PiecesProperty =
        DependencyProperty.RegisterAttached("Pieces", typeof(IReadOnlyList<TextPiece>), typeof(Linked), new PropertyMetadata(null, OnPiecesChanged));

    public static IReadOnlyList<TextPiece>? GetPieces(DependencyObject d) => (IReadOnlyList<TextPiece>?)d.GetValue(PiecesProperty);
    public static void SetPieces(DependencyObject d, IReadOnlyList<TextPiece>? value) => d.SetValue(PiecesProperty, value);

    private static void OnPiecesChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        block.Inlines.Clear();
        foreach (var piece in (IReadOnlyList<TextPiece>?)e.NewValue ?? [])
        {
            if (piece.Link is { } uri)
            {
                var link = new Hyperlink { NavigateUri = uri };
                link.Inlines.Add(new Run { Text = piece.Text });
                block.Inlines.Add(link);
            }
            else block.Inlines.Add(new Run { Text = piece.Text });
        }
    }
}
