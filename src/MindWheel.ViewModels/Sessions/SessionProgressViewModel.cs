using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Protocol;

namespace MindWheel.ViewModels.Sessions;

public enum ProgressStepState { Done, Current, Later }

/// <summary>One step of a session's progress: a dot in the line and a row in the opened list.</summary>
public sealed partial class ProgressStepViewModel : ObservableObject
{
    [ObservableProperty] private string _title = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsCurrent), nameof(IsAccent), nameof(DotWidth), nameof(DotOpacity), nameof(Glyph))]
    private ProgressStepState _state;

    public bool IsCurrent => State == ProgressStepState.Current;
    /// <summary>Done and current steps are in the accent colour; later ones grey.</summary>
    public bool IsAccent => State != ProgressStepState.Later;
    public double DotWidth => IsCurrent ? 14 : 6;
    public double DotOpacity => State switch
    {
        ProgressStepState.Current => 1,
        ProgressStepState.Done => 0.55,
        _ => 0.45,
    };
    /// <summary>Segoe Fluent Icons: a filled check, a ringed dot, an empty ring.</summary>
    public string Glyph => State switch
    {
        ProgressStepState.Done => "",
        ProgressStepState.Current => "",
        _ => "",
    };
}

/// <summary>
/// Where a session is in its work, as one quiet line at the top of the session: a dot per step, "Step 2 of 6 · …", and
/// what it does now and next. A click shows every step. It changes in place and never goes into the conversation.
/// </summary>
public sealed partial class SessionProgressViewModel : ObservableObject
{
    public ObservableCollection<ProgressStepViewModel> Steps { get; } = [];

    [ObservableProperty] private bool _isShown;
    [ObservableProperty] private string _headline = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDetail))] private string _detail = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ToggleTip), nameof(Chevron))] private bool _isExpanded;

    public bool HasDetail => Detail.Length > 0;
    public string ToggleTip => IsExpanded ? "Hide the steps" : "Show every step";
    public string Chevron => IsExpanded ? "" : "";

    [RelayCommand] private void Toggle() => IsExpanded = !IsExpanded;

    public void Update(SessionProgress? progress, bool working)
    {
        if (progress is null)
        {
            IsShown = false;
            IsExpanded = false;
            Steps.Clear();
            Headline = Detail = "";
            return;
        }
        while (Steps.Count > progress.Steps.Count) Steps.RemoveAt(Steps.Count - 1);
        while (Steps.Count < progress.Steps.Count) Steps.Add(new ProgressStepViewModel());
        for (var i = 0; i < Steps.Count; i++)
        {
            Steps[i].Title = progress.Steps[i];
            Steps[i].State = StateOf(progress, i);
        }
        Headline = HeadlineOf(progress);
        Detail = DetailOf(progress, working);
        IsShown = true;
    }

    /// <summary>"Step 2 of 6 · Write the tests", or "Done · 6 steps".</summary>
    public static string HeadlineOf(SessionProgress p) =>
        p.Done ? $"Done · {p.Steps.Count} steps" : p.Position + (p.CurrentTitle is { } t ? " · " + t : "");

    /// <summary>"Now: … · Next: …" (<c>Last:</c> while it isn't working); nothing once it is done.</summary>
    public static string DetailOf(SessionProgress p, bool working)
    {
        if (p.Done) return "";
        var parts = new List<string>();
        if (p.Now.Length > 0) parts.Add((working ? "Now: " : "Last: ") + p.Now);
        if (p.Next is { } next) parts.Add("Next: " + next);
        return string.Join(" · ", parts);
    }

    public static ProgressStepState StateOf(SessionProgress p, int index) =>
        p.Done || index < p.Current ? ProgressStepState.Done
        : index == p.Current ? ProgressStepState.Current
        : ProgressStepState.Later;
}
