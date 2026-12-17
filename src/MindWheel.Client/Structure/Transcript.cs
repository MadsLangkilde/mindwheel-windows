using System.Globalization;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Structure;

public enum TranscriptSide { User, Reply, Other }

/// <summary>A day heading above an item and a time under it (KBCore's TranscriptTimes).</summary>
public sealed record TranscriptMark(string? Day, string? Time);

public static class TranscriptTimes
{
    /// <summary>A day heading where a new day starts; a time when the side or the minute changes. Steps and status lines get no time.</summary>
    public static IReadOnlyList<TranscriptMark> Marks(IReadOnlyList<(DateTimeOffset? At, TranscriptSide Side)> entries, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        zone ??= TimeZoneInfo.Local;
        DateTime? lastDay = null;
        (TranscriptSide Side, DateTime Minute)? lastShown = null;
        var out_ = new List<TranscriptMark>(entries.Count);
        foreach (var (at, side) in entries)
        {
            if (at is null)
            {
                out_.Add(new TranscriptMark(null, null));
                continue;
            }
            var local = TimeZoneInfo.ConvertTime(at.Value, zone).DateTime;
            string? day = null, time = null;
            if (local.Date != lastDay)
            {
                day = DayTitle(local, TimeZoneInfo.ConvertTime(now, zone).DateTime);
                lastDay = local.Date;
                lastShown = null;
            }
            if (side != TranscriptSide.Other)
            {
                var minute = new DateTime(local.Year, local.Month, local.Day, local.Hour, local.Minute, 0);
                if (lastShown is not { } l || l.Side != side || l.Minute != minute)
                {
                    time = local.ToString("HH:mm", CultureInfo.InvariantCulture);
                    lastShown = (side, minute);
                }
            }
            out_.Add(new TranscriptMark(day, time));
        }
        return out_;
    }

    /// <summary>"Today", "Yesterday", the weekday within the past week, else the date (with the year when it isn't this year).</summary>
    public static string DayTitle(DateTime day, DateTime now)
    {
        var daysAgo = (now.Date - day.Date).Days;
        if (daysAgo == 0) return "Today";
        if (daysAgo == 1) return "Yesterday";
        if (daysAgo is > 1 and < 7) return day.ToString("dddd", CultureInfo.CurrentCulture);
        return day.Year == now.Year ? day.ToString("d MMMM", CultureInfo.CurrentCulture) : day.ToString("d MMMM yyyy", CultureInfo.CurrentCulture);
    }
}

/// <summary>A step Claude took: <c>tool\tsummary[\tcommand]</c>.</summary>
public sealed record ToolStep(string Tool, string Summary, string? Command)
{
    public static ToolStep Parse(string line)
    {
        var parts = line.Split('\t');
        return new ToolStep(parts[0], parts.Length > 1 ? parts[1] : "", parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null);
    }
}

/// <summary>
/// One row of a session's conversation as the Mac draws it: a message (the user's on the right, Claude's and
/// everyone else's on the left), consecutive tool steps folded into one row, a status line, or where a usage limit
/// stopped it.
/// </summary>
public sealed record TranscriptRow(int Index, string Kind, string Role, string Text)
{
    public ChatSender? From { get; init; }
    public bool Spoken { get; init; }
    public bool Pending { get; init; }
    public IReadOnlyList<ToolStep> Steps { get; init; } = [];
    /// <summary>The options a later message of the user's picked from this reply.</summary>
    public IReadOnlySet<string> Picks { get; init; } = new HashSet<string>();
    /// <summary>The reply's options as plain lines, when the reply is history (no buttons).</summary>
    public IReadOnlyList<string> Options { get; init; } = [];
    public ChoicePreviews? Previews { get; init; }
    /// <summary>Pages the reply asks the user to open and share (its <c>```capture</c> blocks).</summary>
    public IReadOnlyList<string> Captures { get; init; } = [];
    /// <summary>A question the user dismissed: <see cref="Text"/> is its condensed form.</summary>
    public bool Dismissed { get; init; }
    public string? Day { get; init; }
    public string? Time { get; init; }

    /// <summary>The user's own: typed here, or written where a shared session was started (<c>outside</c>).</summary>
    public bool IsUser => Role == "user" && (From is null || From.IsOutside);
    /// <summary>Where the user wrote it when it wasn't here: "Terminal", "Claude desktop".</summary>
    public string? WrittenElsewhere => From is { IsOutside: true } f ? f.Name : null;
    public bool IsSteps => Kind == "steps";

    public string StepsTitle => Steps.Count == 1 ? Steps[0].Tool + (Steps[0].Summary.Length > 0 ? " · " + Steps[0].Summary : "") : $"{Steps.Count} steps";
}

/// <summary>The reply at <see cref="Index"/> in the session's items asks the user; its <see cref="Choices"/> are buttons on it.</summary>
public sealed record WaitingQuestion(int Index, ChatItem Reply, TrailingChoices Choices);

