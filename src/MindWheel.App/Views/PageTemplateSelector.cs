using System.Reflection;
using System.Windows.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.App.Views;

/// <summary>Picks a page's template by its view model's type: <c>Page.&lt;TypeName&gt;</c> in the merged dictionaries.</summary>
public sealed partial class PageTemplateSelector : DataTemplateSelector
{
    protected override DataTemplate? SelectTemplateCore(object item) => Find(item);
    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => Find(item);

    private static DataTemplate? Find(object? item)
    {
        if (item is null) return null;
        for (var t = item.GetType(); t is not null && t != typeof(object); t = t.BaseType)
        {
            if (Application.Current.Resources.TryGetValue("Page." + t.Name, out var template) && template is DataTemplate dt) return dt;
        }
        return Application.Current.Resources["Page.Fallback"] as DataTemplate;
    }
}

/// <summary>
/// Buttons inside list items run their page's commands: <c>Tag="Approve"</c> runs the page view model's
/// <c>ApproveCommand</c> with the item as the parameter. Keeps item templates free of bindings that reach outside them.
/// </summary>
public static class PageCommands
{
    public static PageViewModel? Page => App.Shell?.Page;

    public static void Run(object sender)
    {
        if (sender is not FrameworkElement { Tag: string name } element) return;
        var target = FindOwner(element, name);
        if (target is null) return;
        var command = target.GetType().GetProperty(name + "Command", BindingFlags.Public | BindingFlags.Instance)?.GetValue(target) as ICommand;
        var parameter = element.DataContext;
        if (command?.CanExecute(parameter) == true) command.Execute(parameter);
    }

    /// <summary>The page, or a part of it (the quiz, the graph, the open chat) that has the command.</summary>
    private static object? FindOwner(FrameworkElement element, string name)
    {
        for (DependencyObject? d = element; d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { DataContext: { } dc } && dc is not string && HasCommand(dc, name) && !ReferenceEquals(dc, element.DataContext)) return dc;
        }
        var page = Page;
        return page is not null && HasCommand(page, name) ? page : null;
    }

    private static bool HasCommand(object o, string name) => o.GetType().GetProperty(name + "Command") is not null;

    /// <summary>Runs the page's <c>&lt;name&gt;Command</c> with a parameter (for menu items outside the item's tree).</summary>
    public static void RunOnPage(string name, object? parameter)
    {
        var page = Page;
        if (page?.GetType().GetProperty(name + "Command", BindingFlags.Public | BindingFlags.Instance)?.GetValue(page) is ICommand command && command.CanExecute(parameter))
            command.Execute(parameter);
    }

    /// <summary>Sets a property of the page (such as <c>Selected</c> to null for a Back button).</summary>
    public static void Set(string property, object? value)
    {
        var page = Page;
        page?.GetType().GetProperty(property)?.SetValue(page, value);
    }
}
