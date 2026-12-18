using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

// The shapes of remote-api.md, read leniently: a missing field takes a harmless default.

public sealed record EntrySummary(
    string Id, string Section, string Scope, string Title, string Date, string Summary,
    IReadOnlyList<string> Tags, IReadOnlyDictionary<string, string> Fields)
{
    public string? Field(string key) => Fields.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

    public static EntrySummary Parse(JsonObject o)
    {
        var fields = new Dictionary<string, string>();
        if (o.Obj("fields") is { } f)
        {
            foreach (var (k, _) in f)
            {
                var v = f.Text(k) ?? string.Join(", ", f.Strings(k));
                fields[k] = v;
            }
        }
        return new EntrySummary(o.Text("id") ?? "", o.Str("section") ?? "", o.Str("scope") ?? "", o.Str("title") ?? o.Text("id") ?? "",
            o.Str("date") ?? "", o.Str("summary") ?? "", o.Strings("tags"), fields);
    }

    public static IReadOnlyList<EntrySummary> List(JsonObject o, string key = "entries") => o.Objects(key).Select(Parse).ToList();
}

/// <summary><c>entry.get</c>: front matter values are strings or string lists.</summary>
public sealed record EntryDetail(string Id, JsonObject Frontmatter, string Body, IReadOnlyList<string> Linked)
{
    /// <summary>Private, or shared with the team through the project's repository.</summary>
    public EntrySharing? Sharing { get; init; }
    /// <summary>What a note (or an idea, a research) suggests should go into the knowledge base.</summary>
    public IReadOnlyList<Suggestion> Suggestions { get; init; } = [];
    public string Title => Frontmatter.Str("title") ?? Id;
    public string? Get(string key) => Frontmatter.Text(key) ?? (Frontmatter.Strings(key) is { Count: > 0 } l ? string.Join(", ", l) : null);
    public IReadOnlyList<string> Tags => Frontmatter.Strings("tags");

    public static EntryDetail Parse(JsonObject o) =>
        new(o.Text("id") ?? "", o.Obj("frontmatter")?.Clone() ?? new JsonObject(), o.Str("body") ?? "",
            o.Obj("extra").Objects("linked").Select(l => l.Text("id")).OfType<string>()
                .Concat(o.Obj("extra").Strings("linked")).Distinct().ToList())
        {
            Sharing = EntrySharing.Parse(o.Obj("sharing") ?? o.Obj("extra")?.Obj("sharing")),
            Suggestions = o.Objects("suggestions").Select(Suggestion.Parse).ToList(),
        };
}

public sealed record WorkItemTask(int Id, string Title, string State, string Assignee);

public sealed record WorkItem(
    int Id, string Type, string Title, string State, string Stage, string Sprint, string Assignee, bool Mine, string Url,
    IReadOnlyList<string> Tags, IReadOnlyList<WorkItemTask> Tasks, JsonObject Raw)
{
    public string SprintName => Sprint.Contains('\\') ? Sprint[(Sprint.LastIndexOf('\\') + 1)..] : Sprint;

    public static WorkItem Parse(JsonObject o) => new(
        o.Int("id") ?? 0, o.Str("type") ?? o.Str("kind") ?? "", o.Str("title") ?? "", o.Str("state") ?? "", o.Str("stage") ?? "",
        o.Str("sprint") ?? "", o.Str("assignee") ?? "", o.Bool("mine") == true, o.Str("url") ?? "", o.Strings("tags"),
        o.Objects("tasks").Select(t => new WorkItemTask(t.Int("id") ?? 0, t.Str("title") ?? "", t.Str("state") ?? "", t.Str("assignee") ?? "")).ToList(),
        o.Clone());
}

