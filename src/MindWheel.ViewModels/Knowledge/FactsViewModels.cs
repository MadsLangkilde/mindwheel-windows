using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Knowledge;

public enum FactsView { List, Graph, Quiz }

/// <summary>Facts: confirmed ones with the tag filter, proposed ones waiting for a yes or no, the graph and the quiz.</summary>
public sealed partial class FactsViewModel : EntryListViewModel
{
    public FactsViewModel(AppServices services) : base(services, "facts", "Facts")
    {
        Graph = new FactGraphViewModel(services);
        Quiz = new QuizViewModel(services);
    }

    public ObservableCollection<EntrySummary> Proposed { get; } = [];
    public FactGraphViewModel Graph { get; }
    public QuizViewModel Quiz { get; }

    [ObservableProperty] private FactsView _view = FactsView.List;

    public bool HasProposed => Proposed.Count > 0;

    protected override async Task LoadCoreAsync()
    {
        var proposed = Api.ProposedFactsAsync(Scope);
        await base.LoadCoreAsync();
        Replace(Proposed, await proposed);
        OnPropertyChanged(nameof(HasProposed));
        if (View == FactsView.Graph) await Graph.BuildAsync(Entries.Select(e => e.Entry).ToList());
    }

    partial void OnViewChanged(FactsView value)
    {
        if (value == FactsView.Graph) _ = Graph.BuildAsync(Entries.Select(e => e.Entry).ToList());
        if (value == FactsView.Quiz) Quiz.Tags = SelectedTags;
    }

    [RelayCommand] private Task ApproveAsync(EntrySummary fact) => RunActionAsync("fact.approve", Wire.Of(("id", fact.Id)));
    [RelayCommand] private Task DeclineAsync(EntrySummary fact) => RunActionAsync("fact.decline", Wire.Of(("id", fact.Id)));

    public override void Dispose()
    {
        Graph.Dispose();
        Quiz.Dispose();
        base.Dispose();
    }
}

public sealed record GraphNode(string Id, string Title, string? Tag, int ColourIndex, double X, double Y);
public sealed record GraphEdge(string From, string To);

/// <summary>Turns facts and their links into nodes and edges, and lays them out: one ring per tag, on a unit square.</summary>
public static class FactGraphBuilder
{
    public static (IReadOnlyList<GraphNode> Nodes, IReadOnlyList<GraphEdge> Edges) Build(IReadOnlyList<EntrySummary> facts, IReadOnlyDictionary<string, IReadOnlyList<string>> links)
    {
        var ids = facts.Select(f => f.Id).ToHashSet();
        var edges = links.SelectMany(kv => kv.Value.Where(ids.Contains).Where(to => to != kv.Key).Select(to => string.CompareOrdinal(kv.Key, to) < 0 ? new GraphEdge(kv.Key, to) : new GraphEdge(to, kv.Key)))
            .Where(e => ids.Contains(e.From)).Distinct().ToList();
        var tags = facts.Select(f => f.Tags.FirstOrDefault()).Distinct().ToList();
        var groups = facts.GroupBy(f => f.Tags.FirstOrDefault()).ToList();
        var nodes = new List<GraphNode>();
        for (var g = 0; g < groups.Count; g++)
        {
            var centreAngle = 2 * Math.PI * g / Math.Max(1, groups.Count);
            var (cx, cy) = groups.Count == 1 ? (0.5, 0.5) : (0.5 + 0.3 * Math.Cos(centreAngle), 0.5 + 0.3 * Math.Sin(centreAngle));
            var members = groups[g].ToList();
            var radius = members.Count == 1 ? 0 : Math.Min(0.18, 0.04 + 0.012 * members.Count);
            for (var i = 0; i < members.Count; i++)
            {
                var a = 2 * Math.PI * i / members.Count;
                var f = members[i];
                nodes.Add(new GraphNode(f.Id, f.Title, groups[g].Key, tags.IndexOf(groups[g].Key), cx + radius * Math.Cos(a), cy + radius * Math.Sin(a)));
            }
        }
        return (nodes, edges);
    }
}

