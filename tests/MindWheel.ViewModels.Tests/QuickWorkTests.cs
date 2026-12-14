using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>New Tasks without a session, queueing on the board, and screens that show what they had when opened again.</summary>
public sealed class QuickWorkTests
{
    private static TestWorld World(bool quickWork = true)
    {
        var w = new TestWorld("android");
        w.Services.Hello = new HelloInfo("MindWheel", 1, "Claude", "android",
            [new Scope("acme", "Acme Go", "acme", "Acme Go", true), new Scope("android", "Android", "acme", "Acme Go")], [], true, [])
        { Features = quickWork ? ["quickWork"] : [] };
        return w;
    }

    private static JsonObject Factories(string status = "stopped") => Wire.ParseObject($$"""
        {"factories":[{"id":"f1","name":"Bugs","status":"{{status}}","scopes":["android"],"tasks":[],"questions":[]}]}
        """)!;

    [Fact]
    public async Task NewTasksGoStraightIntoTheTrackerAndBack()
    {
        var w = World();
        w.Rpc.Action("factories.status", Factories());
        w.Rpc.On("work.create", Wire.ParseObject("""
            {"created":[{"id":101,"title":"Crash on start"}],"failed":[],"queuedIn":"Bugs","started":true,"text":"Created 1 task (#101), queued in Bugs, and started it."}
            """)!);
        var vm = new NewTasksViewModel(w.Services);
        await vm.LoadAsync();

        Assert.Equal("android", vm.Project);
        Assert.Equal("android", w.Rpc.ActionsNamed("factories.status").Single().Str("scope"));
        Assert.Equal(["Acme Go", "Acme Go · Android"], vm.Projects.Select(p => p.Title));
        Assert.True(vm.Projects.Single(p => p.Id == "android").Selected);
        Assert.Equal(["Don't queue", "Bugs"], vm.Factories.Select(f => f.Title));
        Assert.True(vm.Factories[0].Selected);
        Assert.False(vm.CanCreate);
        Assert.False(vm.ShowsStart);

        vm.Text = "- Crash on start\n\n";
        Assert.True(vm.ShowsDescription);
        Assert.Equal("Create Task", vm.CreateTitle);
        vm.Description = "It crashes when offline.";
        vm.PickKindCommand.Execute(vm.Kinds.Single(k => k.Title == "Bug"));
        Assert.True(vm.Kinds.Single(k => k.Id == "bug").Selected);
        vm.PickFactoryCommand.Execute(vm.Factories.Single(f => f.Id == "f1"));
        Assert.True(vm.ShowsStart);
        Assert.Equal("Start Bugs", vm.StartTitle);
        Assert.True(vm.Start);

        await vm.CreateCommand.ExecuteAsync(null);
        var p = w.Rpc.CallsTo("work.create").Single();
        Assert.Equal(("android", "bug", "It crashes when offline.", "f1", true), (p.Str("scope"), p.Str("kind"), p.Str("description"), p.Str("factory"), p.Bool("start")));
        Assert.Equal(["Crash on start"], p.Strings("titles"));
        Assert.Equal("back", w.Navigator.Log.Last());
        Assert.Equal("Created 1 task (#101), queued in Bugs, and started it.", w.Services.Notices.Text);
        Assert.Equal(NoticeKind.Success, w.Services.Notices.Kind);
    }