public sealed record SessionInfo(
    string Id, string Title, string Space, string Role, string State, bool Busy, double Updated, int Count,
    string? Scope = null, string? Kind = null, string? KindTitle = null, bool Archived = false, string? Origin = null,
    string? Lead = null, bool? NeedsYouFlag = null, string? LinkScreen = null, string? LinkId = null)
{
    public bool NeedsYou => !Archived && !QuestionLeftBehind && (NeedsYouFlag ?? State is "waiting" or "blocked");
    public bool IsLink => LinkScreen is not null || Id.StartsWith("link:", StringComparison.Ordinal);
    public DateTimeOffset? UpdatedAt => Updated > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(Updated * 1000)) : null;

    /// <summary>Its last reply asks, but the user has moved on in a session of the same work: history, not a question.</summary>
    public bool QuestionLeftBehind { get; init; }
    /// <summary>
    /// The index in its items of the reply whose question waits on the user. It can be an earlier reply than the last,
    /// when Claude went on by itself after asking, and it stays answerable while Claude works. Null: nothing to answer.
    /// </summary>
    public int? Asking { get; init; }
    /// <summary>It tried to archive itself: it waits for the user's Archive or Keep It Open (<c>session.archiveAnswer</c>).</summary>
    public bool AsksArchive { get; init; }
    /// <summary>Its work is done and it waits for the user to archive it or keep it open (<c>offersArchive</c>).</summary>
    public bool OffersArchive { get; init; }
    /// <summary>Started from Ask MindWheel: a question, not work.</summary>
    public bool Ask { get; init; }
    /// <summary>A repository it works in that isn't a project in MindWheel (<c>foreignFolder</c>): offer to add it.</summary>
    public string? ForeignFolder { get; init; }
    /// <summary>together or takeOver: it carries on a session started outside MindWheel.</summary>
    public string? Carry { get; init; }
    /// <summary>Messages waiting for the turn running now.</summary>
    public int Queued { get; init; }
    /// <summary>The user's last message can still be taken back (<c>session.cancelMessage</c>): queued, or sent and not started on.</summary>
    public bool CanTakeBack { get; init; }
    /// <summary>undecided, saved or incognito; null for sessions from before keeping.</summary>
    public string? Keeping { get; init; }
    public bool Incognito => Keeping == "incognito";
    /// <summary>A question it put to the overview session, answered with <c>session.send</c>.</summary>
    public OverviewAsk? Asks { get; init; }
    public SessionFactory? Factory { get; init; }
    public SessionFactory? AboutFactory { get; init; }
    public string? WaitsFor { get; init; }
    public Landing? Landing { get; init; }
    public PrOutcome? PrOutcome { get; init; }
    /// <summary>Its pull request on the web (<c>prURL</c>): its own, or the one it reviews. Only http and https links.</summary>
    public string? PrUrl { get; init; }
    public bool HasPrUrl => PrUrl is not null;
    /// <summary>A usage limit stopped it; it carries on by itself at <see cref="ResumesAt"/>.</summary>
    public bool LimitStopped { get; init; }
    public DateTimeOffset? ResumesAt { get; init; }
    /// <summary>Its turn failed because Claude couldn't be reached; the engine checks now and then and it carries on by itself.</summary>
    public bool ConnectionLost { get; init; }
    /// <summary>Its last error can be tried again (<c>session.retry</c>).</summary>
    public bool CanRetry { get; init; }
    /// <summary>Claude Code runs it in the background, started by a project's skill; its lead talks to it.</summary>
    public BackgroundRun? Background { get; init; }
    /// <summary>It asked to have folders trusted in Claude Code, which <c>claude --bg</c> needs (<c>session.trust</c>).</summary>
    public TrustAsk? TrustAsk { get; init; }
    /// <summary>It asks whether to move its work item on the board (<c>session.tracker</c>).</summary>
    public TrackerAsk? TrackerAsk { get; init; }
    /// <summary>Where it is in its work, worked out by the engine as it goes; null before the first look.</summary>
    public SessionProgress? Progress { get; init; }
    /// <summary>
    /// While it needs the user: the reply it waits on with its options (also a plain list it asks to pick from), so a
    /// Needs you card has something to answer without <c>session.get</c>.
    /// </summary>
    public SessionQuestion? Question { get; init; }
    /// <summary>What it was refused while it needs the user for that (Allow on its card).</summary>
    public IReadOnlyList<string> Denials { get; init; } = [];
    /// <summary>Its last reply ends with a question but no options and nothing else waits: "Waiting for your reply", not Needs you.</summary>
    public string? WaitsForReply { get; init; }

    public static SessionInfo Parse(JsonObject o) => new(
        o.Text("id") ?? "", o.Str("title") ?? "Session", o.Str("space") ?? "plan", o.Str("role") ?? "", o.Str("state") ?? "",
        o.Bool("busy") == true, o.Double("updated") ?? 0, o.Int("count") ?? 0, o.Str("scope"), o.Str("kind"), o.Str("kindTitle"),
        o.Bool("archived") == true, o.Str("origin") ?? o.Obj("origin")?.Str("title") ?? o.Obj("origin")?.Text("id"),
        o.Str("lead"), o.Bool("needsYou"), o.Obj("link")?.Str("screen"), o.Obj("link")?.Text("id"))
    {
        QuestionLeftBehind = o.Bool("questionLeftBehind") == true,
        Asking = o.Int("asking"),
        AsksArchive = o.Bool("asksArchive") == true,
        OffersArchive = o.Bool("offersArchive") == true,
        Ask = o.Bool("ask") == true,
        ForeignFolder = o.Str("foreignFolder"),
        Carry = o.Str("carry"),
        Queued = o.Int("queued") ?? 0,
        CanTakeBack = o.Bool("canTakeBack") == true,
        Keeping = o.Str("keeping"),
        Asks = o.Obj("asks") is { } a ? new OverviewAsk(a.Str("question") ?? "", a.Strings("options")) : null,
        Factory = SessionFactory.Parse(o.Obj("factory")),
        AboutFactory = SessionFactory.Parse(o.Obj("aboutFactory")),
        WaitsFor = o.Str("waitsFor"),
        Landing = o.Obj("landing") is { } l ? Protocol.Landing.Parse(l) : null,
        PrOutcome = o.Obj("prOutcome") is { } p ? Protocol.PrOutcome.Parse(p) : null,
        PrUrl = WebUrl(o.Str("prURL")),
        LimitStopped = o.Bool("limitStopped") == true,
        ResumesAt = o.Double("resumesAt") is { } r and > 0 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(r * 1000)) : null,
        ConnectionLost = o.Bool("connectionLost") == true,
        CanRetry = o.Bool("canRetry") == true,
        Background = BackgroundRun.Parse(o.Obj("background")),
        TrustAsk = Protocol.TrustAsk.Parse(o.Obj("trustAsk")),
        TrackerAsk = Protocol.TrackerAsk.Parse(o.Obj("trackerAsk")),
        Progress = SessionProgress.Parse(o.Obj("progress")),
        Question = SessionQuestion.Parse(o.Obj("question")),
        Denials = o.Strings("denials"),
        WaitsForReply = o.Str("waitsForReply") is { } w && w.Trim().Length > 0 ? w.Trim() : null,
    };

    private static string? WebUrl(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.OriginalString : null;
}

/// <summary><c>progress</c> on a session: the steps of the whole job, the one it is on, what it does now and next.</summary>
public sealed record SessionProgress(IReadOnlyList<string> Steps, int Current, string Now, string? Next, bool Done)
{
    public string? CurrentTitle => Current >= 0 && Current < Steps.Count ? Steps[Current] : null;

    /// <summary>"Step 2 of 6"</summary>
    public string Position => $"Step {Math.Min(Current + 1, Steps.Count)} of {Steps.Count}";

