using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MindWheel.Client.Protocol;

namespace MindWheel.ViewModels.Infrastructure;

public sealed record UsageWindowRow(string Title, string Percent, double Value, bool Warning, string Resets);

/// <summary>
/// The toolbar's usage button, its popup and the limit banner across every screen. While a limit holds, every
/// message box is locked and the text stays in it.
/// </summary>
public sealed partial class UsageState : ObservableObject
{
    [ObservableProperty] private Usage _usage = Usage.None;

    public bool Limited => Usage.Limited;

    /// <summary>"Limit reached", the fullest window's percentage, or "Usage".</summary>
    public string ButtonLabel => Usage.Limited ? "Limit reached"
        : Usage.Windows.Where(w => w.Percent is not null).Select(w => w.Percent!.Value).DefaultIfEmpty(-1).Max() is var p and >= 0 ? $"{Math.Round(p):0}%" : "Usage";

    public string Title => $"{Usage.Brain} usage";
    public string Tooltip => $"How much of {Usage.Brain}'s usage limits is used";

    public string? Banner => Usage.Banner;
    public bool ShowsBanner => Usage.Limited;

    public IReadOnlyList<UsageWindowRow> Windows => Usage.Windows.Select(w => new UsageWindowRow(
        w.Title, w.Percent is { } p ? $"{Math.Round(p):0}%" : "–", Math.Clamp(w.Percent ?? 0, 0, 100), w.Warning || (w.Percent ?? 0) >= 90,
        w.ResetsAt is { } r ? "Resets " + When(r, DateTimeOffset.Now) : "")).ToList();

    public string Footer => Usage.Checked is { } c
        ? $"As {Usage.Brain} reported it at {When(c, DateTimeOffset.Now)}, with its last turn."
        : $"Nothing reported yet: it shows after {Usage.Brain}'s next turn in any session.";

    /// <summary>Above a locked message box.</summary>
    public string ComposerLine(bool stoppedHere)
    {
        var limit = string.IsNullOrWhiteSpace(Usage.Limit?.Title) ? "limit" : Usage.Limit!.Title;
        var when = Usage.Limit?.ResetsAt ?? Usage.Limit?.ResumeAt;
        var line = when is { } w ? $"You can send again when {Usage.Brain}'s {limit} resets at {When(w, DateTimeOffset.Now)}." : Banner ?? "";
        return stoppedHere ? line + " This session carries on by itself then." : line;
    }

    partial void OnUsageChanged(Usage value)
    {
        foreach (var n in new[] { nameof(Limited), nameof(ButtonLabel), nameof(Title), nameof(Tooltip), nameof(Banner), nameof(ShowsBanner), nameof(Windows), nameof(Footer) })
            OnPropertyChanged(n);
    }

    /// <summary>"14:05" today, "Tue 14:05" within six days, else "9 Dec 14:05" (KBCore's ClaudeLimit.when).</summary>
    public static string When(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        var today = now.ToLocalTime().Date;
        var c = CultureInfo.GetCultureInfo("en-GB");
        if (local.Date == today) return local.ToString("HH:mm", c);
        if (Math.Abs((local.Date - today).TotalDays) < 6) return local.ToString("ddd HH:mm", c);
        return local.ToString("d MMM HH:mm", c);
    }
}
