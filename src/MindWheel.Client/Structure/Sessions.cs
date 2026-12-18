using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Structure;

public sealed record SessionRow(SessionInfo Session, int Indent = 0);

public sealed record SessionGroup(string Id, string Title, IReadOnlyList<SessionRow> Rows)
{
    public int NeedsYou => Rows.Count(r => r.Session.NeedsYou);
}

public sealed record GroupedSessions(IReadOnlyList<SessionGroup> Groups, IReadOnlyList<SessionInfo> Archived, IReadOnlyList<SessionInfo> Older)
{
    public bool IsEmpty => Groups.Count == 0 && Archived.Count == 0 && Older.Count == 0;
}

/// <summary>Session lists split the way the Mac shows them (remote-api.md, Plan sessions; app.structure's Build rows).</summary>
public static class SessionGroups
{
    public static readonly IReadOnlyList<(string Kind, string Title)> PlanKinds =
    [
        ("assistant", "Assistant"), ("workItems", "Work items"), ("research", "Research"), ("ideas", "Ideas"),
        ("discussions", "Discussions"), ("followups", "Follow-ups"), ("meetings", "Meetings"), ("goals", "Goals"),
        ("entries", "On entries"), ("questions", "Questions"),
    ];

    public static readonly TimeSpan OlderAfter = TimeSpan.FromDays(14);

    public static string KindOf(SessionInfo s) => !string.IsNullOrWhiteSpace(s.Kind) ? s.Kind! : s.Role == "assistant" ? "assistant" : "questions";

    public static GroupedSessions Plan(IEnumerable<SessionInfo> all, DateTimeOffset now)
    {
        var plan = all.Where(s => s.Space != "build").OrderByDescending(s => s.Updated).ToList();
        bool Recent(SessionInfo s) => s.NeedsYou || s.Busy || s.State == "working" || s.Updated <= 0 || now.ToUnixTimeMilliseconds() / 1000.0 - s.Updated <= OlderAfter.TotalSeconds;
        var live = plan.Where(s => !s.Archived && Recent(s)).ToList();
        var byKind = live.GroupBy(KindOf).ToDictionary(g => g.Key, g => g.ToList());
        var known = PlanKinds.Select(k => k.Kind).ToHashSet();
        var groups = PlanKinds.Where(k => byKind.ContainsKey(k.Kind))
            .Select(k => new SessionGroup(k.Kind, byKind[k.Kind].Select(s => s.KindTitle).FirstOrDefault(t => t is not null) ?? k.Title, byKind[k.Kind].Select(s => new SessionRow(s)).ToList()))
            .Concat(live.Select(KindOf).Distinct().Where(k => !known.Contains(k))
                .Select(k => new SessionGroup(k, byKind[k].Select(s => s.KindTitle).FirstOrDefault(t => t is not null) ?? Wire.Humanize(k), byKind[k].Select(s => new SessionRow(s)).ToList())))
            .ToList();
        return new GroupedSessions(groups, plan.Where(s => s.Archived).ToList(), plan.Where(s => !s.Archived && !Recent(s)).ToList());
    }

    /// <summary>
    /// Build sessions with exactly <paramref name="scope"/> ("" for none); helpers under their lead; the overseer,
    /// Ask MindWheel questions and sessions about a factory (listed under it) left out.
    /// </summary>
    public static IReadOnlyList<SessionRow> BuildRows(IEnumerable<SessionInfo> all, string? scope)
    {
        var build = all.Where(s => s.Space == "build" && s.Role != "overseer" && !s.Archived && !s.Ask && s.AboutFactory is null).OrderByDescending(s => s.Updated).ToList();
        var inScope = scope is null ? build : build.Where(s => (s.Scope ?? "") == scope).ToList();
        var ids = inScope.Select(s => s.Id).ToHashSet();
        var top = inScope.Where(s => s.Lead is null || !ids.Contains(s.Lead));
        var members = inScope.Where(s => s.Lead is not null && ids.Contains(s.Lead)).GroupBy(s => s.Lead!).ToDictionary(g => g.Key, g => g.ToList());
        return top.SelectMany(s => new[] { new SessionRow(s) }.Concat(members.TryGetValue(s.Id, out var m) ? m.Select(x => new SessionRow(x, 1)) : [])).ToList();
    }

    /// <summary>Build's Questions: sessions started with Ask MindWheel or a question, apart from the work.</summary>
    public static IReadOnlyList<SessionInfo> BuildQuestions(IEnumerable<SessionInfo> all) =>
        all.Where(s => s.Space == "build" && s.Ask && !s.Archived).OrderByDescending(s => s.Updated).ToList();