    /// <summary>Null when missing or with fewer than two steps; <see cref="Current"/> kept within the steps.</summary>
    public static SessionProgress? Parse(JsonObject? o)
    {
        if (o is null) return null;
        var steps = o.Arr("steps").OfType<JsonValue>().Where(v => v.GetValueKind() == System.Text.Json.JsonValueKind.String)
            .Select(v => v.GetValue<string>().Trim()).Where(s => s.Length > 0).ToList();
        if (steps.Count < 2) return null;
        var next = o.Str("next")?.Trim();
        return new(steps, Math.Clamp(o.Int("current") ?? 0, 0, steps.Count - 1), o.Str("now")?.Trim() ?? "",
            string.IsNullOrEmpty(next) ? null : next, o.Bool("done") == true);
    }
}

/// <summary>
/// A session Claude Code runs in the background (<c>claude --bg</c>): <see cref="Attach"/> opens it in a terminal. While
/// it is blocked, <see cref="Prompt"/> says what it waits for in Claude Code.
/// </summary>
public sealed record BackgroundRun(string Id, string Name, string Attach, BackgroundPrompt? Prompt = null)
{
    public static BackgroundRun? Parse(JsonObject? o) =>
        o?.Text("id") is { Length: > 0 } id
            ? new(id, o.Str("name") ?? "", o.Str("attach") ?? "claude attach " + id, BackgroundPrompt.Parse(o.Obj("prompt")))
            : null;
}

/// <summary><c>background.prompt</c>: a permission (<c>permission</c>, with the command or file in <c>detail</c>), a new MCP
/// server or a question; answered by the option's index (<c>session.backgroundAnswer</c>).</summary>
public sealed record BackgroundPrompt(string Title, string Detail, IReadOnlyList<string> Options, bool Permission = false)
{
    public static BackgroundPrompt? Parse(JsonObject? o)
    {
        if (o is null) return null;
        var title = o.Str("title")?.Trim() ?? "";
        var options = o.Strings("options");
        if (title.Length == 0 && options.Count == 0) return null;
        return new(title, o.Str("detail")?.Trim() ?? "", options, o.Bool("permission") == true);
    }
}

/// <summary><c>trustAsk</c> on a session: the folders to trust in Claude Code, and why.</summary>
public sealed record TrustAsk(IReadOnlyList<string> Folders, string Why)
{
    public string Title => Folders.Count == 1 ? "Trust this folder in Claude Code?" : "Trust these folders in Claude Code?";

    public string Caption => (Why.Length == 0 ? "" : Why + ". ") +
        "Claude Code can then run sessions there that read and change its files, as the trust prompt in a terminal allows.";

    public static TrustAsk? Parse(JsonObject? o)
    {
        if (o is null) return null;
        var folders = o.Strings("folders").Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        return folders.Count == 0 ? null : new TrustAsk(folders, o.Str("why")?.Trim() ?? "");
    }

    /// <summary>/Users/me/projects/app as ~/projects/app.</summary>
    public static string Tilde(string path)
    {
        if (!path.StartsWith("/Users/", StringComparison.Ordinal)) return path;
        var slash = path.IndexOf('/', "/Users/".Length);
        if (slash < 0) return path.Length > "/Users/".Length ? "~" : path;
        return slash == "/Users/".Length ? path : "~" + path[slash..];
    }
}

public sealed record OverviewAsk(string Question, IReadOnlyList<string> Options);

/// <summary>
/// <c>sessions.list</c>'s <c>question</c>: the reply a session waits on, its options as buttons (several may be picked
/// when <see cref="Multi"/>), and <see cref="Ask"/>, the question in a line when the options came from a plain list.
/// </summary>
public sealed record SessionQuestion(string Text, IReadOnlyList<string> Options, bool Multi, string? Ask, ChoicePreviews? Previews)
{
    /// <summary>What a card shows above the buttons: the question in a line when there is one, else the reply.</summary>
    public string Line => Ask ?? Text;

    public static SessionQuestion? Parse(JsonObject? o) => o is null ? null
        : new(o.Str("text") ?? "", o.Strings("options").Where(x => x.Trim().Length > 0).ToList(), o.Bool("multi") == true,
            o.Str("ask") is { } a && a.Trim().Length > 0 ? a.Trim() : null, ChoicePreviews.Parse(o.Obj("previews")));
}

public sealed record SessionFactory(string Id, string Name, int? WorkItem)
{
    public static SessionFactory? Parse(JsonObject? o) => o is null ? null : new(o.Text("id") ?? "", o.Str("name") ?? "Factory", o.Int("workItem"));
}

/// <summary>Where a work item's or a session's code is (factory board cards, Build sessions).</summary>
public sealed record Landing(string State, string Title, string Detail, string Main, bool InMain, string? Branch, int? PrNumber, string? PrUrl, string? PrState)
{
    /// <summary>Where it is isn't known (older engines sent <c>unknown</c>, shown as "Not known"): show nothing for it.</summary>
    public bool IsKnown => State != "unknown";

    /// <summary>
    /// On a factory card: only once it is known, and in Working only when it has reached a pull request or a branch it
    /// merges into, not "Not pushed" for work in progress (KBEngine's FactoryLoop.showsLanding).
    /// </summary>
    public bool ShowsOnCard(string lane) => IsKnown && (lane != "working" || State is "main" or "mergedElsewhere" or "pullRequest" or "closed");

    public static Landing Parse(JsonObject o) => new(o.Str("state") ?? "unknown", o.Str("title") ?? "", o.Str("detail") ?? "", o.Str("main") ?? "main",
        o.Bool("inMain") == true, o.Str("branch"), o.Obj("pr").Int("number"), o.Obj("pr").Str("url"), o.Obj("pr").Str("state"));
}

