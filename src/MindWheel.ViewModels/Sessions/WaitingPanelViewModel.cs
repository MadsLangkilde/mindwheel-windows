using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Layout;

namespace MindWheel.ViewModels.Sessions;

/// <summary>
/// What waits on the user, answerable inside a Build session: in the overview session every Build session that needs
/// you, factory questions, Plan sessions that wait and sessions whose pull request is done; in a lead the sessions
/// under it. Answering here is the same as answering in the session itself. It runs the whole width above the input by
/// default, or across the top, or down the right side; its grip drags it to another dock, its menu puts it back, and
/// the line beside it resizes it. Place and sizes are remembered per role (overview or lead).
/// </summary>
public sealed partial class WaitingPanelViewModel : PageViewModel
{
    private readonly string _key;

    public WaitingPanelViewModel(AppServices services, SessionInfo host) : base(services, "Waiting on You")
    {
        Host = host;
        IsLead = host.Role == "lead";
        _key = PanelDocks.Key(IsLead ? "waitingPanel.lead" : "waitingPanel.overseer");
        _dock = PanelDocks.Parse(services.Layout.Get(_key));
        _shownDock = _dock;
        _height = services.Layout.Number(_key + ".height", DockedPanelMath.StandardHeight);
        _width = services.Layout.Number(_key + ".width", DockedPanelMath.StandardWidth);
        ReloadOn("index.changed", "factory.changed");
        On("desktop.needsYou", ev => { _ = LoadAsync(); });
        On("session.changed", e =>
        {
            var id = e.Data.Text("id");
            if (id == Host.Id) return;
            if (e.Data.Str("state") is "waiting" or "blocked" || Cards.Any(c => c.Session.Id == id) || Done.Any(d => d.Session.Id == id)) _ = LoadAsync();
        });
    }

    /// <summary>Whether a session shows the panel: the overview session and leads, in Build.</summary>
    public static bool Shows(string? role, string? space) => space == "build" && role is "overseer" or "lead";

    public SessionInfo Host { get; }
    public bool IsLead { get; }
    public string Heading => IsLead ? "Sessions under this lead wait on you" : "Waiting on you";
    public const string GripTooltip = "Drag to move this panel: to the top, the bottom or the right side";

    public ObservableCollection<NeedsYouCardViewModel> Cards { get; } = [];
    public ObservableCollection<DoneCardViewModel> Done { get; } = [];
    public ObservableCollection<FactoryQuestionsRow> Factories { get; } = [];
    public ObservableCollection<SessionInfo> Plan { get; } = [];

    [ObservableProperty, NotifyPropertyChangedFor(nameof(Chevron))] private bool _isOpen = true;
    [ObservableProperty] private PanelDock _dock;
    /// <summary>Where it shows now, set by the layout: the right side falls back to the bottom in a narrow view.</summary>
    [ObservableProperty] private PanelDock _shownDock;
    /// <summary>The most height it takes at the top or bottom (it shrinks to its content below that).</summary>
    [ObservableProperty] private double _height;
    /// <summary>Its width on the right side.</summary>
    [ObservableProperty] private double _width;

    public int Total => Cards.Count + Factories.Sum(f => f.Count) + Plan.Count;
    public bool HasTotal => Total > 0;
    public string TotalText => Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool HasDone => Done.Count > 0;
    public string DoneText => $"{Done.Count} done";
    public bool IsShown => Total + Done.Count > 0;
    public override bool IsEmpty => !IsShown;
    public override string EmptyText => "Nothing waits for you.";
    public string Chevron => IsOpen ? "" : "";

    public bool HasPlan => Plan.Count > 0;
    public string PlanText => Plan.Count == 1 ? "1 session in Plan needs you" : $"{Plan.Count} sessions in Plan need you";
    public string PlanTitles => string.Join(", ", Plan.Select(s => $"“{s.Title}”"));

