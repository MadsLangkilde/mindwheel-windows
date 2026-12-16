using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MindWheel.ViewModels.Knowledge;

namespace MindWheel.App.Views;

/// <summary>A suggestion card's note box (its <c>Tag</c> is the suggestion's id) writes to the page that adds it.</summary>
public static class SuggestionNoteBox
{
    public static void Changed(object sender)
    {
        if (sender is not TextBox { Tag: string id } box) return;
        for (DependencyObject? d = box; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { DataContext: IHasSuggestionNotes page })
            {
                page.SuggestionNotes.Set(id, box.Text);
                return;
            }
        }
    }
}