/// <summary>A Build session's pull request merged or closed (remote-api.md, Merged and closed pull requests).</summary>
public sealed record PrOutcome(int Number, string? Url, string State, string Base, string Main, bool InMain, bool Mine, string Text,
    bool Asks, bool CleanUp, string? Question, string? Detail, string? Answer)
{
    public static PrOutcome Parse(JsonObject o) => new(o.Int("number") ?? 0, o.Str("url"), o.Str("state") ?? "merged", o.Str("base") ?? "",
        o.Str("main") ?? "main", o.Bool("inMain") == true, o.Bool("mine") == true, o.Str("text") ?? "", o.Bool("asks") == true,
        o.Bool("cleanUp") == true, o.Str("question"), o.Str("detail"), o.Str("answer"));
}

/// <summary>
/// One transcript item of <c>session.get</c>. <see cref="From"/> is set when someone other than the user sent it
/// (another session, the overview, MindWheel, a factory, voice, the command line, a person); show <see cref="Body"/>.
/// </summary>
public sealed record ChatItem(string Role, string Text, bool Pending = false)
{
    public DateTimeOffset? At { get; init; }
    public ChatSender? From { get; init; }
    public string? Body { get; init; }
    public bool Spoken { get; init; }
    public ChoicePreviews? Previews { get; init; }
    /// <summary>A question the user dismissed: kept on record, small and greyed out.</summary>
    public bool Dismissed { get; init; }

    /// <summary>What to show: the body without the sender line older apps put first.</summary>
    public string Shown => From is not null && Body is not null ? Body : Text;

    public static ChatItem Parse(JsonObject i) => new(i.Str("role") ?? "status", i.Str("text") ?? "")
    {
        At = i.Str("at") is { } at && DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null,
        From = i.Obj("from") is { } f ? new ChatSender(f.Str("name") ?? "", f.Str("kind") ?? "app") : null,
        Body = i.Str("body"),
        Spoken = i.Bool("spoken") == true,
        Previews = ChoicePreviews.Parse(i.Obj("previews")),
        Dismissed = i.Bool("dismissed") == true,
    };
}

public sealed record ChatSender(string Name, string Kind)
{
    /// <summary>The user, writing in the terminal or Claude desktop where a session carried on "together" was started: their own words.</summary>
    public bool IsOutside => Kind == "outside";
}

/// <summary>A reply's options to look at: <c>preview.get</c> with <c>delivery</c> = <see cref="Id"/>, <c>path</c> index.html.</summary>
public sealed record ChoicePreviews(string Id, IReadOnlyList<string> Titles)
{
    /// <summary>The button that opens them, shown above the question's text wherever the question shows.</summary>
    public string ButtonTitle => Titles.Count > 0 ? $"Review options ({Titles.Count})" : "Review options";

    public static ChoicePreviews? Parse(JsonObject? o) => o?.Text("id") is { } id ? new ChoicePreviews(id, o.Strings("titles")) : null;
}

/// <summary>What a session or a note suggests for the knowledge base: an inbox entry, added or dismissed.</summary>
public sealed record Suggestion(string Id, string Section, string Title, string Summary, string Reason)
{
    public static Suggestion Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("section") ?? "", o.Str("title") ?? "", o.Str("summary") ?? "", o.Str("reason") ?? "");
}

public sealed record FactoryTask(int? WorkItem, string Title, string? Session, string? Milestone);
public sealed record FactoryQuestion(string Id, string Text, IReadOnlyList<string> Options, int? WorkItem);

public sealed record Factory(
    string Id, string Name, string Status, double? Progress, int MaxParallel, string QuestionsMode,
    IReadOnlyList<FactoryTask> Tasks, IReadOnlyList<FactoryQuestion> Questions)
{
    public bool IsRunning => Status is "running" or "windingDown";
    public bool IsWindingDown => Status == "windingDown";
    public bool IsPaused => Status == "paused";
    public bool CanStart => Status is "never" or "stopped";
    public IReadOnlyList<string> Scopes { get; init; } = [];
    /// <summary>How many items are in the Working, Needs you, In review and Done lanes.</summary>
    public IReadOnlyDictionary<string, int> Lanes { get; init; } = new Dictionary<string, int>();
    public string? MainText { get; init; }

    public string StatusTitle => Status switch
    {
        "running" => "Running",
        "paused" => "Paused",
        "windingDown" => "Finishing up",
        "stopped" => "Stopped",
        _ => "Not started",
    };

    public static Factory Parse(JsonObject o) => new(
        o.Text("id") ?? "", o.Str("name") ?? "Factory", o.Str("status") ?? "never", o.Double("progress"), o.Int("maxParallel") ?? 1,
        o.Str("questionsMode") ?? "",
        o.Objects("tasks").Select(t => new FactoryTask(t.Int("workItem"), t.Str("title") ?? "", t.Str("session"), t.Str("milestone"))).ToList(),
        o.Objects("questions").Select(q => new FactoryQuestion(q.Text("id") ?? "", q.Str("text") ?? "", q.Strings("options"), q.Int("workItem"))).ToList())
    {
        Scopes = o.Strings("scopes"),
        Lanes = o.Obj("lanes") is { } l ? l.Select(kv => (kv.Key, Wire.ScalarText(kv.Value))).Where(x => int.TryParse(x.Item2, out _)).ToDictionary(x => x.Key, x => int.Parse(x.Item2!, System.Globalization.CultureInfo.InvariantCulture)) : new Dictionary<string, int>(),
        MainText = o.Str("mainText"),
    };
}

public sealed record CalendarEvent(
    string Id, string Title, string Scope, string Date, string Start, string End, IReadOnlyList<string> Attendees,
    bool Online, string Status, bool Open)
{
    public bool CanStart => Status is "scheduled" or "prepared" or "";

    public static string Clock(string s) => System.Text.RegularExpressions.Regex.Match(s, @"(\d{1,2}:\d{2})") is { Success: true } m ? m.Value : s;

    public static CalendarEvent Parse(JsonObject o) => new(
        o.Text("id") ?? "", o.Str("title") ?? "Meeting", o.Str("scope") ?? "", o.Str("date") ?? "", o.Text("start") ?? "", o.Text("end") ?? "",
        o.Strings("attendees") is { Count: > 0 } a ? a : o.Objects("attendees").Select(x => x.Str("name")).OfType<string>().ToList(),
        o.Bool("online") == true || !string.IsNullOrWhiteSpace(o.Str("online")), o.Str("status") ?? "", o.Bool("open") == true);
}

