using System.Globalization;

namespace MindWheel.Client.Structure;

/// <summary>A day or a period of days (ISO dates), picked by clicking days (KBCore's DayRange).</summary>
public sealed record DayRange
{
    public DayRange(string from, string to)
    {
        From = string.CompareOrdinal(from, to) <= 0 ? from : to;
        To = string.CompareOrdinal(from, to) <= 0 ? to : from;
    }

    public DayRange(string day) : this(day, day) { }

    public string From { get; }
    public string To { get; }
    public bool IsDay => From == To;

    public bool Contains(string date)
    {
        var day = date.Length >= 10 ? date[..10] : date;
        return DateOnly.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            && string.CompareOrdinal(day, From) >= 0 && string.CompareOrdinal(day, To) <= 0;
    }

    /// <summary>A click on a day: a second day makes a period; a click after a period starts again.</summary>
    public static DayRange Tapping(string day, DayRange? current) =>
        current is null || !current.IsDay || current.From == day ? new DayRange(day) : new DayRange(current.From, day);

    /// <summary>What to say under the calendar after a click.</summary>
    public static string Hint(DayRange? current) => current is null ? "Click a day, then another day for a period."
        : current.IsDay ? "Click another day for a period." : "Click a day to start again.";

    /// <summary>Monday to Sunday of the week <paramref name="today"/> is in.</summary>
    public static DayRange ThisWeek(DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        return new DayRange(Iso(monday), Iso(monday.AddDays(6)));
    }

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>"Mon 7 Dec" or "Mon 7 Dec – Fri 11 Dec"; another year shows its year.</summary>
    public string Title(DateOnly today) => IsDay ? Label(From, today) : $"{Label(From, today)} – {Label(To, today)}";

    public static string Label(string iso, DateOnly today)
    {
        if (!DateOnly.TryParseExact(iso.Length >= 10 ? iso[..10] : iso, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return iso;
        return d.ToString(d.Year == today.Year ? "ddd d MMM" : "ddd d MMM yyyy", CultureInfo.InvariantCulture);
    }
}
