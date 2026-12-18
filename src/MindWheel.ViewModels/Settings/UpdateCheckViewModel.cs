using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

/// <summary>
/// Looks for a newer MindWheel for Windows in the release feed: at launch quietly (a skipped version stays quiet),
/// and from Settings with an answer either way. With an <see cref="AppUpdater"/>, Update and Restart downloads it,
/// checks it and installs it; its progress shows in the same bar, also for an update a phone started.
/// </summary>
public sealed partial class UpdateCheckViewModel : ObservableObject
{
    public const string Platform = "windows";

    private readonly AppServices services;
    private readonly string? runningVersion;
    private readonly Func<Uri, string, CancellationToken, Task<string>> fetch;
    private readonly AppUpdater? updater;

    public UpdateCheckViewModel(AppServices services, string? runningVersion, Func<Uri, string, CancellationToken, Task<string>> fetch, AppUpdater? updater = null)
    {
        this.services = services;
        this.runningVersion = runningVersion;
        this.fetch = fetch;
        this.updater = updater;
        if (updater is not null) updater.Progress += p => services.Ui.Post(() => Show(p));
    }

    [ObservableProperty] private ReleaseFeed.Release? _offer;
    [ObservableProperty] private string? _downloadUrl;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private string? _skipped;
    /// <summary>The running update's last step; null when none runs.</summary>
    [ObservableProperty] private UpdateProgress? _progress;
    /// <summary>Why the last update didn't go through, until Try Again or Later.</summary>
    [ObservableProperty] private string? _failure;

    public bool HasOffer => Offer is not null;
    public string OfferTitle => Offer is { } r ? $"MindWheel {r.Version} is available" : "";
    public string RunningText => $"You have {runningVersion ?? "a build without a version"}.";
    public IReadOnlyList<string> Notes => Offer?.Notes ?? [];

    /// <summary>The bar under the toolbar shows: an offer, an update running, or why one failed.</summary>
    public bool IsShown => HasOffer || IsUpdating || HasFailure;
    public bool IsUpdating => Progress is { IsFailed: false };
    public bool HasFailure => Failure is not null;
    /// <summary>The offer's buttons: not while an update runs or after one failed.</summary>
    public bool ShowsOfferButtons => HasOffer && !IsUpdating && !HasFailure;
    /// <summary>This copy can download, check and install the offer itself.</summary>
    public bool CanUpdateInPlace => updater is not null && Offer is not null && updater.CannotInstall(Offer) is null;
    /// <summary>Why it can't (a development build, no download it can check): Download opens it in the browser instead.</summary>
    public string? CannotUpdateText => updater is not null && Offer is not null ? updater.CannotInstall(Offer) : null;
    public string BarTitle => IsUpdating ? $"Updating MindWheel to {Progress!.Version}" : HasFailure ? "MindWheel wasn't updated" : OfferTitle;
    public string BarMessage => IsUpdating ? Progress!.Message
        : HasFailure ? Failure!
        : string.Join("\n", new[] { RunningText }.Concat(Notes).Concat(CannotUpdateText is { } why ? [why] : []));
    public bool ProgressIndeterminate => Progress?.Fraction is null;
    public double ProgressPercent => (Progress?.Fraction ?? 0) * 100;
    public const string UpdateTitle = "Update and Restart";
    public const string UpdateTooltip = "Downloads it, checks it is the right file, installs it and opens MindWheel again";

    partial void OnOfferChanged(ReleaseFeed.Release? value) => Changed();
    partial void OnProgressChanged(UpdateProgress? value) => Changed();
    partial void OnFailureChanged(string? value) => Changed();

    private void Changed()
    {
        foreach (var n in new[] { nameof(HasOffer), nameof(OfferTitle), nameof(Notes), nameof(IsShown), nameof(IsUpdating), nameof(HasFailure),
                     nameof(ShowsOfferButtons), nameof(CanUpdateInPlace), nameof(CannotUpdateText), nameof(BarTitle), nameof(BarMessage),
                     nameof(ProgressIndeterminate), nameof(ProgressPercent) })
            OnPropertyChanged(n);
    }

    /// <summary>A step of an update, started here or from a phone.</summary>
    public void Show(UpdateProgress p)
    {
        if (p.IsFailed)
        {
            Progress = null;
            Failure = p.Message;
        }
        else
        {
            Failure = null;
            Progress = p;
        }
    }

    /// <summary>Downloads the offer, checks it, installs it and restarts MindWheel; each step shows in the bar.</summary>
    [RelayCommand]
    private void UpdateAndRestart()
    {
        if (updater is null || Offer is not { } offer || IsUpdating) return;
        Failure = null;
        if (!updater.Install(offer)) services.Notices.Show("MindWheel is being updated already.");
    }

    /// <summary>After a failed update: look again, and offer it again when it is still the newest.</summary>
    [RelayCommand]
    private async Task TryAgainAsync()
    {
        Failure = null;
        await CheckAsync(quiet: false);
    }

    /// <summary>Checks; <paramref name="quiet"/> (at launch) says nothing when there is nothing new or it fails.</summary>
    public async Task CheckAsync(bool quiet, CancellationToken ct = default)
    {
        if (AppVersion.Parse(runningVersion) is not { } running)
        {
            if (!quiet) services.Notices.Show("This build of MindWheel has no version number to compare.", NoticeKind.Problem);
            return;
        }
        IsChecking = true;
        try
        {
            var feed = ReleaseFeed.Parse(await fetch(ReleaseFeed.FeedUrl, ReleaseFeed.UserAgent(runningVersion), ct));
            var newer = feed.Newer(Platform, running);
            if (newer.Count == 0)
            {
                Offer = null;
                if (!quiet) services.Notices.Show($"MindWheel {runningVersion} is the newest version.", NoticeKind.Success);
                return;
            }
            var newest = newer[0];
            if (quiet && AppVersion.Parse(Skipped) is { } s && s.Equals(AppVersion.Parse(newest.Version))) return;
            DownloadUrl = newest.Platforms[Platform].Url ?? feed.Page ?? ReleaseFeed.ProductPage;
            Offer = newest;
        }
        catch (Exception e)
        {
            if (!quiet) services.Notices.Show(ReleaseFeed.FailureMessage(e), NoticeKind.Problem);
        }
        finally
        {
            IsChecking = false;
        }
    }

    [RelayCommand] private Task CheckNowAsync() => CheckAsync(quiet: false);

    [RelayCommand]
    private void Download()
    {
        if (DownloadUrl is { } url) services.Navigator.OpenUrl(url);
        Offer = null;
    }

    [RelayCommand]
    private void Skip()
    {
        Skipped = Offer?.Version;
        Offer = null;
    }

    [RelayCommand]
    private void Later()
    {
        Failure = null;
        Offer = null;
    }
}