    [Fact]
    public async Task SeveralLinesAreSeveralTasksAndOnesThatFailStayToTryAgain()
    {
        var w = World();
        w.Rpc.Action("factories.status", Factories("running"));
        w.Rpc.On("work.create", Wire.ParseObject("""
            {"created":[{"id":101,"title":"A"}],"failed":[{"title":"B","error":"No tracker."}],"started":false,"text":"Created 1 task (#101). Couldn't create “B”: No tracker."}
            """)!);
        var vm = new NewTasksViewModel(w.Services);
        await vm.LoadAsync();
        vm.Text = "A\nB";
        vm.Description = "dropped";
        Assert.False(vm.ShowsDescription);
        Assert.Equal("Create 2 Tasks", vm.CreateTitle);
        vm.PickFactoryCommand.Execute(vm.Factories.Single(f => f.Id == "f1"));
        Assert.False(vm.ShowsStart);

        await vm.CreateCommand.ExecuteAsync(null);
        var p = w.Rpc.CallsTo("work.create").Single();
        Assert.Equal(["A", "B"], p.Strings("titles"));
        Assert.Equal("pbi", p.Str("kind"));
        Assert.False(p.ContainsKey("description"));
        Assert.False(p.ContainsKey("start"));
        Assert.Equal("B", vm.Text);
        Assert.DoesNotContain("back", w.Navigator.Log);
        Assert.Equal(NoticeKind.Problem, w.Services.Notices.Kind);
        Assert.Contains("No tracker.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task FromABoardItsFactoryIsPickedEvenWhenItWorksElsewhere()
    {
        var w = World();
        w.Rpc.Action("factories.status", p => p.Str("scope") is null
            ? Wire.ParseObject("""{"factories":[{"id":"f9","name":"Web","status":"paused","scopes":["web"]}]}""")!
            : new JsonObject { ["factories"] = new JsonArray() });
        var vm = new NewTasksViewModel(w.Services, "f9");
        await vm.LoadAsync();
        Assert.Equal("f9", vm.Factory);
        Assert.True(vm.Factories.Single(f => f.Id == "f9").Selected);
        Assert.Equal("Resume Web", vm.StartTitle);

        vm.PickProjectCommand.Execute(vm.Projects.Single(p => p.Id == "acme"));
        await vm.LoadAsync();
        Assert.Equal("acme", vm.Project);
        Assert.Equal("f9", vm.Factory);
    }

    [Fact]
    public async Task UpNextCardsQueueFirstAndUnqueueAndTheBoardAddsTasks()
    {
        var w = World();
        w.Rpc.Action("factories.status", Factories("running"));
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() });
        w.Rpc.Action("factory.board", Wire.ParseObject("""
            {"factory":{"id":"f1","name":"Bugs","status":"running"},"summary":"Running.",
             "lanes":[{"id":"upNext","title":"Up next","count":2,"cards":[
               {"workItem":12,"title":"Crash","kind":"next","lane":"upNext","queued":true},
               {"workItem":13,"title":"Login","kind":"next","lane":"upNext"}],"empty":"Nothing"}]}
            """)!);
        w.Rpc.Action("factory.queue", Wire.Of(), "Queued #13 in Bugs; it takes them next.");
        var vm = new FactoriesViewModel(w.Services);
        await vm.LoadAsync();
        Assert.True(vm.CanQueue);
        await vm.OpenBoardCommand.ExecuteAsync(vm.Factories[0]);
        var cards = vm.Lanes[0].Cards;
        Assert.True(cards[0].Card.IsQueued);
        Assert.True(cards[1].Card.CanQueueFirst);

        await vm.QueueFirstCommand.ExecuteAsync(cards[1]);
        await vm.UnqueueCommand.ExecuteAsync(cards[0]);
        var calls = w.Rpc.ActionsNamed("factory.queue").ToList();
        Assert.Equal(["13"], calls[0].Strings("work_items"));
        Assert.False(calls[0].ContainsKey("remove"));
        Assert.Equal(("12", true), (calls[1].Strings("work_items").Single(), calls[1].Bool("remove")));
        Assert.Equal("f1", calls[1].Str("factory"));
        Assert.Equal(3, w.Rpc.ActionsNamed("factory.board").Count());

        vm.AddTasksCommand.Execute(null);
        Assert.Equal("newTasks:f1", w.Navigator.Log.Last());
        Assert.False(new FactoriesViewModel(World(quickWork: false).Services).CanQueue);
    }