public sealed record Reminder(string Id, string Title, string Due, string Status, string Note, string? Scope, string? Link)
{
    public static Reminder Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("title") ?? "", o.Str("due") ?? "", o.Str("status") ?? "open",
        o.Str("note") ?? "", o.Str("scope"), o.Str("link") ?? o.Obj("link")?.Text("id"));
}

public sealed record Goal(string Id, string Title, string Horizon, string Status, string? LastProgress, int OpenSuggestions)
{
    public static Goal Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("title") ?? "", o.Str("horizon") ?? "", o.Str("status") ?? "active",
        o.Str("lastProgress") ?? o.Obj("lastProgress")?.Str("text"), o.Int("openSuggestions") ?? 0);
}

public sealed record TodayItem(int Item, string Text, bool Done, bool NotRelevant, string? Scope, string? Ref)
{
    public static TodayItem Parse(JsonObject o) => new(o.Int("item") ?? 0, o.Str("text") ?? "", o.Bool("done") == true, o.Bool("notRelevant") == true,
        o.Str("scope"), o.Text("ref"));
}

public sealed record TodayPlan(string Day, IReadOnlyList<TodayItem> Today, IReadOnlyList<TodayItem> ToDecide, IReadOnlyList<TodayItem> SideGoal)
{
    public static TodayPlan Parse(JsonObject o) => new(o.Str("day") ?? "",
        o.Objects("today").Select(TodayItem.Parse).ToList(), o.Objects("toDecide").Select(TodayItem.Parse).ToList(), o.Objects("sideGoal").Select(TodayItem.Parse).ToList());
}

public sealed record QuizQuestion(string Fact, string Question, string Answer)
{
    public static QuizQuestion Parse(JsonObject o) => new(o.Text("fact") ?? "", o.Str("question") ?? "", o.Str("answer") ?? "");
}

public sealed record Reviewer(string Name, int Vote, bool Required, string VoteName);
public sealed record PrComment(string Id, string Author, string Content, string Date)
{
    /// <summary>The day it was written, short in the user's culture; the text as given when it isn't a date.</summary>
    public string When => DateTimeOffset.TryParse(Date, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
        ? d.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture)
        : Date;
}
public sealed record PrThread(int Id, string Status, string File, int? Line, bool Published, IReadOnlyList<PrComment> Comments)
{
    public bool IsGeneral => string.IsNullOrEmpty(File);
    /// <summary>Still to be answered: active or pending.</summary>
    public bool IsOpen => Status is "active" or "pending";
    /// <summary>"General comment", or the file's name and line.</summary>
    public string Place => IsGeneral ? "General comment" : Line is { } l ? $"{System.IO.Path.GetFileName(File)}:{l}" : System.IO.Path.GetFileName(File);
    public string StatusTitle => Status switch
    {
        "active" => "Active",
        "pending" => "Pending",
        "fixed" => "Resolved",
        "wontFix" => "Won't fix",
        "closed" => "Closed",
        "byDesign" => "By design",
        _ => Status,
    };
}

/// <summary>Who commented on a pull request and when, without the text (<c>prs.list</c> <c>others_comments</c>).</summary>
public sealed record PrCommentMark(string Author, string Date, int? Thread);

/// <summary>A way to hand a pull request's comments to Claude (<c>pr.comments.handle</c> <c>mode</c>).</summary>
public sealed record PrCommentsMode(string Id, string Title, string Help)
{
    public const string WithMeTitle = "Go Through Them with Me";
    public const string WithMeHelp = "One comment at a time. Nothing is changed, pushed, posted or resolved without your yes.";
    public const string SimpleOnlyTitle = "Handle Simple Ones, Ask Me the Rest";
    public const string SimpleOnlyHelp = "Clear-cut fixes and answers are done, pushed, replied to and resolved. Anything that needs your judgement is asked at the end.";
    public const string AllTitle = "Handle All Without Asking";
    public const string AllHelp = "Every comment is fixed or answered, pushed and replied to. Disagreements get a reply and stay open for the reviewer.";

    public static readonly IReadOnlyList<PrCommentsMode> Modes =
        [new("withMe", WithMeTitle, WithMeHelp), new("simpleOnly", SimpleOnlyTitle, SimpleOnlyHelp), new("all", AllTitle, AllHelp)];

    public static PrCommentsMode? Find(string? id) => Modes.FirstOrDefault(m => m.Id == id);
}

