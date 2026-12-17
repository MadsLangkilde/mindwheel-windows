using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>A session's <c>prURL</c>: "Open Pull Request in Browser" in its Session menu and its row's context menu.</summary>
public sealed class PullRequestLinkTests
{
    private const string Url = "https://dev.azure.com/acme/app/_git/app/pullrequest/42";

    private static SessionInfo Parse(string extra = "") =>
        SessionInfo.Parse(Wire.ParseObject($$"""{"id":"s1","title":"Review !42","space":"build","role":"solo","state":"idle","busy":false{{extra}}}""")!);

    private static JsonObject Get(string extra = "") => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Review !42","space":"build","state":"idle","busy":false{{extra}}},"count":1,
         "items":[{"role":"assistant","text":"The comments are answered."}]}
        """)!;

    [Fact]
    public void PrUrlIsReadFromTheSession()
    {
        var s = Parse($$""","prURL":"{{Url}}" """);
        Assert.Equal(Url, s.PrUrl);
        Assert.True(s.HasPrUrl);
    }

    [Theory]
    [InlineData("")]
    [InlineData(""","prURL":"" """)]
    [InlineData(""","prURL":"   " """)]
    [InlineData(""","prURL":"pullrequest/42" """)]
    [InlineData(""","prURL":"file:///etc/passwd" """)]
    [InlineData(""","prURL":"javascript:alert(1)" """)]
    [InlineData(""","prURL":42""")]
    public void OnlyAWebLinkCounts(string extra)
    {
        var s = Parse(extra);
        Assert.Null(s.PrUrl);
        Assert.False(s.HasPrUrl);
    }

    [Fact]
    public void PlainHttpAndSurroundingSpaceAreAccepted()
    {
        Assert.Equal("http://git.local/pr/7", Parse(""","prURL":"  http://git.local/pr/7 " """).PrUrl);
    }

    [Fact]
    public async Task TheSessionMenuOffersItOnlyWithALink()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Get($$""","prURL":"{{Url}}" """));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        Assert.True(vm.HasPrUrl);
        Assert.Equal(Url, vm.PrUrl);

        vm.OpenPullRequestCommand.Execute(null);
        Assert.Equal(["url:" + Url], w.Navigator.Log);

        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        w.Rpc.On("session.get", Get());
        await vm.LoadAsync();
        Assert.False(vm.HasPrUrl);
        Assert.Contains(nameof(ChatViewModel.HasPrUrl), changed);

        vm.OpenPullRequestCommand.Execute(null);
        Assert.Single(w.Navigator.Log);
    }

    [Fact]
    public void TheRowMenuOffersItOnlyWithALink()
    {
        var w = new TestWorld();
        var list = new BuildSessionsViewModel(w.Services, "Android", "android");
        var linked = new SessionRowItem(Parse($$""","prURL":"{{Url}}" """), 0, "");
        var plain = new SessionRowItem(Parse(), 0, "");
        Assert.True(linked.HasPrUrl);
        Assert.False(plain.HasPrUrl);

        list.OpenPullRequestCommand.Execute(linked);
        list.OpenPullRequestCommand.Execute(plain);
        Assert.Equal(["url:" + Url], w.Navigator.Log);
    }
}