    [Fact]
    public void NewTasksShowsOnlyWhereTheEngineCanMakeThem()
    {
        var w = World();
        Assert.True(new BuildSessionsViewModel(w.Services, "Android", "android").CanCreateTasks);
        Assert.False(new BuildSessionsViewModel(w.Services, "Archived", null, archived: true).CanCreateTasks);
        Assert.True(new MyWorkViewModel(w.Services).CanCreateTasks);
        Assert.False(new MyWorkViewModel(World(quickWork: false).Services).CanCreateTasks);
        new MyWorkViewModel(w.Services).NewTasksCommand.Execute(null);
        Assert.Equal("newTasks:", w.Navigator.Log.Last());
    }

    [Fact]
    public async Task TheFactoriesPageOpenedAgainShowsWhatItHadWithItsBoardAtOnce()
    {
        var w = World();
        w.Rpc.Action("factories.status", Factories("running"));
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() });
        w.Rpc.Action("factory.board", Wire.ParseObject("""
            {"factory":{"id":"f1","name":"Bugs","status":"running"},"summary":"Running.",
             "lanes":[{"id":"working","title":"Working","count":1,"cards":[{"workItem":12,"title":"Crash","kind":"task","lane":"working","session":"s12"}],"empty":"Nothing"}]}
            """)!);
        var first = new FactoriesViewModel(w.Services);
        Assert.False(first.IsEmpty);
        await first.LoadAsync();
        await first.OpenBoardCommand.ExecuteAsync(first.Factories[0]);
        first.OpenCardCommand.Execute(first.Lanes[0].Cards[0]);
        first.Dispose();

        w.Rpc.FailingAction("factory.board", "git is slow today");
        var again = new FactoriesViewModel(w.Services);
        Assert.True(again.HasLoaded);
        Assert.False(again.IsEmpty);
        Assert.Equal("Bugs", again.Rows.Single().Name);
        Assert.Equal("f1", again.BoardFactory?.Id);
        Assert.Equal("Crash", again.Lanes.Single().Cards.Single().Card.Title);

        await again.LoadAsync();
        Assert.Equal("Crash", again.Lanes.Single().Cards.Single().Card.Title);
        Assert.True(again.ShowsBoard);

        again.CloseBoardCommand.Execute(null);
        Assert.Null(new FactoriesViewModel(w.Services).BoardFactory);
    }

    [Fact]
    public async Task ASessionListOpenedAgainShowsItsRowsAtOnceAndNeverSaysEmptyBeforeItKnows()
    {
        var w = World();
        var sessions = Wire.ParseObject("""{"sessions":[{"id":"s1","title":"Dark mode","space":"build","scope":"android","state":"waiting","needsYou":true}]}""")!;
        w.Rpc.On("sessions.list", _ => sessions.Clone());
        var fresh = new BuildSessionsViewModel(w.Services, "Android", "android");
        Assert.False(fresh.IsEmpty);
        Assert.False(fresh.HasLoaded);
        await fresh.LoadAsync();
        fresh.Dispose();

        sessions = new JsonObject { ["sessions"] = new JsonArray() };
        var again = new BuildSessionsViewModel(w.Services, "Android", "android");
        Assert.Equal("Dark mode", again.Groups.Single().Rows.Single().Title);
        Assert.False(again.IsEmpty);
        await again.LoadAsync();
        Assert.True(again.IsEmpty);
        Assert.Empty(new BuildSessionsViewModel(w.Services, "Archived", null, archived: true).Groups);

        w.Rpc.On("sessions.list", Wire.ParseObject("""{"sessions":[{"id":"p1","title":"Plan the week","space":"plan","scope":"android"}]}""")!);
        var plan = new PlanSessionsViewModel(w.Services);
        await plan.LoadAsync();
        Assert.Equal("Plan the week", new PlanSessionsViewModel(w.Services).Groups.SelectMany(g => g.Rows).Single().Title);
    }
}
