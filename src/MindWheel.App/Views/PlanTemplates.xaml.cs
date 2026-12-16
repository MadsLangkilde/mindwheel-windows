using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Knowledge;
using MindWheel.ViewModels.Plan;

namespace MindWheel.App.Views;

/// <summary>Plan's page templates. Handlers here only pass clicks on to the page's view model.</summary>
public sealed partial class PlanTemplates : ResourceDictionary
{
    public PlanTemplates() => InitializeComponent();

    public static double Dim(bool notRelevant) => notRelevant ? 0.5 : 1;
    public static bool IsNull(object? o) => o is null;
    public static Visibility Is(FactsView view, string name) => view.ToString() == name ? Visibility.Visible : Visibility.Collapsed;

    public static string When(string date, string start, string end, string status)
    {
        var time = string.Join("–", new[] { CalendarEvent.Clock(start), CalendarEvent.Clock(end) }.Where(s => s.Length > 0));
        return string.Join(" · ", new[] { date, time, status }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public static IReadOnlyList<string> TaskKinds { get; } = ["task", "pbi", "bug", "feature"];
    public static string TaskCaption(int id, string kind) => $"#{id} · {kind}";
    public static Visibility NoneLoaded(int count, bool loading) => count == 0 && !loading ? Visibility.Visible : Visibility.Collapsed;

    private void OnCommand(object sender, RoutedEventArgs e) => PageCommands.Run(sender);

    /// <summary>A suggestion's note box: the note goes to the page that adds it.</summary>
    private void OnSuggestionNote(object sender, TextChangedEventArgs e) => SuggestionNoteBox.Changed(sender);

    private void OnMeetingsView(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string view } && PageCommands.Page is MeetingsViewModel page) page.ShowsNotes = view == "notes";
    }

    /// <summary>A day tapped in the meeting notes' calendar: a day, then another for a period.</summary>
    private void OnMeetingDay(CalendarView sender, CalendarViewSelectedDatesChangedEventArgs args)
    {
        if (args.AddedDates.Count == 0 || sender.DataContext is not MeetingNotesViewModel notes) return;
        var day = DateOnly.FromDateTime(args.AddedDates[0].Date);
        sender.SelectedDates.Clear();
        notes.PickDayCommand.Execute(day);
    }

    private void OnArchitectureTab(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tab } && PageCommands.Page is ArchitectureViewModel page && Enum.TryParse<ArchitectureTab>(tab, out var t)) page.Tab = t;
    }

    /// <summary>A local task's state menu: its kind's states.</summary>
    private void OnTaskStateMenuOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not LocalTask task || PageCommands.Page is not BacklogViewModel page) return;
        menu.Items.Clear();
        foreach (var state in task.States)
        {
            var item = new MenuFlyoutItem { Text = state };
            item.Click += (_, _) => page.SetTaskStateCommand.Execute((task, state));
            menu.Items.Add(item);
        }
    }
    private void OnBack(object sender, RoutedEventArgs e) => PageCommands.Set("Selected", null);

    private void OnSearch(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        _ = (sender.DataContext as MindWheel.ViewModels.Infrastructure.PageViewModel ?? PageCommands.Page)?.LoadAsync();

    private void OnFactsViewChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (PageCommands.Page is FactsViewModel facts && sender.SelectedItem?.Tag is string tag && Enum.TryParse<FactsView>(tag, out var view)) facts.View = view;
    }

    /// <summary>An entry's "…" menu: the section's commands that apply to it.</summary>
    private void OnEntryMenuOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not EntryRow row || PageCommands.Page is not EntryListViewModel page) return;
        menu.Items.Clear();
        foreach (var command in row.Commands)
        {
            var item = new MenuFlyoutItem { Text = command.Title };
            item.Click += (_, _) => _ = page.RunAsync(row, command);
            menu.Items.Add(item);
        }
    }

    /// <summary>The open entry's "More" menu: ask, share, make private, delete.</summary>
    private void OnCommonMenuOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not EntryDetailViewModel detail) return;
        menu.Items.Clear();
        foreach (var command in SectionCommands.Common)
        {
            var item = new MenuFlyoutItem { Text = command.Title };
            item.Click += (_, _) => detail.RunCommonCommand.Execute(command);
            menu.Items.Add(item);
        }
    }
}
