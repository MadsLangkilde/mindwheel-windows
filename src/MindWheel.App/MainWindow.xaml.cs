using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using MindWheel.Client.Structure;
using MindWheel.App.Views;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Settings;
using MindWheel.ViewModels.Shell;

namespace MindWheel.App;

/// <summary>
/// The window. The sidebar, switcher and bars follow <see cref="ShellViewModel"/>; the page area shows its
/// <see cref="ShellViewModel.Page"/> through the page templates.
/// </summary>
public sealed partial class MainWindow : Window
{
    private ShellViewModel? _shell;
    private bool _syncing;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "MindWheel.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 840));
    }

    public void Attach(ShellViewModel shell)
    {
        _shell = shell;
        shell.PropertyChanged += OnShellChanged;
        shell.Sidebar.CollectionChanged += OnSidebarChanged;
        shell.Notices.PropertyChanged += (_, _) => ShowNotice();
        shell.Usage.PropertyChanged += (_, _) => ShowUsage();
        shell.PreviewRequested += (delivery, path, title) => WebWindows.OpenPreview(shell.Services.Api, delivery, path, title);
        shell.DiagramRequested += (source, title) => WebWindows.OpenDiagram(source, title, IsDark);
        shell.CaptureRequested += (session, url) => WebWindows.OpenCapture(shell.Services.Api, session, url);
        BuildSidebar();
        ShowConnection();
        ShowNotice();
        ShowMode();
        ShowUsage();
        ShowWaiting();
        ShowInstance();
        ScopeTitle.Text = shell.ScopeTitle;
    }

    /// <summary>The update check's offer, in the layout under the toolbar.</summary>
    public void Attach(UpdateCheckViewModel updates)
    {
        _updates = updates;
        updates.PropertyChanged += (_, _) => ShowUpdate();
        ShowUpdate();
    }

    private UpdateCheckViewModel? _updates;
    private bool IsDark => Root.ActualTheme == ElementTheme.Dark;

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_shell is null) return;
        switch (e.PropertyName)
        {
            case nameof(ShellViewModel.Page):
                PageHost.Content = _shell.Page;
                break;
            case nameof(ShellViewModel.ConnectionText) or nameof(ShellViewModel.IsConnected) or nameof(ShellViewModel.CanRetry):
                ShowConnection();
                break;
            case nameof(ShellViewModel.Mode):
                ShowMode();
                break;
            case nameof(ShellViewModel.ScopeTitle) or nameof(ShellViewModel.CurrentScope):
                ScopeTitle.Text = _shell.ScopeTitle;
                break;
            case nameof(ShellViewModel.SelectedSection):
                SelectNavItem();
                break;
            case nameof(ShellViewModel.NeedsYouTotal) or nameof(ShellViewModel.ProposedFacts):
                ShowWaiting();
                break;
            case nameof(ShellViewModel.InstanceName):
                ShowInstance();
                break;
            case nameof(ShellViewModel.PlanNeedsYou) or nameof(ShellViewModel.BuildNeedsYou):
                PlanItem.Text = _shell.PlanNeedsYou > 0 ? $"Plan · {_shell.PlanNeedsYou}" : "Plan";
                BuildItem.Text = _shell.BuildNeedsYou > 0 ? $"Build · {_shell.BuildNeedsYou}" : "Build";
                break;
        }
    }

    private void ShowConnection()
    {
        if (_shell is null) return;
        ConnectionBar.IsOpen = !_shell.IsConnected && _shell.ConnectionText is not null;
        ConnectionBar.Title = _shell.ConnectionText ?? "";
        ConnectionBar.Message = _shell.ConnectionTips ?? "";
        RetryButton.Visibility = _shell.CanRetry ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowNotice()
    {
        if (_shell is null) return;
        var n = _shell.Notices;
        NoticeBar.IsOpen = n.IsVisible;
        NoticeBar.Message = n.Text ?? "";
        NoticeBar.Severity = n.Kind switch
        {
            NoticeKind.Problem => InfoBarSeverity.Error,
            NoticeKind.Success => InfoBarSeverity.Success,
            _ => InfoBarSeverity.Informational,
        };
        NoticeAction.Content = n.ActionTitle;
        NoticeAction.Visibility = n.ActionTitle is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowWaiting()
    {
        if (_shell is null) return;
        NeedsYouText.Text = _shell.NeedsYouTotal > 0 ? $"Waiting on You · {_shell.NeedsYouTotal}" : "Waiting on You";
        ProposedFactsButton.Visibility = _shell.ProposedFacts > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProposedFactsText.Text = _shell.ProposedFacts == 1 ? "1 Fact to Approve" : $"{_shell.ProposedFacts} Facts to Approve";
    }

    private void ShowInstance()
    {
        if (_shell is null) return;
        InstanceChip.Visibility = _shell.InstanceName is null ? Visibility.Collapsed : Visibility.Visible;
        InstanceTitle.Text = _shell.InstanceName ?? "";
    }

    /// <summary>The usage button, its popup, and the limit bar that every screen shows while a limit holds.</summary>
    private void ShowUsage()
    {
        if (_shell is null) return;
        var u = _shell.Usage;
        UsageLabel.Text = u.ButtonLabel;
        ToolTipService.SetToolTip(UsageButton, u.Tooltip);
        LimitBar.IsOpen = u.ShowsBanner;
        LimitBar.Message = u.Banner ?? "";
        UsagePanel.Children.Clear();
        UsagePanel.Children.Add(new TextBlock { Text = u.Title, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextWrapping = TextWrapping.Wrap });
        foreach (var w in u.Windows)
        {
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(new TextBlock { Text = $"{w.Title} · {w.Percent}", TextWrapping = TextWrapping.Wrap });
            row.Children.Add(new ProgressBar { Value = w.Value, Maximum = 100, ShowError = w.Warning });
            if (w.Resets.Length > 0) row.Children.Add(new TextBlock { Text = w.Resets, Style = (Style)Application.Current.Resources["Secondary"] });
            UsagePanel.Children.Add(row);
        }
        UsagePanel.Children.Add(new TextBlock { Text = u.Footer, Style = (Style)Application.Current.Resources["Secondary"] });
    }

    private void ShowUpdate()
    {
        if (_updates is null) return;
        UpdateBar.IsOpen = _updates.IsShown;
        UpdateBar.Title = _updates.BarTitle;
        UpdateBar.Message = _updates.BarMessage;
        UpdateBar.Severity = _updates.HasFailure ? InfoBarSeverity.Error : InfoBarSeverity.Informational;
        UpdateProgressBar.Visibility = _updates.IsUpdating ? Visibility.Visible : Visibility.Collapsed;
        UpdateProgressBar.IsIndeterminate = _updates.ProgressIndeterminate;
        UpdateProgressBar.Value = _updates.ProgressPercent;
        UpdateOfferButtons.Visibility = _updates.ShowsOfferButtons ? Visibility.Visible : Visibility.Collapsed;
        UpdateInstall.Visibility = _updates.CanUpdateInPlace ? Visibility.Visible : Visibility.Collapsed;
        UpdateDownload.Style = _updates.CanUpdateInPlace ? null : (Style)Application.Current.Resources["AccentButtonStyle"];
        UpdateFailedButtons.Visibility = _updates.HasFailure ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowMode()
    {
        if (_shell is null) return;
        _syncing = true;
        ModeBar.SelectedItem = _shell.Mode == Mode.Plan ? PlanItem : BuildItem;
        _syncing = false;
    }

    private void OnSidebarChanged(object? sender, NotifyCollectionChangedEventArgs e) => BuildSidebar();

    private void BuildSidebar()
    {
        if (_shell is null) return;
        Nav.MenuItems.Clear();
        foreach (var item in _shell.Sidebar)
        {
            if (item.IsHeader)
            {
                Nav.MenuItems.Add(new NavigationViewItemHeader { Content = item.Title });
                continue;
            }
            var nav = new NavigationViewItem
            {
                Content = item.Title,
                Tag = item.Id,
                Icon = new FontIcon { Glyph = item.Glyph },
            };
            if (item.NeedsYou > 0) nav.InfoBadge = new InfoBadge { Value = item.NeedsYou, Style = (Style)Application.Current.Resources["Badge"] };
            else if (item.Count is > 0) ToolTipService.SetToolTip(nav, $"{item.Title} · {item.CountText}");
            Nav.MenuItems.Add(nav);
        }
        SelectNavItem();
    }

    private void SelectNavItem()
    {
        if (_shell is null) return;
        _syncing = true;
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => (string)i.Tag == _shell.SelectedSection);
        _syncing = false;
    }

    private void OnNavInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (_syncing || _shell is null) return;
        if (args.InvokedItemContainer?.Tag is string id) _shell.Navigate(id);
    }

    private void OnModeChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncing || _shell is null || sender.SelectedItem is null) return;
        var mode = (string)sender.SelectedItem.Tag == "build" ? Mode.Build : Mode.Plan;
        _ = _shell.SwitchModeCommand.ExecuteAsync(mode);
    }

    /// <summary>The project picker: per project its scopes, then New Project…, New Scope…, its settings, Edit Projects.</summary>
    private void OnScopeMenuOpening(object? sender, object e)
    {
        if (_shell is null) return;
        ScopeMenu.Items.Clear();
        foreach (var entry in _shell.ScopeMenu)
        {
            MenuFlyoutItemBase item = entry.Kind switch
            {
                ScopeMenuKind.Separator => new MenuFlyoutSeparator(),
                ScopeMenuKind.Header => new MenuFlyoutItem { Text = entry.Title, IsEnabled = false },
                ScopeMenuKind.Scope => new ToggleMenuFlyoutItem { Text = entry.Title, IsChecked = _shell.CurrentScope?.Id == entry.Scope },
                _ => new MenuFlyoutItem { Text = entry.Title },
            };
            if (item is MenuFlyoutItem clickable && entry.Kind is ScopeMenuKind.Scope or ScopeMenuKind.Command)
                clickable.Click += (_, _) => _ = _shell.PickScopeMenuCommand.ExecuteAsync(entry);
            ScopeMenu.Items.Add(item);
        }
        if (ScopeMenu.Items.Count == 0)
        {
            var edit = new MenuFlyoutItem { Text = "Edit Projects and Scopes…" };
            edit.Click += (_, _) => _shell.OpenProjectsEditor(null);
            ScopeMenu.Items.Add(edit);
        }
    }

    private void OnNeedsYou(object sender, RoutedEventArgs e) => _shell?.OpenNeedsYouCommand.Execute(null);
    private void OnProposedFacts(object sender, RoutedEventArgs e) => _shell?.OpenProposedFactsCommand.Execute(null);
    private void OnUpdateInstall(object sender, RoutedEventArgs e) => _updates?.UpdateAndRestartCommand.Execute(null);
    private void OnUpdateTryAgain(object sender, RoutedEventArgs e) => _updates?.TryAgainCommand.Execute(null);
    private void OnUpdateDownload(object sender, RoutedEventArgs e) => _updates?.DownloadCommand.Execute(null);
    private void OnUpdateSkip(object sender, RoutedEventArgs e) => _updates?.SkipCommand.Execute(null);
    private void OnUpdateLater(object sender, RoutedEventArgs e) => _updates?.LaterCommand.Execute(null);

    private void OnVoice(object sender, RoutedEventArgs e) => _shell?.OpenVoiceCommand.Execute(null);
    private void OnAssistant(object sender, RoutedEventArgs e) => _shell?.OpenAssistantCommand.Execute(null);
    private void OnActions(object sender, RoutedEventArgs e) => _shell?.OpenActionsCommand.Execute(null);
    private void OnSettings(object sender, RoutedEventArgs e) => _shell?.OpenSettingsCommand.Execute(null);
    private void OnRetry(object sender, RoutedEventArgs e) => _shell?.RetryCommand.Execute(null);
    private void OnNoticeClosed(InfoBar sender, object args) => _shell?.Notices.DismissCommand.Execute(null);
    private void OnNoticeAction(object sender, RoutedEventArgs e) => _shell?.Notices.RunActionCommand.Execute(null);
}