public static class TranscriptRows
{
    /// <summary>
    /// The rows of <paramref name="items"/>: tool items folded together, user messages that only answered a reply's
    /// choices left out and shown as picks on that reply, choices, previews and capture blocks taken out of replies.
    /// </summary>
    public static IReadOnlyList<TranscriptRow> Build(IReadOnlyList<ChatItem> items, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var picks = new Dictionary<int, IReadOnlySet<string>>();
        var answers = new HashSet<int>();
        int? reply = null;
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Role == "assistant" && it.From is null) reply = it.Dismissed ? null : i;
            else if (it.Role == "user" && it.From is null)
            {
                if (reply is { } r && ChoiceBlocks.Picked(it.Text, items[r].Text) is { } p)
                {
                    picks[r] = p;
                    answers.Add(i);
                }
                reply = null;
            }
        }

        var rows = new List<TranscriptRow>();
        var steps = new List<ToolStep>();
        var stepsAt = -1;
        void FlushSteps()
        {
            if (steps.Count == 0) return;
            rows.Add(new TranscriptRow(stepsAt, "steps", "tool", "") { Steps = steps.ToList() });
            steps.Clear();
        }
        for (var i = 0; i < items.Count; i++)
        {
            var it = items[i];
            if (it.Role == "tool")
            {
                if (steps.Count == 0) stepsAt = i;
                steps.Add(ToolStep.Parse(it.Text));
                continue;
            }
            FlushSteps();
            if (answers.Contains(i)) continue;
            var kind = it.Role switch { "status" => "status", "limit" => "limit", "error" => "error", _ => "message" };
            var dismissed = it.Role == "assistant" && it.Dismissed;
            var shown = dismissed ? DismissedQuestion.Condensed(it.Shown) : it.Role == "assistant" ? ChoiceBlocks.WithoutBlocks(it.Shown) : it.Shown;
            var options = it.Role == "assistant" && !dismissed ? ChoiceBlocks.Trailing(it.Text)?.Options.Select(ChoiceBlocks.Label).ToList() ?? [] : [];
            rows.Add(new TranscriptRow(i, kind, it.Role, shown)
            {
                From = it.From, Spoken = it.Spoken, Pending = it.Pending, Previews = dismissed ? null : it.Previews, Options = options, Dismissed = dismissed,
                Picks = picks.TryGetValue(i, out var p) ? p : new HashSet<string>(),
                Captures = it.Role == "assistant" && !dismissed && it.From is null ? ChoiceBlocks.Captures(it.Text) : [],
            });
        }
        FlushSteps();

        var marks = TranscriptTimes.Marks(rows.Select(r => (r.Kind == "steps" ? null : items[r.Index].At,
            r.Kind is "steps" or "status" ? TranscriptSide.Other : r.IsUser ? TranscriptSide.User : TranscriptSide.Reply)).ToList(), now, zone);
        return rows.Select((r, n) => r with { Day = marks[n].Day, Time = marks[n].Time }).ToList();
    }

    /// <summary>
    /// The question the session waits on: the reply its <c>asking</c> names, whose options are buttons on that reply.
    /// It can be an earlier reply than the last (Claude went on by itself after asking) and stays answerable while
    /// Claude works; the answer then waits for the turn to end. No <c>asking</c>, or a message to Claude since (one
    /// just sent, before the session catches up), or a question it put to the overview session instead: none.
    /// </summary>
    public static WaitingQuestion? OpenQuestion(IReadOnlyList<ChatItem> items, SessionInfo? session)
    {
        if (session is not { Asking: { } at, QuestionLeftBehind: false, Asks: null } || at < 0 || at >= items.Count) return null;
        var reply = items[at];
        if (reply.Role != "assistant" || reply.From is not null || reply.Dismissed) return null;
        for (var i = at + 1; i < items.Count; i++)
            if (items[i].Role is "user" or "error") return null;
        return ChoiceBlocks.Trailing(reply.Text) is { } choices ? new WaitingQuestion(at, reply, choices) : null;
    }

    /// <summary>Whether a reply can go now: always while it waits, and while Claude works only to answer its question.</summary>
    public static bool CanAnswer(bool busy, WaitingQuestion? question) => !busy || question is not null;

    /// <summary>Indices of rows whose text holds <paramref name="query"/>, for in-session search.</summary>
    public static IReadOnlyList<int> Find(IReadOnlyList<TranscriptRow> rows, string query)
    {
        var q = query.Trim();
        if (q.Length == 0) return [];
        return rows.Select((r, n) => (r, n))
            .Where(x => x.r.Text.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                || x.r.Steps.Any(s => s.Summary.Contains(q, StringComparison.CurrentCultureIgnoreCase) || (s.Command?.Contains(q, StringComparison.CurrentCultureIgnoreCase) ?? false)))
            .Select(x => x.n).ToList();
    }
}
