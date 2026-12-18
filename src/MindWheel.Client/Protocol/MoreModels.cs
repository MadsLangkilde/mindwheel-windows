using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

/// <summary><c>entry.get</c>'s <c>sharing</c>: private, or a copy in the project's repository and how far it got.</summary>
public sealed record EntrySharing(string State, string Title, bool Shared, bool CanChange, string? Repo)
{
    public bool CanShare => CanChange && State != "noRepository";

    public static EntrySharing? Parse(JsonObject? o) => o is null ? null
        : new(o.Str("state") ?? "private", o.Str("title") ?? "", o.Bool("shared") == true, o.Bool("canChange") == true, o.Str("repo"));
}

public sealed record SharingDefault(string Section, string Title, string Visibility)
{
    public bool Shared => Visibility == "shared";
}

/// <summary><c>sharing.defaults</c>: per kind of entry, whether new ones are private or shared.</summary>
public sealed record SharingDefaults(string? Scope, string? Repo, IReadOnlyList<SharingDefault> Defaults)
{
    public static SharingDefaults Parse(JsonObject o) => new(o.Str("scope"), o.Str("repo"),
        o.Objects("defaults").Select(d => new SharingDefault(d.Str("section") ?? "", d.Str("title") ?? d.Str("section") ?? "", d.Str("visibility") ?? "private")).ToList());
}

/// <summary>A meeting's notes and summary as <c>meetings.notes</c> lists them.</summary>
public sealed record MeetingNote(string Id, string Title, string Date, string? Start, string Scope, string Kind, string KindTitle, string Summary, string Notes, string Preview)
{
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);

    public static MeetingNote Parse(JsonObject o) => new(o.Text("id") ?? "", o.Str("title") ?? "Meeting", o.Str("date") ?? "", o.Text("start"), o.Str("scope") ?? "",
        o.Str("kind") ?? "other", o.Str("kindTitle") ?? "Other", o.Str("summary") ?? "", o.Str("notes") ?? "", o.Str("preview") ?? "");
}

public sealed record MeetingKindCount(string Key, string Title, int Count);

public sealed record MeetingNotesPage(IReadOnlyList<MeetingKindCount> Kinds, IReadOnlyList<MeetingNote> Notes, int Total)
{
    public static MeetingNotesPage Parse(JsonObject o) => new(
        o.Objects("kinds").Select(k => new MeetingKindCount(k.Str("key") ?? "", k.Str("title") ?? k.Str("key") ?? "", k.Int("count") ?? 0)).ToList(),
        o.Objects("notes").Select(MeetingNote.Parse).ToList(), o.Int("total") ?? 0);
}

public sealed record InstanceInfo(string Id, string Name, string Path, bool Exists, int Projects);

/// <summary><c>instances.list</c>: every knowledge base of the user's, one open.</summary>
public sealed record InstancesInfo(string Current, IReadOnlyList<InstanceInfo> Instances)
{
    public static InstancesInfo Parse(JsonObject o) => new(o.Text("current") ?? "main",
        o.Objects("instances").Select(i => new InstanceInfo(i.Text("id") ?? "", i.Str("name") ?? i.Text("id") ?? "", i.Str("path") ?? "", i.Bool("exists") ?? true, i.Int("projects") ?? 0)).ToList());
}

public sealed record FolderEntry(string Name, string Path, bool Repository)
{
    public static FolderEntry Parse(JsonObject o) => new(o.Str("name") ?? "", o.Str("path") ?? "", o.Bool("repository") == true);
}

/// <summary>
/// Why a board card waits for the user: a factory question, a session's question (with <see cref="Previews"/> when it
/// shows something to look at), something it was refused, or an open pull request to review (<see cref="Pr"/>).
/// </summary>
public sealed record CardWait(string Kind, string Text, IReadOnlyList<string> Options)
{
    public ChoicePreviews? Previews { get; init; }
    public CardPullRequest? Pr { get; init; }
    /// <summary>Several of <see cref="Options"/> may be picked.</summary>
    public bool Multi { get; init; }
    /// <summary>A <c>blocked</c> wait: what its session was refused.</summary>
    public IReadOnlyList<string> Denials { get; init; } = [];
    /// <summary>It asks whether to move its work item on the board (answered with <c>session.tracker</c>).</summary>
    public TrackerAsk? TrackerAsk { get; init; }

    public bool IsReview => Kind == "review";

    public static CardWait Parse(JsonObject w) => new(w.Str("kind") ?? "question", w.Str("text") ?? "", w.Strings("options"))
    {
        Previews = ChoicePreviews.Parse(w.Obj("previews")),
        Multi = w.Bool("multi") == true,
        Denials = w.Strings("denials"),
        TrackerAsk = Protocol.TrackerAsk.Parse(w.Obj("trackerAsk")),
        Pr = w.Obj("pr") is { } pr && pr.Int("number") is { } n ? new CardPullRequest(n, pr.Str("url") ?? "", pr.Str("title") ?? "") : null,
    };
}

