using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>A session whose work is done and only waits to be archived says so, instead of "Needs you".</summary>
public sealed class CanArchiveTests
{
    private static SessionInfo Parse(string json) => SessionInfo.Parse(Wire.ParseObject(json)!);

    [Fact]
    public void ASessionThatOnlyWaitsToBeArchivedCanBeArchived()
    {
        var s = Parse("""{"id":"s1","title":"Done","space":"build","role":"solo","state":"waiting","busy":false,"updated":0,"count":2,"needsYou":false,"offersArchive":true}""");
        var row = new SessionRowItem(s, 0, SessionListViewModel.Subtitle(s, DateTimeOffset.Now));
        Assert.False(row.NeedsYou);
        Assert.True(row.OffersArchive);
        Assert.StartsWith("Can be archived", row.Subtitle);
    }

    [Fact]
    public void AnOlderMacStillMarksItNeedsYou()
    {
        var s = Parse("""{"id":"s1","title":"Done","space":"build","role":"solo","state":"waiting","busy":false,"updated":0,"count":2,"needsYou":true,"offersArchive":true}""");
        var row = new SessionRowItem(s, 0, SessionListViewModel.Subtitle(s, DateTimeOffset.Now));
        Assert.True(row.NeedsYou);
        Assert.StartsWith("Needs you", row.Subtitle);
    }
}