    public bool AtTop => ShownDock == PanelDock.Top;
    public bool AtBottom => ShownDock == PanelDock.Bottom;
    public bool AtSide => ShownDock == PanelDock.Trailing;
    public bool ChoicesInRow => PanelDocks.IsWide(ShownDock);

    /// <summary>Sessions it shows: for the overview every Build session that needs you, for a lead the sessions under it.</summary>
    public static IReadOnlyList<SessionInfo> WaitingFor(SessionInfo host, IEnumerable<SessionInfo> all) =>
        all.Where(s => s.Id != host.Id && s.NeedsYou && !s.IsLink && (host.Role == "lead" ? s.Lead == host.Id : s.Space == "build"))
            .OrderByDescending(s => s.Updated).ToList();

    protected override async Task LoadCoreAsync()
    {
        var all = await Api.SessionsAsync(null);
        var cards = WaitingFor(Host, all).Select(s => new NeedsYouCardViewModel(Services, s, LoadAsync) { ChoicesInRow = ChoicesInRow }).ToList();
        Replace(Cards, cards);
        if (IsLead)
        {
            Replace(Done, []);
            Replace(Plan, []);
            Replace(Factories, []);
        }
        else
        {
            Replace(Done, all.Where(s => s.Id != Host.Id && s.Space == "build" && s.PrOutcome is { Asks: true })
                .OrderByDescending(s => s.Updated).Select(s => new DoneCardViewModel(Services, s, s.PrOutcome!, LoadAsync)));
            Replace(Plan, all.Where(s => s.Space != "build" && s.NeedsYou && !s.IsLink).OrderByDescending(s => s.Updated));
            try
            {
                var factories = await Api.FactoriesAsync(null);
                Replace(Factories, factories.Where(f => f.Questions.Count > 0).Select(f => new FactoryQuestionsRow(f.Id, f.Name, f.Questions.Count)));
            }
            catch (Exception)
            {
                Replace(Factories, []);
            }
        }
        Counted();
        await Task.WhenAll(cards.Select(c => c.LoadAsync()));
        var empty = Cards.Where(c => !c.HasSomethingToAnswer).ToList();
        foreach (var c in empty) Cards.Remove(c);
        if (empty.Count > 0) Counted();
    }

    private void Counted()
    {
        foreach (var n in new[] { nameof(Total), nameof(HasTotal), nameof(TotalText), nameof(HasDone), nameof(DoneText), nameof(IsShown), nameof(HasPlan), nameof(PlanText), nameof(PlanTitles) })
            OnPropertyChanged(n);
    }

    partial void OnDockChanged(PanelDock value)
    {
        Services.Layout.Set(_key, PanelDocks.Name(value));
        ShownDock = value;
    }

    partial void OnShownDockChanged(PanelDock value)
    {
        foreach (var n in new[] { nameof(AtTop), nameof(AtBottom), nameof(AtSide), nameof(ChoicesInRow) }) OnPropertyChanged(n);
        foreach (var c in Cards) c.ChoicesInRow = ChoicesInRow;
    }

    partial void OnHeightChanged(double value) => Services.Layout.SetNumber(_key + ".height", value);
    partial void OnWidthChanged(double value) => Services.Layout.SetNumber(_key + ".width", value);

    /// <summary>The grip let go at (<paramref name="x"/>, <paramref name="y"/>) in a session view of the given size.</summary>
    public void Drop(double x, double y, double width, double height) => Dock = PanelDocks.Drop(x, y, width, height);

    [RelayCommand] private void Toggle() => IsOpen = !IsOpen;

    [RelayCommand]
    private void Move(string dock)
    {
        Dock = PanelDocks.Parse(dock);
        OnShownDockChanged(ShownDock);
    }

    [RelayCommand] private void MoveToDefault() => Move(PanelDocks.Name(PanelDocks.Standard));

    [RelayCommand] private void OpenFactory(FactoryQuestionsRow row) => Services.Navigator.OpenSection("factories");

    [RelayCommand]
    private void OpenPlan()
    {
        if (Plan.FirstOrDefault() is { } s) Services.Navigator.OpenSession(s.Id);
    }
}