/// <summary>
/// The fact graph. remote-api.md has no call for every link at once, so each fact's links come from
/// <c>fact.links</c>, for at most <see cref="MaxFacts"/> facts.
/// </summary>
public sealed partial class FactGraphViewModel(AppServices services) : PageViewModel(services, "Fact graph")
{
    public const int MaxFacts = 80;
    private IReadOnlyList<EntrySummary> _facts = [];

    public ObservableCollection<GraphNode> Nodes { get; } = [];
    public ObservableCollection<GraphEdge> Edges { get; } = [];

    [ObservableProperty] private GraphNode? _selected;
    [ObservableProperty] private bool _truncated;

    public override bool IsEmpty => Nodes.Count == 0;
    public override string EmptyText => "No facts to draw yet.";

    public Task BuildAsync(IReadOnlyList<EntrySummary> facts)
    {
        _facts = facts;
        return LoadAsync();
    }

    protected override async Task LoadCoreAsync()
    {
        var facts = _facts.Take(MaxFacts).ToList();
        Truncated = _facts.Count > MaxFacts;
        var links = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var f in facts)
        {
            var data = await Api.DataAsync("fact.links", Wire.Of(("id", f.Id)));
            links[f.Id] = EntrySummary.List(data).Select(e => e.Id).ToList();
        }
        var (nodes, edges) = FactGraphBuilder.Build(facts, links);
        Replace(Nodes, nodes);
        Replace(Edges, edges);
    }

    [RelayCommand] private void Open(GraphNode node) => Services.Navigator.OpenEntry(node.Id);
    [RelayCommand] private Task SuggestLinksAsync(GraphNode node) => RunActionAsync("fact.links.suggest", Wire.Of(("id", node.Id)), reload: false);

    [RelayCommand]
    private Task LinkAsync((string From, string To, bool Remove) l) =>
        RunActionAsync("fact.link", Wire.Of(("id", l.From), ("other", l.To), ("remove", l.Remove ? true : null)));
}

/// <summary>A quiz round: show the question, reveal the answer, say whether you knew it.</summary>
public sealed partial class QuizViewModel(AppServices services) : PageViewModel(services, "Quiz")
{
    private readonly List<bool> _results = [];

    public ObservableCollection<QuizQuestion> Questions { get; } = [];
    public IReadOnlyList<string> Tags { get; set; } = [];
    public IReadOnlyList<int> Counts { get; } = [5, 10, 20];

    [ObservableProperty] private int _count = 5;
    [ObservableProperty] private int _position;
    [ObservableProperty] private bool _revealed;
    [ObservableProperty] private bool _finished;

    public QuizQuestion? Current => Position < Questions.Count ? Questions[Position] : null;
    public int Right => _results.Count(r => r);
    public string Score => $"{Right} of {_results.Count} right";
    public string Progress => Questions.Count == 0 ? "" : $"Question {Math.Min(Position + 1, Questions.Count)} of {Questions.Count}";
    public override bool IsEmpty => Questions.Count == 0;
    public override string EmptyText => $"Start a round to practise your facts. {Services.Brain} writes the questions.";

    protected override async Task LoadCoreAsync()
    {
        var data = await Api.DataAsync("quiz.round", Wire.Of(("count", Count), ("scope", Scope)));
        Replace(Questions, data.Objects("questions").Select(QuizQuestion.Parse));
        _results.Clear();
        Position = 0;
        Revealed = false;
        Finished = false;
        Changed();
    }

    [RelayCommand]
    private Task StartRoundAsync(string count)
    {
        if (int.TryParse(count, out var n) && n > 0) Count = n;
        return LoadAsync();
    }

    [RelayCommand] private void Reveal() => Revealed = true;

    [RelayCommand]
    private async Task AnswerAsync(bool correct)
    {
        if (Current is not { } q) return;
        _results.Add(correct);
        await Try(() => Api.DataAsync("quiz.answer", Wire.Of(("fact", q.Fact), ("correct", correct))));
        Position++;
        Revealed = false;
        Finished = Position >= Questions.Count;
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(Score));
        OnPropertyChanged(nameof(Right));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(IsEmpty));
    }
}

/// <summary>Follow-ups: on me, waiting on others, or all (<c>followups.list</c>), plus new ones and duplicate checks.</summary>
public sealed partial class FollowupsViewModel(AppServices services) : EntryListViewModel(services, "followups", "Follow-ups")
{
    public IReadOnlyList<string> Filters { get; } = ["mine", "waiting", "all"];