/// <summary><c>prs.list</c> / <c>pr.get</c>, snake case as <c>kb pr list --json</c>.</summary>
public sealed record PullRequest(
    int Id, string Title, string Repo, string Scope, string Url, bool Draft, string Author, string Source, string Target,
    string Created, string MergeStatus, bool AutoComplete, IReadOnlyList<Reviewer> Reviewers, IReadOnlyList<string> WorkItems,
    int OpenThreads, int ThreadsTotal, IReadOnlyList<string> Blockers, IReadOnlyList<string> Strategies, string Description,
    IReadOnlyList<PrThread> Threads)
{
    public bool ReadyToComplete => Blockers.Count == 0;

    /// <summary>Comments by others than the author, newest first; empty from an engine that doesn't send them.</summary>
    public IReadOnlyList<PrCommentMark> OthersComments { get; init; } = [];

    /// <summary>The user's own pull request a session works on: the one at its <c>prURL</c>, or the one its code landed in.</summary>
    public static PullRequest? LinkedTo(IEnumerable<PullRequest> prs, SessionInfo s)
    {
        var list = prs as IReadOnlyCollection<PullRequest> ?? prs.ToList();
        if (s.PrUrl is { } url && list.FirstOrDefault(p => SameUrl(p.Url, url)) is { } byUrl) return byUrl;
        return s.Landing?.PrNumber is { } n ? list.FirstOrDefault(p => p.Id == n) : null;
    }

    private static bool SameUrl(string a, string b) =>
        a.Length > 0 && string.Equals(a.Trim().TrimEnd('/'), b.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    public static PullRequest Parse(JsonObject o) => new(
        o.Int("id") ?? 0, o.Str("title") ?? "", o.Str("repo") ?? "", o.Str("scope") ?? "", o.Str("url") ?? "", o.Bool("draft") == true,
        o.Str("author") ?? "", o.Str("source") ?? "", o.Str("target") ?? "", o.Str("created") ?? "", o.Str("merge_status") ?? "",
        o.Bool("auto_complete") == true,
        o.Objects("reviewers").Select(r => new Reviewer(r.Str("name") ?? "", r.Int("vote") ?? 0, r.Bool("required") == true, r.Str("vote_name") ?? "")).ToList(),
        o.Strings("work_items"), o.Int("open_threads") ?? 0, o.Int("threads_total") ?? 0,
        o.Arr("blockers").Select(b => Wire.ScalarText(b) ?? (b as JsonObject).Str("message")).OfType<string>().ToList(),
        o.Strings("strategies"), o.Str("description") ?? "",
        o.Objects("threads").Select(t => new PrThread(t.Int("id") ?? 0, t.Str("status") ?? "active", t.Str("file") ?? "", t.Int("line"), t.Bool("published") ?? true,
            t.Objects("comments").Select(c => new PrComment(c.Text("id") ?? "", c.Str("author") ?? "", c.Str("content") ?? "", c.Str("date") ?? "")).ToList())).ToList())
    {
        OthersComments = o.Objects("others_comments").Select(c => new PrCommentMark(c.Str("author") ?? "", c.Str("date") ?? "", c.Int("thread"))).ToList(),
    };
}

public sealed record Strategy(string Slug, string Title, string Summary, string Origin, string Model, int Sessions, int Spawns, string? Instructions)
{
    public bool IsBuiltIn => Origin == "builtIn";

    public static Strategy Parse(JsonObject o) => new(o.Str("slug") ?? "", o.Str("title") ?? o.Str("slug") ?? "", o.Str("summary") ?? "",
        o.Str("origin") ?? "custom", o.Str("model") ?? "", o.Int("sessions") ?? 0, o.Int("spawns") ?? 0, o.Str("instructions"));
}

public sealed record ScanFinding(string Id, string Kind, string Title, string Summary, string Status);

public sealed record Scan(string Id, string Scope, IReadOnlyList<string> Kinds, bool Running, bool Failed, string Note, IReadOnlyList<ScanFinding> Findings)
{
    public static Scan Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("scope") ?? "", o.Strings("kinds"), o.Bool("running") == true,
        o.Bool("failed") == true, o.Str("note") ?? "",
        o.Objects("findings").Select(f => new ScanFinding(f.Text("id") ?? "", f.Str("kind") ?? "", f.Str("title") ?? "", f.Str("summary") ?? "", f.Str("status") ?? "")).ToList());
}

public sealed record Person(string Name, string Email)
{
    public static Person Parse(JsonObject o) => new(o.Str("name") ?? "", o.Str("email") ?? "");
}

public sealed record ChecklistItem(string Id, string Title, string Status, string Help)
{
    public bool Required { get; init; } = true;
    public string Shown => Required ? Title : Title + " (optional)";
}

/// <summary>A test target. <see cref="Unavailable"/> says why this computer can't deliver it (an iPhone build on Windows).</summary>
public sealed record TestTarget(string Id, string Type, string Title, string Method, string MethodTitle, bool Ready, IReadOnlyList<ChecklistItem> Checklist, string? Unavailable = null)
{
    public bool CanDeliver => Ready && Unavailable is null;
    public string Kind { get; init; } = "";
    /// <summary>While a build of it runs: what it does now, and since when.</summary>
    public string? WorkingStep { get; init; }
    public DateTimeOffset? WorkingSince { get; init; }
    public bool IsBuilding => WorkingSince is not null || WorkingStep is not null;

    /// <summary>"Deliver to Phone", "Install on iPhone"… by how it reaches the user.</summary>
    public string DeliverTitle => Kind switch
    {
        "testflight" => "Upload to TestFlight",
        "installLink" or "ipa" => "Make Install Link",
        "device" => "Install on iPhone",
        _ => "Deliver to Phone",
    };

    public static TestTarget Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("type") ?? "", o.Str("title") ?? "", o.Str("method") ?? "",
        o.Str("methodTitle") ?? "", o.Bool("ready") == true,
        o.Objects("checklist").Select(c => new ChecklistItem(c.Text("id") ?? "", c.Str("title") ?? "", c.Str("status") ?? "unknown", c.Str("help") ?? "") { Required = c.Bool("required") ?? true }).ToList(),
        string.IsNullOrWhiteSpace(o.Str("unavailable")) ? null : o.Str("unavailable"))
    {
        Kind = o.Str("kind") ?? "",
        WorkingStep = o.Obj("working")?.Str("step"),
        WorkingSince = o.Obj("working") is { } w ? Usage.Unix(w, "since") ?? DateTimeOffset.UnixEpoch : null,
    };
}

public sealed record CompatibilityFinding(string Title, string Detail, string CanStill, string Cannot);

public sealed record Compatibility(bool Checked, bool Good, IReadOnlyList<CompatibilityFinding> Findings)
{
    public static Compatibility Parse(JsonObject? o) => new(o.Bool("checked") == true, o.Bool("good") ?? true,
        o.Objects("findings").Select(f => new CompatibilityFinding(f.Str("title") ?? "", f.Str("detail") ?? "", WireText(f, "canStill"), WireText(f, "cannot"))).ToList());

