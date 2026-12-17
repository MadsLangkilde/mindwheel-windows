using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.Client.Config;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Editors;

namespace MindWheel.App.Views;

/// <summary>Build's page templates: overview, factories and their editor, strategies, testing.</summary>
public sealed partial class BuildTemplates : ResourceDictionary
{
    public BuildTemplates() => InitializeComponent();

    public static string Status(string status) => FactoriesViewModel.StatusTitle(status);
    public static Visibility CanOpen(bool forPhone, string? url) => !forPhone && !string.IsNullOrEmpty(url) ? Visibility.Visible : Visibility.Collapsed;
    public static bool Editing(Strategy? selected, bool isNew) => selected is not null || isNew;

    /// <summary>Which of Start, Pause, Resume and Stop a factory in this state offers.</summary>
    public static Visibility Shows(string status, string action) => (action, status) switch
    {
        ("start", not ("running" or "paused" or "windingDown")) => Visibility.Visible,
        ("pause", "running") => Visibility.Visible,
        ("resume", "paused") => Visibility.Visible,
        ("stop", "running" or "paused") => Visibility.Visible,
        _ => Visibility.Collapsed,
    };

    /// <summary>An Up next card's queue buttons, on engines that queue (<c>quickWork</c>).</summary>
    public static Visibility Queueing(bool isNext) => isNext && PageCommands.Page is FactoriesViewModel { CanQueue: true } ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility CanRequeueLane(string lane, int count) => count > 0 && lane is "working" or "needsYou" or "review" ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility AllGood(bool checkedTools, bool good) => checkedTools && good ? Visibility.Visible : Visibility.Collapsed;
    public static string Working(TestTarget target) => (PageCommands.Page as TestViewModel)?.WorkingText(target) ?? target.WorkingStep ?? "";

    /// <summary>A factory row's buttons run the page's command for its factory.</summary>
    private void OnFactory(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name, DataContext: FactoryRow row }) PageCommands.RunOnPage(name, row.Factory);
    }

    /// <summary>The Ask box of a factory row: one text on the page, the row's Ask sends it.</summary>
    private void OnAskTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box && PageCommands.Page is FactoriesViewModel page) page.AskText = box.Text;
    }

    /// <summary>Open and Send to Phone take the build itself.</summary>
    private void OnDelivery(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name, DataContext: DeliveryRow row }) PageCommands.RunOnPage(name, row.Delivery);
    }

    private void OnCommand(object sender, RoutedEventArgs e) => PageCommands.Run(sender);

    /// <summary>A board card's context menu runs the page's command for the card (flyout items sit outside the card's tree).</summary>
    private void OnCardMenu(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string name, CommandParameter: BoardCardViewModel card }) PageCommands.RunOnPage(name, card);
    }
    private void OnBack(object sender, RoutedEventArgs e) => PageCommands.Set("Selected", null);

    private void OnPickOption(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: string option } element || PageCommands.Page is not FactoriesViewModel page) return;
        var question = FindData<FactoryQuestionViewModel>(element);
        if (question is not null) _ = page.PickOptionCommand.ExecuteAsync((question, option));
    }

    private static FactoryEditorViewModel? Editor => PageCommands.Page as FactoryEditorViewModel;

    public static bool IsDelivery(string id) => Editor?.Delivery?.Id == id;

    private void OnDeliveryWay(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DeliveryWay way } && Editor is { } editor && editor.Delivery?.Id != way.Id) editor.Delivery = way;
    }

    private void OnRuleMatch(object sender, RoutedEventArgs e) => EditRule(sender, (r, t) => Editor?.ChangeRule(r, match: t));
    private void OnRuleValue(object sender, RoutedEventArgs e) => EditRule(sender, (r, t) => Editor?.ChangeRule(r, value: t));
    private void OnRuleStrategy(object sender, RoutedEventArgs e) => EditRule(sender, (r, t) => Editor?.ChangeRule(r, strategy: t));
    private void OnAskTitle(object sender, RoutedEventArgs e) => EditAsk(sender, (a, t) => Editor?.ChangeAsk(a, title: t));
    private void OnAskInstruction(object sender, RoutedEventArgs e) => EditAsk(sender, (a, t) => Editor?.ChangeAsk(a, instruction: t));

    private static void EditRule(object sender, Action<FactoryDraft.StrategyRule, string> change)
    {
        if (sender is TextBox { DataContext: FactoryDraft.StrategyRule rule } box) change(rule, box.Text);
    }

    private static void EditAsk(object sender, Action<FactoryDraft.CustomAsk, string> change)
    {
        if (sender is TextBox { DataContext: FactoryDraft.CustomAsk ask } box) change(ask, box.Text);
    }

    /// <summary>The nearest ancestor whose data is a <typeparamref name="T"/> (the card around a button in it).</summary>
    private static T? FindData<T>(DependencyObject start) where T : class
    {
        for (var d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(start); d is not null; d = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement { DataContext: T found }) return found;
        }
        return null;
    }
}
