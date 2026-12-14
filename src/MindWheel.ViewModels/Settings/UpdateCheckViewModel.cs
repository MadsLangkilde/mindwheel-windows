using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Infrastructure;

namespace MindWheel.ViewModels.Settings;

/// <summary>
/// Looks for a newer MindWheel for Windows in the release feed: at launch quietly (a skipped version stays quiet),
/// and from Settings with an answer either way.
/// </summary>
public sealed partial class UpdateCheckViewModel(AppServices services, string? runningVersion, Func<Uri, string, CancellationToken, Task<string>> fetch) : ObservableObject
{
    public const string Platform = "windows";

    [ObservableProperty] private ReleaseFeed.Release? _offer;
    [ObservableProperty] private string? _downloadUrl;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private string? _skipped;

    public bool HasOffer => Offer is not null;
    public string OfferTitle => Offer is { } r ? $"MindWheel {r.Version} is available" : "";
    public string RunningText => $"You have {runningVersion ?? "a build without a version"}.";
    public IReadOnlyList<string> Notes => Offer?.Notes ?? [];

    partial void OnOfferChanged(ReleaseFeed.Release? value)
    {
        OnPropertyChanged(nameof(HasOffer));
        OnPropertyChanged(nameof(OfferTitle));
        OnPropertyChanged(nameof(Notes));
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

    [RelayCommand] private void Later() => Offer = null;
}
