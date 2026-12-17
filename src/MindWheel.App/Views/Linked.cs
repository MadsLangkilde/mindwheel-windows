using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using MindWheel.Client.Structure;

namespace MindWheel.App.Views;

/// <summary>A TextBlock's text with every web address in it a link to click (<see cref="TextLinks"/>), and Markdown's emphasis and code (<see cref="MarkdownText"/>).</summary>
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
                link.Inlines.Add(Styled(piece));
                block.Inlines.Add(link);
            }
            else block.Inlines.Add(Styled(piece));
        }
    }

    /// <summary>A run in the piece's look: bold, italic, or fixed-width for code (<see cref="MarkdownText"/>).</summary>
    private static Run Styled(TextPiece piece)
    {
        var run = new Run { Text = piece.Text };
        if (piece.Bold) run.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        if (piece.Italic) run.FontStyle = Windows.UI.Text.FontStyle.Italic;
        if (piece.Code) run.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas");
        return run;
    }
}