    /// <summary>Sessions the user started about a factory, listed under it in Software factories.</summary>
    public static IReadOnlyList<SessionInfo> AboutFactory(IEnumerable<SessionInfo> all, string factory) =>
        all.Where(s => s.AboutFactory?.Id == factory && !s.Archived).OrderByDescending(s => s.Updated).ToList();

    public static string? OriginTitle(string? origin)
    {
        var parts = (origin ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return null;
        if (parts[0] == "goals") return "From Goals";
        return parts.Length >= 3 ? "From " + Structure.NavSection.DefaultTitle(parts[1]) : null;
    }

    public const string WaitingForReply = "Waiting for your reply";

    /// <summary>
    /// A session's state as its row and header say it: "Needs you" only when there is something to answer (the
    /// engine's <c>needsYou</c>); a last reply that asks without options is "Waiting for your reply", quietly.
    /// </summary>
    public static string StateTitle(SessionInfo s)
    {
        if (s.QuestionLeftBehind && s.State == "waiting") return "";
        if (s.OffersArchive && !s.NeedsYou) return "Can be archived";
        if (!s.Archived && s.NeedsYouFlag == false && s.State is "waiting" or "blocked")
            return s.AsksArchive ? "Asks to be archived" : s.WaitsForReply is not null ? WaitingForReply : "Idle";
        if (!s.Archived && !s.Busy && !s.NeedsYou && s.WaitsForReply is not null && s.State != "working") return WaitingForReply;
        return StateTitle(s.State);
    }

    public static string StateTitle(string state) => state switch
    {
        "working" => "Working",
        "waiting" => "Needs you",
        "blocked" => "Needs permission",
        "idle" => "Idle",
        "stopped" => "Not running",
        "" => "",
        _ => char.ToUpperInvariant(state[0]) + state[1..],
    };
}

/// <summary>
/// A session's messages kept in step with <c>session.get</c> and <c>since</c>. When the engine's count goes down (the
/// session was cleared) it starts over. Messages just sent show at once and give way to the engine's copy.
/// </summary>
public sealed class ChatLog
{
    private List<ChatItem> _confirmed = [];
    private List<string> _pending = [];

    public IReadOnlyList<ChatItem> Items => [.. _confirmed, .. _pending.Select(p => new ChatItem("user", p, true))];
    public bool Busy { get; private set; }
    public string? Title { get; private set; }
    public string State { get; private set; } = "";
    public int Since => _confirmed.Count;
    /// <summary>The session as <c>session.get</c> gave it last.</summary>
    public SessionInfo? Session { get; private set; }
    public IReadOnlyList<string> Denials { get; private set; } = [];
    public IReadOnlyList<Suggestion> Suggestions { get; private set; } = [];

    /// <summary>Applies an answer asked with <paramref name="askedSince"/>; true when the session was cleared and needs fetching from 0.</summary>
    public bool Apply(JsonObject result, int askedSince)
    {
        var total = result.Int("count");
        if (result.Obj("session") is { } s)
        {
            Session = SessionInfo.Parse(s);
            Busy = s.Bool("busy") == true;
            if (s.Str("title") is { } t) Title = t;
            State = s.Str("state") ?? "";
        }
        Denials = result.Strings("denials");
        if (result.ContainsKey("suggestions")) Suggestions = result.Objects("suggestions").Select(Suggestion.Parse).ToList();
        if (askedSince > 0 && total is { } n && n < askedSince) return true;
        var fresh = result.Objects("items").Select(ChatItem.Parse).ToList();
        _confirmed = askedSince == 0 ? fresh : [.. _confirmed.Take(askedSince), .. fresh];
        var echoed = fresh.Where(i => i.Role == "user").Select(i => i.Text.Trim()).ToList();
        _pending = _pending.Where(p =>
        {
            var i = echoed.IndexOf(p.Trim());
            if (i < 0) return true;
            echoed.RemoveAt(i);
            return false;
        }).ToList();
        return false;
    }

    public bool IsBehind(int? count) => count is null || count != _confirmed.Count;

    public void AddPending(string text) => _pending.Add(text);

    public void DropPending(string text)
    {
        var i = _pending.LastIndexOf(text);
        if (i >= 0) _pending.RemoveAt(i);
    }

    public void Reset()
    {
        _confirmed = [];
        _pending = [];
        Busy = false;
        State = "";
        Title = null;
        Session = null;
        Denials = [];
        Suggestions = [];
    }
}