    private static string WireText(JsonObject f, string key) => f.Str(key) ?? string.Join(", ", f.Strings(key));
}

/// <summary>Why a build failed, in plain words, and what to try: <c>retry</c>, <c>repair</c>, <c>restart</c>.</summary>
public sealed record Diagnosis(string Title, string Detail, IReadOnlyList<string> Fixes)
{
    public static string FixTitle(string fix) => fix switch
    {
        "retry" => "Build Again",
        "repair" => "Fix Testing",
        "restart" => "Restart MindWheel",
        _ => MindWheel.Client.Json.Wire.Humanize(fix),
    };
}

/// <summary>A session asked to fix a build: working, needsYou, stopped, building, fixed or failed.</summary>
public sealed record BuildFix(string Session, string? Title, string State, string? Next);

public sealed record Delivery(string Id, string Scope, string Target, string Kind, string Title, string? Url, long? Size, string? Platform = null)
{
    /// <summary>A delivery for a phone platform (apk, TestFlight) that this PC can only pass on, not open.</summary>
    public bool IsForPhone => Platform is "android" or "ios" || Kind is "apk" or "testflight";
    public string State { get; init; } = "ready";
    public DateTimeOffset? Created { get; init; }
    public int? Number { get; init; }
    public string? Message { get; init; }
    public string? Session { get; init; }
    public bool HasLog { get; init; }
    public Diagnosis? Diagnosis { get; init; }
    public string? Step { get; init; }
    public string? Fixes { get; init; }
    public string? VersionName { get; init; }
    public string? VersionCode { get; init; }
    public BuildFix? Fix { get; init; }

    public bool IsBuilding => State == "building";
    public bool IsFailed => State == "failed";
    /// <summary>It failed, or the phone couldn't install it.</summary>
    public bool WentWrong => State == "failed" || (State == "sent" && Message is not null && Kind == "apk");

    /// <summary>"Build 12 · today 14:32" (KBCore's TestDelivery.label).</summary>
    public string Label(DateTimeOffset now)
    {
        var c = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
        var time = Created is not { } at ? "" : at.ToLocalTime() is var l && l.Date == now.ToLocalTime().Date ? "today " + l.ToString("HH:mm", c)
            : l.Year == now.ToLocalTime().Year ? l.ToString("d MMM HH:mm", c) : l.ToString("d MMM yyyy HH:mm", c);
        return Number is { } n ? (time.Length > 0 ? $"Build {n} · {time}" : $"Build {n}") : time;
    }

    /// <summary>"Version 1.4.0 · code 52" for app builds; nothing for a website or preview.</summary>
    public string? VersionLabel
    {
        get
        {
            if (Kind is "url" or "preview" || (VersionName is null && VersionCode is null)) return null;
            var code = VersionCode is null ? "" : (Platform == "ios" || Kind == "testflight" ? $" · build {VersionCode}" : $" · code {VersionCode}");
            return VersionName is null ? code.TrimStart(' ', '·') : $"Version {VersionName}{code}";
        }
    }

    public static Delivery Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("scope") ?? "", o.Str("target") ?? "", o.Str("kind") ?? "",
        o.Str("title") ?? "", o.Str("url"), o.Long("size"), o.Str("platform"))
    {
        State = o.Str("state") ?? "ready",
        Created = Usage.Unix(o, "created"),
        Number = o.Int("number"),
        Message = o.Str("message"),
        Session = o.Text("session"),
        HasLog = o.Bool("hasLog") == true,
        Diagnosis = o.Obj("diagnosis") is { } d ? new Diagnosis(d.Str("title") ?? "", d.Str("detail") ?? "", d.Strings("fixes")) : null,
        Step = o.Str("step"),
        Fixes = o.Text("fixes"),
        VersionName = o.Text("versionName"),
        VersionCode = o.Text("versionCode"),
        Fix = o.Obj("fix") is { } f ? new BuildFix(f.Text("session") ?? "", f.Str("title"), f.Str("state") ?? "working", f.Text("next")) : null,
    };
}

public sealed record TestStatus(IReadOnlyList<TestTarget> Targets, Compatibility Compatibility, IReadOnlyList<Delivery> Deliveries)
{
    /// <summary>The computer's tools are still being looked at: nothing is ready yet; ask again in a few seconds.</summary>
    public bool Checking { get; init; }
    public string? Note { get; init; }

    public static TestStatus Parse(JsonObject o) => new(o.Objects("targets").Select(TestTarget.Parse).ToList(), Compatibility.Parse(o.Obj("compatibility")),
        o.Objects("deliveries").Select(Delivery.Parse).ToList())
    {
        Checking = o.Bool("checking") == true,
        Note = o.Str("note"),
    };
}

/// <summary><c>test.sources</c>: what a build without a session builds, and the Build sessions working in a copy of their own.</summary>
public sealed record TestSources(string LocalTitle, string? LocalBranch, bool Latest, IReadOnlyList<(string Id, string Title, string? Branch)> Sessions)
{
    /// <summary>When the engine looked this up (it reuses a look-up for 30 s); missing on older engines.</summary>
    public DateTimeOffset? Checked { get; init; }

    public static TestSources Parse(JsonObject o) => new(o.Obj("local").Str("title") ?? "The project's own copy", o.Obj("local").Str("branch"),
        o.Obj("local").Bool("latest") == true, o.Objects("sessions").Select(s => (s.Text("id") ?? "", s.Str("title") ?? "Session", s.Str("branch"))).ToList())
    {
        Checked = Usage.Unix(o, "checked"),
    };