public sealed record CardPullRequest(int Number, string Url, string Title);

public sealed record BoardCard(int WorkItem, string Title, string Scope, string Kind, string Lane, bool Bug, string? Url, string? Strategy)
{
    public string? Now { get; init; }
    public string? Session { get; init; }
    public string? SessionTitle { get; init; }
    public int Helpers { get; init; }
    public int Questions { get; init; }
    public int AnsweredForYou { get; init; }
    public bool Active { get; init; }
    public bool Busy { get; init; }
    public bool Unassigned { get; init; }
    public bool Continues { get; init; }
    /// <summary>An Up next card the user queued: it comes first.</summary>
    public bool Queued { get; init; }
    public CardWait? Waits { get; init; }
    public Landing? Landing { get; init; }
    public string? Question { get; init; }
    /// <summary>It waits in In review or Needs you and its session isn't working: the user may move it to Done by hand.</summary>
    public bool CanFinish { get; init; }
    /// <summary>
    /// What its session does: working (pulse its dot), needsYou, limit, paused, idle, stopped or done; null from engines
    /// before 2026-12-18, where <see cref="Busy"/> says whether it works.
    /// </summary>
    public string? State { get; init; }
    /// <summary>The state in a few words: "Working: Reading Login.kt", "Idle: nothing runs and nothing waits for you".</summary>
    public string? StateText { get; init; }

    /// <summary>Only a card whose session runs a turn now is working.</summary>
    public bool IsWorking => State is { } s ? s == "working" : Busy;

    public bool IsTask => Kind == "task";
    public bool IsNext => Kind == "next";
    public bool IsQueued => IsNext && Queued;
    public bool CanQueueFirst => IsNext && !Queued;
    public string Heading => $"#{WorkItem} {Title}";
    public string? QuestionsText => Questions switch { 0 => null, 1 => "1 question for you", var n => $"{n} questions for you" };

    public static BoardCard Parse(JsonObject o) => new(o.Int("workItem") ?? 0, o.Str("title") ?? "", o.Str("scope") ?? "", o.Str("kind") ?? "next",
        o.Str("lane") ?? "", o.Bool("bug") == true, o.Str("url"), o.Str("strategy"))
    {
        Now = o.Str("now"), Session = o.Text("session"), SessionTitle = o.Str("sessionTitle"), Helpers = o.Int("helpers") ?? 0,
        Questions = o.Int("questions") ?? 0, AnsweredForYou = o.Int("answeredForYou") ?? 0, Active = o.Bool("active") == true, Busy = o.Bool("busy") == true,
        Unassigned = o.Bool("unassigned") == true, Continues = o.Bool("continues") == true, Queued = o.Bool("queued") == true,
        Waits = o.Obj("waits") is { } w ? CardWait.Parse(w) : null,
        Landing = o.Obj("landing") is { } l ? Protocol.Landing.Parse(l) : null,
        Question = o.Obj("waits")?.Text("question"),
        CanFinish = o.Bool("canFinish") == true,
        State = o.Str("state"),
        StateText = o.Str("stateText") is { } t && t.Trim().Length > 0 ? t.Trim() : null,
    };
}

public sealed record BoardLane(string Id, string Title, string Caption, int Count, IReadOnlyList<BoardCard> Cards, string Empty, int More)
{
    public bool IsEmpty => Cards.Count == 0;
    public string Header => Count > 0 ? $"{Title} · {Count}" : Title;
    public string? MoreText => More > 0 ? $"and {More} more" : null;
}

/// <summary><c>factory.board</c>: five lanes, and what is in the default branch.</summary>
public sealed record FactoryBoard(Factory Factory, string Summary, string Delivers, string MainText, IReadOnlyList<BoardLane> Lanes, DateTimeOffset? Checked)
{
    public static FactoryBoard Parse(JsonObject o) => new(Factory.Parse(o.Obj("factory") ?? new JsonObject()), o.Str("summary") ?? "",
        o.Obj("rules").Str("delivers") ?? "", o.Obj("main").Str("text") ?? "",
        o.Objects("lanes").Select(l => new BoardLane(l.Str("id") ?? "", l.Str("title") ?? "", l.Str("caption") ?? "", l.Int("count") ?? 0,
            l.Objects("cards").Select(BoardCard.Parse).ToList(), l.Str("empty") ?? "", l.Int("more") ?? 0)).ToList(),
        Usage.Unix(o, "checked"));
}
