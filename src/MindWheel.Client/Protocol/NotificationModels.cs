using System.Globalization;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

// MindWheel's own notifications (remote-api.md "Notifications"): notifications.rules for Settings → Notifications.

/// <summary>A kind of notification: on or off, with a line under it in Settings.</summary>
public sealed record NotificationKindInfo(string Id, string Title, string Detail, bool On, bool DefaultOn)
{
    public static NotificationKindInfo? Parse(JsonObject o) =>
        o.Str("id") is { Length: > 0 } id
            ? new(id, o.Str("title") ?? id, o.Str("detail") ?? "", o.Bool("on") ?? o.Bool("defaultOn") ?? false, o.Bool("defaultOn") ?? false)
            : null;
}

/// <summary>A project that can be muted.</summary>
public sealed record NotificationProject(string Scope, string Title);

/// <summary><c>notifications.rules</c>'s data: which kinds, only while MindWheel isn't in front, at most one per session in a while, quiet hours and muted projects.</summary>
public sealed record NotificationRules(
    IReadOnlyList<NotificationKindInfo> Kinds, bool OnlyInBackground, int PerSessionMinutes, IReadOnlyList<int> MinuteChoices,
    bool QuietHours, TimeSpan QuietFrom, TimeSpan QuietTo, IReadOnlyList<string> MutedScopes, IReadOnlyList<NotificationProject> Projects,
    bool Available)
{
    public static readonly IReadOnlyList<int> StandardMinutes = [0, 5, 10, 15, 30, 60];

    /// <summary>The engine answered with rules; an engine from before them answers without <c>kinds</c>.</summary>
    public bool IsKnown => Kinds.Count > 0;

    public static NotificationRules Parse(JsonObject o)
    {
        var choices = o.Arr("minuteChoices").Select(n => n is JsonValue v && v.TryGetValue<double>(out var d) ? (int?)d : null).OfType<int>().ToList();
        return new(
            o.Objects("kinds").Select(NotificationKindInfo.Parse).OfType<NotificationKindInfo>().ToList(),
            o.Bool("onlyInBackground") ?? true,
            Math.Max(0, o.Int("perSessionMinutes") ?? 10),
            choices.Count > 0 ? choices : StandardMinutes,
            o.Bool("quietHours") ?? false,
            Clock(o.Str("quietFrom")) ?? TimeSpan.FromHours(22),
            Clock(o.Str("quietTo")) ?? TimeSpan.FromHours(7),
            o.Strings("mutedScopes"),
            o.Objects("projects").Select(p => p.Str("scope") is { Length: > 0 } s ? new NotificationProject(s, p.Str("title") ?? s) : null)
                .OfType<NotificationProject>().ToList(),
            o.Bool("available") ?? true);
    }

    /// <summary>"22:00" → 22 h; null when it isn't a time of day.</summary>
    public static TimeSpan? Clock(string? text)
    {
        if (text is null) return null;
        var parts = text.Trim().Split(':');
        if (parts.Length != 2 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h)
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || h is < 0 or > 23 || m is < 0 or > 59) return null;
        return new TimeSpan(h, m, 0);
    }

    /// <summary>A time of day as the engine takes it: "07:00".</summary>
    public static string Clock(TimeSpan t) => FormattableString.Invariant($"{t.Hours:00}:{t.Minutes:00}");

    /// <summary>The picker's choices, with the current value among them even when it isn't one of the engine's.</summary>
    public static IReadOnlyList<int> ChoicesIncluding(IReadOnlyList<int> choices, int current) =>
        choices.Contains(current) ? choices : choices.Append(current).Order().ToList();

    public static string MinutesTitle(int minutes) => minutes switch
    {
        0 => "No limit",
        60 => "Every hour",
        1 => "Every minute",
        _ => $"Every {minutes} minutes",
    };
}