    [ObservableProperty] private string _filter = "mine";
    [ObservableProperty] private string _newKind = "action";
    [ObservableProperty] private string _newOwner = "";
    [ObservableProperty] private string _newDue = "";

    partial void OnFilterChanged(string value) => _ = LoadAsync();

    protected override async Task<IReadOnlyList<EntrySummary>> FetchAsync()
    {
        var data = await Api.DataAsync("followups.list", Wire.Of(("filter", Filter), ("scope", Scope)));
        var list = EntrySummary.List(data);
        var q = Query.Trim();
        var tags = SelectedTags;
        return list.Where(e => (q.Length == 0 || e.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Summary.Contains(q, StringComparison.OrdinalIgnoreCase))
            && tags.All(t => e.Tags.Contains(t, StringComparer.OrdinalIgnoreCase))).ToList();
    }

    [RelayCommand]
    private async Task AddAsync()
    {
        var title = NewTitle.Trim();
        if (title.Length == 0) return;
        var outcome = await RunActionAsync("followup.create", Wire.Of(("title", title), ("kind", NewKind),
            ("owner", NewOwner.Trim().Length > 0 ? NewOwner.Trim() : null), ("due", NewDue.Trim().Length > 0 ? NewDue.Trim() : null), ("scope", Scope)));
        if (outcome?.Ok == true)
        {
            NewTitle = "";
            NewOwner = "";
            NewDue = "";
        }
    }

    [RelayCommand] private Task FindDuplicatesAsync() => RunActionAsync("followups.duplicates", Wire.Of(("scope", Scope)), reload: false);
    [RelayCommand] private Task CheckAnsweredAsync() => RunActionAsync("followups.check", Wire.Of(("scope", Scope)), reload: false);
}

/// <summary>
/// Facts to approve: every proposed fact in every scope (<c>facts.pending</c>), a place of its own beside "Waiting on
/// you". An engine before 2026-12-09 lists the current scope's with <c>facts.proposed</c>.
/// </summary>
public sealed partial class ProposedFactsViewModel : PageViewModel
{
    public ProposedFactsViewModel(AppServices services) : base(services, "Proposed Facts")
    {
        ReloadOn("index.changed");
    }

    public ObservableCollection<PendingFact> Facts { get; } = [];
    private bool _old;

    public override bool IsEmpty => Facts.Count == 0;
    public override string EmptyText => "No facts wait for your yes.";
    public string Summary => Facts.Count switch
    {
        0 => "",
        1 => "1 waiting. Approve the ones worth keeping.",
        var n => $"{n} waiting. Approve the ones worth keeping.",
    };

    protected override async Task LoadCoreAsync()
    {
        IReadOnlyList<PendingFact> facts;
        try
        {
            facts = await Api.FactsPendingAsync();
            _old = false;
        }
        catch (RemoteException e) when (e.IsUnknownMethod)
        {
            _old = true;
            facts = (await Api.ProposedFactsAsync(Scope)).Select(f => new PendingFact(f.Id, f.Title, f.Scope ?? Scope ?? "", "new", f.Summary ?? "", null, null, null, null, null)).ToList();
        }
        Replace(Facts, facts);
        OnPropertyChanged(nameof(Summary));
    }

    [RelayCommand] private Task ApproveAsync(PendingFact fact) => DecideAsync(fact, true);
    [RelayCommand] private Task DeclineAsync(PendingFact fact) => DecideAsync(fact, false);

    private async Task DecideAsync(PendingFact fact, bool approve)
    {
        try
        {
            string message;
            if (_old)
            {
                var o = await Api.RunAsync(approve ? "fact.approve" : "fact.decline", Wire.Of(("id", fact.Id)));
                message = o.Speech;
            }
            else
            {
                message = await Api.FactsDecideAsync(fact.Id, approve);
            }
            Facts.Remove(fact);
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(IsEmpty));
            if (message.Length > 0) Services.Notices.Show(message, NoticeKind.Success);
        }
        catch (Exception e)
        {
            Services.Notices.Problem(e);
        }
    }
}
