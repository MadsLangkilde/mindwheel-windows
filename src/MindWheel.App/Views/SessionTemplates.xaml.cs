using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Sessions;
using Windows.ApplicationModel.DataTransfer;

namespace MindWheel.App.Views;

/// <summary>Sessions, chat, panes, Waiting on you, assistant and voice templates.</summary>
public sealed partial class SessionTemplates : ResourceDictionary
{
    public SessionTemplates() => InitializeComponent();

    public static bool HasChat(object? chat) => chat is not null;
    public static double PendingOpacity(bool pending) => pending ? 0.6 : 1;
    public static Thickness Indent(int indent) => new(indent * 24, 0, 0, 0);

    public static HorizontalAlignment Side(string role) => role == "user" ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public static HorizontalAlignment SideOf(bool isUser) => isUser ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    public static Visibility IsBubble(bool message, bool limit, bool error) => message || limit || error ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Both(bool a, bool b) => a && b ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>"Claude · 14:05", "↪ Overview · 09:12".</summary>
    public static string Heading(string role, string glyph, string? time)
    {
        var who = string.IsNullOrEmpty(glyph) ? (role == "Claude" ? App.Shell?.Services.Brain ?? role : role) : $"{glyph} {role}";
        return string.IsNullOrEmpty(time) ? who : $"{who} · {time}";
    }

    /// <summary>"acme · New fact · from a session" or "go · Changes “Old title”".</summary>
    public static string FactCaption(string scope, bool change, string? updates, string? by) => string.Join(" · ",
        new[] { scope, change ? $"Changes “{updates ?? "a fact"}”" : "New fact", by is { Length: > 0 } b ? "from " + b : "" }.Where(x => x.Length > 0));

    public static string StepLine(string tool, string summary) => summary.Length > 0 ? $"{tool} · {summary}" : tool;