    /// <summary>What a build is made from, in words: "the latest main", or a session and its branch ("“Dark mode” on feature/dark").</summary>
    public string ChoiceTitle(string? session)
    {
        if (session is not null && Sessions.FirstOrDefault(s => s.Id == session) is { Id.Length: > 0 } s)
            return $"“{s.Title}”" + (s.Branch is { Length: > 0 } b ? " on " + b : "");
        return LocalTitle.Length > 0 ? char.ToLowerInvariant(LocalTitle[0]) + LocalTitle[1..] : LocalTitle;
    }
}

public sealed record ReviewImage(string Title, string Path, string? Before);

public sealed record ReviewCard(
    string Id, string Scope, string Title, string Summary, string? WorkItem, string? Session, string? Factory,
    int Passed, int Failed, IReadOnlyList<string> TestLines, IReadOnlyList<ReviewImage> Images, string? Delivery, IReadOnlyList<string> Actions,
    string? Platform = null)
{
    public static ReviewCard Parse(JsonObject o)
    {
        var tests = o.Obj("tests");
        return new ReviewCard(o.Text("id") ?? "", o.Str("scope") ?? "", o.Str("title") ?? "", o.Str("summary") ?? "", o.Text("workItem"),
            o.Text("session"), o.Text("factory"), tests.Int("passed") ?? 0, tests.Int("failed") ?? 0, tests.Strings("lines"),
            o.Objects("images").Select(i => new ReviewImage(i.Str("title") ?? "", i.Str("path") ?? "", i.Str("before"))).ToList(),
            o.Text("delivery") ?? (o.Obj("delivery")?.Text("id")), o.Strings("actions"), o.Str("platform"));
    }
}

/// <summary><c>meeting.get</c>.</summary>
public sealed record MeetingInfo(string Title, string Notes, IReadOnlyList<TranscriptLine> Transcript, string? Summary, string State)
{
    public static MeetingInfo Parse(JsonObject o) => new(o.Str("title") ?? "", o.Str("notes") ?? "",
        o.Objects("transcript").Select(TranscriptLine.Parse).ToList(), o.Str("summary"), o.Str("state") ?? "live");
}

public sealed record TranscriptLine(string Time, string Speaker, string Text)
{
    public static TranscriptLine Parse(JsonObject o) => new(o.Text("time") ?? "", o.Str("speaker") ?? "", o.Str("text") ?? "");
}

/// <summary><c>meeting.mac.status</c>: the meeting the engine runs on this computer.</summary>
public sealed record HostMeetingStatus(
    string? Meeting, string Title, string Stage, bool Transcribing, int Lines, string Notes, string? Started,
    IReadOnlyList<TranscriptLine> Transcript, IReadOnlyList<EntrySummary> Proposals)
{
    public bool IsOpen => !string.IsNullOrEmpty(Meeting);

    public static HostMeetingStatus Parse(JsonObject o) => new(o.Text("meeting"), o.Str("title") ?? "", o.Str("stage") ?? "",
        o.Bool("transcribing") == true, o.Int("lines") ?? 0, o.Str("notes") ?? (string.Join("\n", o.Strings("notes"))), o.Str("started"),
        o.Objects("transcript").Select(TranscriptLine.Parse).ToList(), o.Objects("proposals").Select(EntrySummary.Parse).ToList());
}

public sealed record StartableItem(int Id, string Kind, string Title, string State, string Assignee, bool Mine, string Scope, string Sprint, string? Parent)
{
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Type { get; init; }
    /// <summary>A spike, research or analysis is investigated, not implemented: no pull request.</summary>
    public bool IsInvestigation => WorkStart.Investigates(Type ?? Kind, Title, Tags);
    public string StartTitle => IsInvestigation ? "Start…" : "Implement…";

    public static StartableItem Parse(JsonObject o) => new(o.Int("id") ?? 0, o.Str("kind") ?? "pbi", o.Str("title") ?? "", o.Str("state") ?? "",
        o.Str("assignee") ?? "", o.Bool("mine") == true, o.Str("scope") ?? "", o.Str("sprint") ?? "", o.Text("parent") ?? o.Obj("parent")?.Str("title"))
    {
        Tags = o.Strings("tags"),
        Type = o.Str("type"),
    };
}

/// <summary>Whether starting a work item means investigating it (a spike) rather than implementing it (KBCore's WorkStart).</summary>
public static class WorkStart
{
    private static readonly string[] Investigating = ["spike", "research", "investigation", "investigate", "analysis", "analyse", "analyze",
        "proof of concept", "poc", "undersøg", "undersøgelse", "afklaring", "discovery"];

    public static bool Investigates(string type, string title, IEnumerable<string>? tags = null)
    {
        if (new[] { type }.Concat(tags ?? []).Any(w => Investigating.Contains(w.Trim().ToLowerInvariant()))) return true;
        var lead = title.Trim().ToLowerInvariant().Trim('[', ']', '(', ')', '{', '}');
        foreach (var w in Investigating)
        {
            if (!lead.StartsWith(w, StringComparison.Ordinal)) continue;
            var rest = lead[w.Length..];
            if (rest.Length == 0 || !char.IsLetter(rest[0])) return true;
        }
        return false;
    }
}

/// <summary>The <c>overview</c> action's data.</summary>
public sealed record OverviewData(
    string Scope, int ProposedFacts, int FollowupsMine, int FollowupsWaiting, int WorkItems, int FactoriesRunning, int FactoryQuestions,
    IReadOnlyList<SessionInfo> SessionsWaiting)
{
    public static OverviewData Parse(JsonObject o) => new(o.Str("scope") ?? "", Count(o, "proposedFacts"), Count(o, "followupsMine"),
        Count(o, "followupsWaiting"), Count(o, "workItems"), Count(o, "factoriesRunning"), Count(o, "factoryQuestions"),
        o.Objects("sessionsWaiting").Select(SessionInfo.Parse).ToList());

    /// <summary>A count may come as a number or as the list itself.</summary>
    private static int Count(JsonObject o, string key) => o.Int(key) ?? o.Arr(key).Count;
}
