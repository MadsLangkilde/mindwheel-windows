using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using MindWheel.Client.Actions;
using MindWheel.Client.Config;
using MindWheel.ViewModels.Actions;
using MindWheel.ViewModels.Editors;
using MindWheel.ViewModels.Settings;
using QRCoder;

namespace MindWheel.App.Views;

/// <summary>Projects editor, settings, onboarding and the action browser.</summary>
public sealed partial class SetupTemplates : ResourceDictionary
{
    public SetupTemplates() => InitializeComponent();

    public static IReadOnlyList<Choice> TrackerChoices => OnboardingViewModel.Trackers;

    public static Visibility At(OnboardingStep step, string name) => step.ToString() == name ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility IsNewDraft(ProjectDraft? draft) => draft?.IsNew == true ? Visibility.Visible : Visibility.Collapsed;
    public static string WideMark(bool wide) => wide ? " (whole project)" : "";
    public static string ScopeTitles(IReadOnlyList<ProjectScope> scopes) => string.Join(", ", scopes.Select(s => s.Title));
    public static int EngineIndex(string engine) => engine == "api" ? 1 : 0;

    public static IReadOnlyList<string> SkillLocations { get; } = ["user", "project"];
    public static IReadOnlyList<string> Transports { get; } = ["http", "sse", "stdio"];
    public static string SkillOrigin(string source, string? plugin) => plugin is { Length: > 0 } p ? $"From {p}" : source == "user" ? "Yours" : source == "project" ? "This project's" : source;
    public static string PluginCaption(string marketplace, string version, bool enabled) =>
        string.Join(" · ", new[] { marketplace, version, enabled ? "On" : "Off" }.Where(x => x.Length > 0));
    public static string ToggleTitle(bool enabled) => enabled ? "Turn Off" : "Turn On";
    public static string ServerCaption(string status, string origin) => $"{status} · {origin}";

    private void OnExtensionsTab(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tab } && PageCommands.Page is SkillsSettingsViewModel page && Enum.TryParse<ExtensionsTab>(tab, out var t)) page.Tab = t;
    }

    private void OnPluginSearch(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (PageCommands.Page is SkillsSettingsViewModel page) page.SearchPluginsCommand.Execute(null);
    }

    private void OnCheckUpdates(object sender, RoutedEventArgs e) => App.Updates?.CheckNowCommand.Execute(null);
    public static double ToDouble(int value) => value;
    public static string Mark(bool ok) => ok ? "Ready" : "Needs attention";
    public static string Connected(bool connected) => connected ? "Connected" : "Not connected";
    public static Visibility None(int count) => count == 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The phone pairing invite as a QR code (written to a temporary PNG the image loads).</summary>
    public static ImageSource? QrImage(string? url)
    {
        if (string.IsNullOrEmpty(url)) return null;
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);
        var path = Path.Combine(Path.GetTempPath(), "mindwheel-pairing.png");
        File.WriteAllBytes(path, png);
        return new BitmapImage(new Uri(path)) { CreateOptions = BitmapCreateOptions.IgnoreImageCache };
    }

    private void OnCommand(object sender, RoutedEventArgs e) => PageCommands.Run(sender);
    private void OnBack(object sender, RoutedEventArgs e) => PageCommands.Set("Selected", null);

    /// <summary>Work Item States' "Move to": the columns, then the states, each under its heading; the chosen one ticked.</summary>
    private void OnTrackerTargetsOpening(object sender, object e)
    {
        if (sender is not MenuFlyout menu || menu.Target?.DataContext is not TrackerRulesViewModel rules) return;
        menu.Items.Clear();
        bool? section = null;
        foreach (var t in rules.Targets)
        {
            if (section != t.IsColumn)
            {
                if (section is not null) menu.Items.Add(new MenuFlyoutSeparator());
                if (rules.HasColumns) menu.Items.Add(new MenuFlyoutItem { Text = t.IsColumn ? "Columns" : "States", IsEnabled = false, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
                section = t.IsColumn;
            }
            var item = new ToggleMenuFlyoutItem { Text = t.Title, IsChecked = t.Id == rules.EditTarget };
            item.Click += (_, _) => rules.PickTargetCommand.Execute(t);
            menu.Items.Add(item);
        }
    }
    private void OnOnboarding(object sender, RoutedEventArgs e) => App.Shell?.OpenOnboarding();

    private void OnPickAction(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ActionInfo action } && PageCommands.Page is ActionBrowserViewModel page) page.Selected = action;
    }

    private static ProjectsEditorViewModel? Projects => PageCommands.Page as ProjectsEditorViewModel;

    private void OnProjectTitle(object sender, RoutedEventArgs e) { if (sender is TextBox box) Projects?.Rename(box.Text); }
    private void OnProjectId(object sender, RoutedEventArgs e) { if (sender is TextBox box) Projects?.SetNewId(box.Text); }

    private void OnLocationName(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: ProjectLocation l } box) Projects?.RenameLocation(l.Path, box.Text);
    }

    private void OnPickScope(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ProjectScope s } && Projects is { } p) p.SelectedScopeKey = s.Key;
    }

    private void OnScopeTitle(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox box && Projects is { SelectedScopeKey: { } key } p) p.RenameScope(key, box.Text);
    }

    private void OnMakeWide(object sender, RoutedEventArgs e) { if (Projects?.SelectedScope is { } s) Projects.MakeWideCommand.Execute(s); }
    private void OnRemoveScope(object sender, RoutedEventArgs e) { if (Projects?.SelectedScope is { } s) Projects.RemoveScopeCommand.Execute(s); }
    private void OnMakeCurrent(object sender, RoutedEventArgs e) { if (Projects?.SelectedScope is { } s) Projects.MakeCurrentCommand.Execute(s); }

    private static SettingsViewModel? Settings => PageCommands.Page as SettingsViewModel;

    private void OnBrainChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedValue: string id } && Settings is { } s && id != s.Brain) s.SetBrainCommand.Execute(id);
    }

    private void OnModelChanged(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: AiTask task } box && box.Text != task.Model) Settings?.SetModelCommand.Execute((task.Id, box.Text.Trim()));
    }

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is RadioButtons r && Settings is { } s) s.VoiceEngine = r.SelectedIndex == 1 ? "api" : "keyless";
    }

    private void OnPhonePort(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (Settings is { } s && !double.IsNaN(args.NewValue)) s.Phones.Port = (int)args.NewValue;
    }

    private void OnCalendarMinutes(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (Settings is { } s && !double.IsNaN(args.NewValue)) s.CalendarMinutes = (int)args.NewValue;
    }
}
