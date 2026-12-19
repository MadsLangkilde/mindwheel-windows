using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;

namespace MindWheel.ViewModels.Tests;

/// <summary>Sessions started in a terminal or Claude desktop: listed with their scope, ignored apart, carried on together or taken over.</summary>
public sealed class OutsideSessionTests
{
    private static JsonObject List() => Wire.ParseObject("""
        {"sessions":[
          {"id":"t1","title":"Fix the build","origin":"terminal","originTitle":"Terminal","scope":"app","cwd":"~/work/app","updated":1765000000,"activeNow":false,"ignored":false},
          {"id":"t2","title":"Old idea","origin":"desktop","originTitle":"Claude desktop","scope":"app","cwd":"~/work/app","updated":1765000000,"activeNow":true,"ignored":true},
          {"id":"t3","title":"Elsewhere","origin":"terminal","originTitle":"Terminal","scope":"web","cwd":"~/work/web","updated":1765000000,"activeNow":false,"ignored":false}],
         "sources":["terminal","desktop"]}
        """)!;

    [Fact]
    public async Task AScopeListsItsOwnAndTheIgnoredApart()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() }).Action("outside.list", List());
        var vm = new BuildSessionsViewModel(w.Services, "App", "app");
        await vm.LoadAsync();
        Assert.Equal("t1", Assert.Single(vm.Outside).Session.Id);
        Assert.Equal("t2", Assert.Single(vm.Ignored).Session.Id);
        Assert.StartsWith("Started in Terminal", vm.Outside[0].Subtitle);
        Assert.Equal("Ignored · 1", vm.IgnoredHeader);
    }

    [Fact]
    public async Task TheListsFilterShowsAndHidesAPlacesSessionsAsSettingsDoes()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() }).Action("outside.list", List()).Action("outside.source", new JsonObject());
        var vm = new BuildSessionsViewModel(w.Services, "App", "app");
        await vm.LoadAsync();
        Assert.True(vm.OffersSourceFilter);
        Assert.True(vm.ShowsTerminal && vm.ShowsDesktop);
        Assert.False(vm.ShowsOther);
        Assert.True(vm.HidesASource);
        Assert.Empty(w.Rpc.ActionsNamed("outside.source"));

        vm.ShowsTerminal = false;
        Assert.Empty(vm.Outside);
        var call = Assert.Single(w.Rpc.ActionsNamed("outside.source"));
        Assert.Equal("terminal", call.Str("origin"));
        Assert.False(call["shown"]?.GetValue<bool>());

        // The engine's list from before it looked again still holds the terminal's: it stays hidden.
        var stale = List();
        stale["sources"] = new JsonArray("desktop");
        w.Rpc.Action("outside.list", stale);
        await vm.LoadAsync();
        Assert.False(vm.ShowsTerminal);
        Assert.Empty(vm.Outside);
        Assert.Equal("t2", Assert.Single(vm.Ignored).Session.Id);
    }

    [Fact]
    public async Task AnOlderMacWithoutOutsideSessionsShowsNone()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() }).FailingAction("outside.list", "There's no action outside.list.");
        var vm = new BuildSessionsViewModel(w.Services, "App", "app");
        await vm.LoadAsync();
        Assert.Empty(vm.Outside);
        Assert.False(vm.HasIgnored);
        Assert.False(vm.OffersSourceFilter);
    }

    [Fact]
    public async Task WritingBelowWorksOnItTogetherAndOpensTheSession()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() }).Action("outside.list", List())
            .Action("outside.get", Wire.ParseObject("""{"session":{"id":"t1","title":"Fix the build","origin":"terminal","originTitle":"Terminal","scope":"app","cwd":"~/work/app"},"items":[{"role":"user","text":"Fix the build"},{"role":"assistant","text":"Fixed."}]}""")!)
            .Action("outside.continue", new JsonObject { ["session"] = "s9" });
        var vm = new BuildSessionsViewModel(w.Services, "App", "app");
        await vm.LoadAsync();
        await vm.OpenOutsideCommand.ExecuteAsync(vm.Outside[0]);
        var detail = Assert.IsType<OutsideSessionViewModel>(vm.OutsideDetail);
        Assert.True(vm.ShowsOutside && vm.HasDetail);
        Assert.Equal(2, detail.Lines.Count);

        detail.Draft = "Also run the tests";
        await detail.SendCommand.ExecuteAsync(null);
        var call = Assert.Single(w.Rpc.ActionsNamed("outside.continue"));
        Assert.Equal("together", call.Str("carry"));
        Assert.Equal("Also run the tests", call.Str("message"));
        Assert.Null(vm.OutsideDetail);
    }

    [Fact]
    public async Task TakingOverAndIgnoringSayWhatTheyDo()
    {
        var w = new TestWorld();
        w.Rpc.Action("outside.get", Wire.ParseObject("""{"items":[]}""")!).Action("outside.continue", new JsonObject { ["session"] = "s9" });
        var o = OutsideSession.Parse(List().Objects("sessions")[0]);
        SessionInfo? opened = null;
        var detail = new OutsideSessionViewModel(w.Services, o, s => opened = s, () => { });
        await detail.LoadAsync();
        await detail.IgnoreCommand.ExecuteAsync(null);
        Assert.True(detail.IsIgnored);
        await detail.ShowAgainCommand.ExecuteAsync(null);
        Assert.Contains(w.Rpc.ActionsNamed("outside.ignore"), p => p["ignored"]?.GetValue<bool>() == false);
        await detail.TakeOverCommand.ExecuteAsync(null);
        Assert.Equal("takeOver", w.Rpc.ActionsNamed("outside.continue").Single().Str("carry"));
        Assert.Equal("s9", opened?.Id);
        Assert.Equal("takeOver", opened?.Carry);
    }

    [Fact]
    public async Task AFolderOutsideTheProjectsIsOfferedWithTheChosenScope()
    {
        var w = new TestWorld(scope: "app");
        w.Services.Hello = new HelloInfo("MindWheel", 1, "Claude", "app", [new Scope("app", "App")], [], true, []);
        w.Rpc.On("session.get", Wire.ParseObject("""{"session":{"id":"s1","title":"Work","space":"build","state":"idle","busy":false,"foreignFolder":"~/work/other"},"count":0,"items":[]}""")!);
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        Assert.True(vm.HasForeignFolder);
        Assert.Equal("other", vm.FolderName);
        Assert.Equal("In ~/work · this session works there, and it isn't a project yet.", vm.FolderLine);
        Assert.Contains("~/work/other", vm.NeverFolderTooltip);
        Assert.Equal("Add to App", vm.AddToScopeText);
        await vm.AddFolderToScopeCommand.ExecuteAsync(null);
        var call = Assert.Single(w.Rpc.ActionsNamed("session.folder"));
        Assert.Equal("app", call.Str("include_in"));
        Assert.False(vm.HasForeignFolder);
    }
}
