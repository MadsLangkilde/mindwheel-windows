using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>A session's <c>canRetry</c> and <c>connectionLost</c>: Try Again under its last error item.</summary>
public sealed class SessionRetryTests
{
    private static TestWorld World(bool feature = true)
    {
        var w = new TestWorld();
        w.Services.Hello = new HelloInfo("MindWheel", 1, "Claude", "acme", [], [], true, []) { Features = feature ? ["retry"] : [] };
        return w;
    }

    private static JsonObject Get(string flags = "") => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Login","space":"build","state":"idle","busy":false{{flags}}},"count":5,
         "items":[{"role":"user","text":"Add a login button"},{"role":"error","text":"Claude stopped: overloaded"},
                  {"role":"user","text":"Again please"},{"role":"assistant","text":"On it."},
                  {"role":"error","text":"Couldn't reach Claude"}]}
        """)!;

    private static ChatRowViewModel[] Errors(ChatViewModel vm) => vm.Rows.Where(r => r.IsError).ToArray();

    [Fact]
    public async Task TryAgainSitsUnderTheLastErrorOnlyWhileItCanBeRetried()
    {
        var w = World();
        w.Rpc.On("session.get", Get(""","canRetry":true"""));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var errors = Errors(vm);
        Assert.Equal(2, errors.Length);
        Assert.False(errors[0].ShowsRetry);
        Assert.True(errors[1].ShowsRetry);
        Assert.False(errors[1].WaitsForConnection);
        Assert.Equal("Try Again", errors[1].RetryTitle);
        Assert.True(errors[1].CanRetry);
        Assert.Equal("Send your last message again", errors[1].RetryTooltip);
        Assert.False(vm.RetryInMenu);

        w.Rpc.On("session.get", Get());
        await vm.LoadAsync();
        Assert.DoesNotContain(vm.Rows, r => r.ShowsRetry || r.WaitsForConnection);
    }

    [Fact]
    public async Task ALostConnectionSaysItCarriesOnByItself()
    {
        var w = World();
        w.Rpc.On("session.get", Get(""","connectionLost":true,"canRetry":true"""));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var last = Errors(vm)[^1];
        Assert.True(last.ShowsRetry);
        Assert.True(last.WaitsForConnection);
        Assert.Equal("Carry on where it was", last.RetryTooltip);
        Assert.False(Errors(vm)[0].WaitsForConnection);
    }

    [Fact]
    public async Task NoErrorItemMeansNoTryAgain()
    {
        var w = World();
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"s1","title":"Login","state":"idle","busy":false,"canRetry":true,"connectionLost":true},"count":1,
             "items":[{"role":"user","text":"Add a login button"}]}
            """)!);
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.DoesNotContain(vm.Rows, r => r.ShowsRetry || r.WaitsForConnection);
    }

    [Fact]
    public async Task AClickShowsAtOnceThatItTriesAgainAndTheButtonGoesWhenItIsDone()
    {
        var w = World();
        w.Rpc.On("session.get", Get(""","connectionLost":true,"canRetry":true"""));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        (bool Shows, bool Retrying, string Title, bool CanRetry)? during = null;
        w.Rpc.Action("session.retry", _ =>
        {
            var row = Errors(vm)[^1];
            during = (row.ShowsRetry, row.IsRetrying, row.RetryTitle, row.CanRetry);
            w.Rpc.On("session.get", Get());
            return new JsonObject();
        }, "Sent it again.");

        await vm.RetryCommand.ExecuteAsync(null);
        Assert.Equal((true, true, "Trying Again…", false), during);
        Assert.Equal("s1", w.Rpc.ActionsNamed("session.retry").Single().Str("id"));
        Assert.False(vm.IsRetrying);
        Assert.DoesNotContain(vm.Rows, r => r.ShowsRetry || r.IsRetrying);
        Assert.Equal(NoticeKind.Success, w.Services.Notices.Kind);
    }

    [Fact]
    public async Task WhenTryingAgainFailsTheButtonComesBack()
    {
        var w = World();
        w.Rpc.On("session.get", Get(""","canRetry":true"""));
        w.Rpc.FailingAction("session.retry", "Claude still can't be reached.");
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        await vm.RetryCommand.ExecuteAsync(null);
        var last = Errors(vm)[^1];
        Assert.True(last.ShowsRetry);
        Assert.False(last.IsRetrying);
        Assert.Equal("Try Again", last.RetryTitle);
        Assert.Equal(NoticeKind.Problem, w.Services.Notices.Kind);
        Assert.Equal("Claude still can't be reached.", w.Services.Notices.Text);
    }

    [Fact]
    public void EnginesWithoutTheRetryFeatureKeepItInTheSessionMenu()
    {
        Assert.True(new ChatViewModel(World(feature: false).Services, "s1").RetryInMenu);
        Assert.False(new ChatViewModel(World().Services, "s1").RetryInMenu);
    }
}