    public static Style? OptionStyle(bool recommended) =>
        recommended && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var s) ? s as Style : null;

    public static Brush MatchBrush(bool match, bool current) =>
        current ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
        : match ? (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
        : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"];

    public static Brush PaneBrush(bool active, bool pulsing) =>
        pulsing ? (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
        : active ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"]
        : new SolidColorBrush(Colors.Transparent);

    /// <summary>A row of a session list: highlighted while it is the one picked (a session, or one started outside MindWheel).</summary>
    public static Brush RowBackground(string? selected, string key) =>
        selected == key ? (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"] : new SolidColorBrush(Colors.Transparent);

    /// <summary>The Build list's filter button: filled in the accent colour while some place's sessions are hidden.</summary>
    public static Brush FilterBackground(bool filtering) =>
        filtering ? (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"] : new SolidColorBrush(Colors.Transparent);

    public static Brush FilterForeground(bool filtering) =>
        (Brush)Application.Current.Resources[filtering ? "TextOnAccentFillColorPrimaryBrush" : "TextFillColorPrimaryBrush"];

    /// <summary>A background session's note: in the caution colour while it waits for the user in Claude Code.</summary>
    public static Brush BackgroundNoteBrush(bool blocked) =>
        (Brush)Application.Current.Resources[blocked ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush"];

    /// <summary>A progress dot or step mark: accent for steps done and the current one, grey for later ones.</summary>
    public static Brush ProgressBrush(bool accent) =>
        (Brush)Application.Current.Resources[accent ? "AccentFillColorDefaultBrush" : "ControlStrongFillColorDefaultBrush"];

    public static Brush ProgressTextBrush(bool current) =>
        (Brush)Application.Current.Resources[current ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush"];

    public static string RoleTitle(string role) => role switch
    {
        "user" => "You",
        "assistant" => App.Shell?.Services.Brain ?? "Claude",
        "error" => "Problem",
        "tool" => "Tool",
        _ => "",
    };

    private void OnCommand(object sender, RoutedEventArgs e) => PageCommands.Run(sender);

    /// <summary>A session row's context menu: Open Beside, Open Below (flyout items sit outside the row's tree).</summary>
    private void OnRowMenu(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem { Tag: string name, CommandParameter: SessionRowItem row }) PageCommands.RunOnPage(name, row);
    }

    /// <summary>The message box takes the focus when its chat asks (after Cancel and Edit), the caret at the end.</summary>
    private void OnComposerLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: ChatViewModel chat } box) return;
        void Focus()
        {
            box.Focus(FocusState.Programmatic);
            box.SelectionStart = box.Text.Length;
        }
        chat.ComposerFocusRequested += Focus;
        box.Unloaded += (_, _) => chat.ComposerFocusRequested -= Focus;
    }

    /// <summary>A long paste goes in as its token at the cursor (<see cref="ChatViewModel.TakePaste"/>); a short one goes in as usual.</summary>
    private async void OnComposerPaste(object sender, TextControlPasteEventArgs e)
    {
        if (sender is not TextBox { DataContext: ChatViewModel chat } box || box.IsReadOnly) return;
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text)) return;
        e.Handled = true;
        string text;
        try
        {
            text = await content.GetTextAsync();
        }
        catch (Exception ex)
        {
            App.Shell?.Notices.Problem(ex);
            return;
        }
        text = chat.TakePaste(text) ?? text;
        var start = box.SelectionStart;
        var kept = box.Text.Length - box.SelectionLength;
        box.SelectedText = text;
        box.Select(start + box.Text.Length - kept, 0);
    }

    /// <summary>Backspace right after a paste's token, or Delete right before it, removes the token whole (and so the paste).</summary>
    private void OnComposerKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (sender is not TextBox box || box.SelectionLength > 0) return;
        var back = e.Key == Windows.System.VirtualKey.Back;
        if (!back && e.Key != Windows.System.VirtualKey.Delete) return;
        if (PastedText.TokenAt(box.Text, box.SelectionStart, back) is not { } token) return;
        e.Handled = true;
        box.Select(token.Start, token.Length);
        box.SelectedText = "";
    }

    /// <summary>An open paste's Copy: its text on the clipboard, and a word that it is.</summary>
    private void OnCopyPaste(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: MessagePartViewModel part }) return;
        var data = new DataPackage();
        data.SetText(part.Text);
        Clipboard.SetContent(data);
        App.Shell?.Notices.Show("Copied the pasted text.");
    }

    /// <summary>Esc anywhere in a session: closes the find bar first, else takes back the last message (Cancel and Edit).</summary>
    private void OnChatKeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && sender is FrameworkElement { DataContext: ChatViewModel chat } && chat.Escape()) e.Handled = true;
    }

    private void OnPaneTapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PaneItemViewModel pane } && pane.ActivateCommand.CanExecute(null)) pane.ActivateCommand.Execute(null);
    }

    /// <summary>Back from a chat: to the list beside it, or, opened on its own, to the screen it was opened from.</summary>
    private void OnBack(object sender, RoutedEventArgs e)
    {
        if (PageCommands.Page is ChatViewModel) App.Shell?.GoBack();
        else PageCommands.Set("Chat", null);
    }

    private void OnIncognitoToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch { DataContext: ChatViewModel chat } t && t.IsOn != chat.IsIncognito) chat.SetIncognitoCommand.Execute(t.IsOn);
    }

    private void OnSkillClick(object sender, ItemClickEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ChatViewModel chat } && e.ClickedItem is SkillInfo skill) chat.PickSkillCommand.Execute(skill);
    }

    /// <summary>Find: the current match scrolls into view.</summary>
    private void OnTranscriptLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ItemsRepeater { DataContext: ChatViewModel chat } repeater) return;
        void Follow(object? _, PropertyChangedEventArgs a)
        {
            if (a.PropertyName != nameof(ChatViewModel.CurrentMatchRow) || chat.CurrentMatchRow is not { } row) return;
            var index = chat.Rows.IndexOf(row);
            if (index >= 0) repeater.GetOrCreateElement(index).StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.3 });
        }
        chat.PropertyChanged += Follow;
        repeater.Unloaded += (_, _) => chat.PropertyChanged -= Follow;
        KeepAtEnd(repeater, chat.Rows, chat);
    }

    /// <summary>An outside session's conversation stays at its newest line as lines arrive, as a session's does.</summary>
    private void OnOutsideTranscriptLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is ItemsRepeater { DataContext: OutsideSessionViewModel outside } repeater) KeepAtEnd(repeater, outside.Rows, null);
    }

    /// Opens a conversation at its newest message and stays there as messages arrive, unless the user scrolled up
    /// (<see cref="ChatFollow"/>). The user's own message, or a turn it started, takes it to the end (<c>EndWanted</c>);
    /// a turn starting otherwise doesn't move it.
    private static void KeepAtEnd(ItemsRepeater repeater, System.Collections.ObjectModel.ObservableCollection<ChatRowViewModel> rows, ChatViewModel? chat)
    {
        DependencyObject? node = repeater;
        while (node is not null and not ScrollViewer) node = VisualTreeHelper.GetParent(node);
        if (node is not ScrollViewer scroll) return;
        var follow = new ChatFollow();
        void ToEnd() => repeater.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            scroll.UpdateLayout();
            scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
        });
        void Viewed(object? _, ScrollViewerViewChangedEventArgs e) => follow.Viewed(scroll.ScrollableHeight - scroll.VerticalOffset, e.IsIntermediate);
        void Changed(object? _, NotifyCollectionChangedEventArgs e)
        {
            if (follow.RowsChanged(rows.Count)) ToEnd();
        }
        void Wanted(object? _, EventArgs e)
        {
            if (follow.Wanted()) ToEnd();
        }
        scroll.ViewChanged += Viewed;
        rows.CollectionChanged += Changed;
        if (chat is not null) chat.EndWanted += Wanted;
        repeater.Unloaded += (_, _) =>
        {
            scroll.ViewChanged -= Viewed;
            rows.CollectionChanged -= Changed;
            if (chat is not null) chat.EndWanted -= Wanted;
        };
        if (follow.RowsChanged(rows.Count)) ToEnd();
    }

    private async void OnStrategyMenuOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not ChatViewModel chat) return;
        menu.Items.Clear();
        menu.Items.Add(new MenuFlyoutItem { Text = "Loading…", IsEnabled = false });
        try
        {
            await chat.LoadStrategiesCommand.ExecuteAsync(null);
        }
        catch (Exception ex)
        {
            App.Shell?.Notices.Problem(ex);
        }
        menu.Items.Clear();
        foreach (var s in chat.Strategies)
        {
            var item = new MenuFlyoutItem { Text = s.Title };
            item.Click += (_, _) => chat.SetStrategyCommand.Execute(s.Slug);
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// "Another Column or State…" on a work item's board question: under Columns the board's columns but the one it is
    /// in, under States the type's states but the current one and Removed.
    /// </summary>
    private void OnTrackerStatesOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not TrackerAskViewModel ask) return;
        menu.Items.Clear();
        void Heading(string title) => menu.Items.Add(new MenuFlyoutItem { Text = title, IsEnabled = false, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (ask.HasOtherColumns)
        {
            Heading("Columns");
            foreach (var c in ask.OtherColumns)
            {
                var item = new MenuFlyoutItem { Text = c.Label };
                item.Click += (_, _) => ask.MoveToColumnCommand.Execute(c.Name);
                menu.Items.Add(item);
            }
        }
        if (ask.HasOtherStates)
        {
            if (ask.HasOtherColumns)
            {
                menu.Items.Add(new MenuFlyoutSeparator());
                Heading("States");
            }
            foreach (var s in ask.OtherStates)
            {
                var item = new MenuFlyoutItem { Text = s };
                item.Click += (_, _) => ask.MoveToCommand.Execute(s);
                menu.Items.Add(item);
            }
        }
    }

    /// <summary>The session's Test menu: deliver its version of each target, fix its failed build, or open Test.</summary>
    private async void OnTestMenuOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not ChatViewModel chat) return;
        menu.Items.Clear();
        menu.Items.Add(new MenuFlyoutItem { Text = "Loading…", IsEnabled = false });
        await chat.LoadTestMenuCommand.ExecuteAsync(null);
        menu.Items.Clear();
        foreach (var t in chat.TestTargets)
        {
            var item = new MenuFlyoutItem { Text = chat.TestTargets.Count == 1 ? t.DeliverTitle : $"Deliver {t.Title}" };
            item.Click += (_, _) => chat.DeliverCommand.Execute(t);
            menu.Items.Add(item);
        }
        if (chat.FailedBuild is not null)
        {
            var fix = new MenuFlyoutItem { Text = "Fix the Failed Build" };
            fix.Click += (_, _) => chat.FixFailedBuildCommand.Execute(null);
            menu.Items.Add(fix);
        }
        if (menu.Items.Count > 0) menu.Items.Add(new MenuFlyoutSeparator());
        var open = new MenuFlyoutItem { Text = "Open Test…" };
        open.Click += (_, _) => chat.OpenTestCommand.Execute(null);
        menu.Items.Add(open);
    }
}
