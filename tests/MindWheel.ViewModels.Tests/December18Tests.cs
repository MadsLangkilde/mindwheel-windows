using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.Tests.Shared;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Editors;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;

namespace MindWheel.ViewModels.Tests;

/// <summary>The Mac's 2026-12-18 round on Windows: factory card states, asking before Done, needs-you items that can be answered, updating MindWheel.</summary>
public sealed class December18Tests
{
    // MARK: Factory cards

    private const string Board = """
        {"factory":{"id":"f1","name":"Shop","status":"running"},"summary":"Running.",
         "lanes":[
          {"id":"working","title":"Working","count":3,"cards":[
            {"workItem":1,"title":"Login","kind":"task","lane":"working","session":"s1","active":true,"busy":true,
             "state":"working","stateText":"Working: Reading Login.kt","now":"Reading Login.kt",
             "landing":{"state":"local","title":"Not pushed","detail":"2 commits on this computer"}},
            {"workItem":2,"title":"Logout","kind":"task","lane":"working","session":"s2","active":true,"busy":false,
             "state":"idle","stateText":"Idle: nothing runs and nothing waits for you",
             "landing":{"state":"pullRequest","title":"PR !4","detail":"Pull request !4 is open"}},
            {"workItem":3,"title":"Signup","kind":"task","lane":"working","session":"s3","active":true,"busy":false,
             "state":"stopped","stateText":"Stopped: open its session to carry it on"}],"empty":"Nothing"},
          {"id":"review","title":"In review","count":2,"cards":[
            {"workItem":4,"title":"Cart","kind":"task","lane":"review","session":"s4","active":true,"state":"idle",
             "stateText":"Waits for its pull request to be merged","landing":{"state":"local","title":"Not pushed"}},
            {"workItem":5,"title":"Search","kind":"task","lane":"review","session":"s5","active":true,"state":"idle",
             "landing":{"state":"unknown","title":"Not known"}}],"empty":"Nothing"}]}
        """;

    private static async Task<FactoriesViewModel> OpenBoard()
    {
        var w = new TestWorld("shop");
        w.Rpc.Action("factories.status", Wire.ParseObject("""{"factories":[{"id":"f1","name":"Shop","status":"running","scopes":["shop"],"tasks":[],"questions":[]}]}""")!);
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() });
        w.Rpc.Action("factory.board", Wire.ParseObject(Board)!);
        var vm = new FactoriesViewModel(w.Services);
        await vm.LoadAsync();
        await vm.OpenBoardCommand.ExecuteAsync(vm.Factories[0]);
        return vm;
    }

    private static BoardCardViewModel Card(FactoriesViewModel vm, int item) => vm.Lanes.SelectMany(l => l.Cards).Single(c => c.Card.WorkItem == item);

    [Fact]
    public async Task OnlyARunningCardPulsesTheOthersSayWhatTheyWaitFor()
    {
        var vm = await OpenBoard();
        var working = Card(vm, 1);
        Assert.True(working.IsWorking);
        Assert.Equal("Reading Login.kt", working.NowLine);
        Assert.Null(working.StateLine);

        var idle = Card(vm, 2);
        Assert.False(idle.IsWorking);
        Assert.Equal("Idle: nothing runs and nothing waits for you", idle.StateLine);
        Assert.Equal("\uE769", idle.StateGlyph);
        var stopped = Card(vm, 3);
        Assert.Equal("Stopped: open its session to carry it on", stopped.StateLine);
        Assert.Equal("\uE71A", stopped.StateGlyph);
        // Outside Working the lane says it: no state line.
        Assert.Null(Card(vm, 4).StateLine);
    }

    [Fact]
    public async Task WhereTheCodeIsShowsOnlyWhenItMeansSomething()
    {
        var vm = await OpenBoard();
        Assert.Null(Card(vm, 1).LandingTitle);
        Assert.Equal("PR !4", Card(vm, 2).LandingTitle);
        Assert.Equal("Pull request !4 is open", Card(vm, 2).LandingDetail);
        Assert.Equal("Not pushed", Card(vm, 4).LandingTitle);
        // Never "Not known".
        Assert.Null(Card(vm, 5).LandingTitle);
    }

    [Fact]
    public async Task TheFactoryAsksBeforeDoneOnlyWhenToldTo()
    {
        var w = new TestWorld();
        w.Rpc.On("factory.config.get", Wire.ParseObject("""
            {"factory":{"id":"f1","name":"Bugs","status":"running"},"name":"Bugs","rules":{"scopes":["acme"]},"problems":[],
             "options":{"scopes":[{"id":"acme","title":"Acme"}]}}
            """)!);
        w.Rpc.On("factory.config.save", _ => Wire.Of(("id", "f1")));
        var vm = new FactoryEditorViewModel(w.Services, "f1");
        await vm.LoadAsync();
        Assert.False(vm.AskBeforeDone);
        vm.AskBeforeDone = true;
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.True(w.Rpc.CallsTo("factory.config.save").Single().Obj("rules").Bool("askBeforeDone"));
    }

    [Fact]
    public async Task AMergedItemsQuestionHasItsTwoButtonsAndAField()
    {
        var w = new TestWorld("shop");
        w.Rpc.Action("factories.status", Wire.ParseObject("""
            {"factories":[{"id":"f1","name":"Shop","status":"running","scopes":["shop"],"tasks":[],
              "questions":[{"id":"q1","text":"#7 “Login” is merged into main. Move it to Done?","options":["Move to Done","Keep in review"],"workItem":7}]}]}
            """)!);
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() });
        var vm = new FactoriesViewModel(w.Services);
        await vm.LoadAsync();
        var q = Assert.Single(vm.Questions);
        Assert.Equal(["Move to Done", "Keep in review"], q.Question.Options);
    }

    // MARK: Needs you

    private const string Sessions = """
        {"sessions":[
          {"id":"a","title":"Cache","space":"build","state":"waiting","needsYou":true,"updated":3,
           "question":{"text":"Should I keep the old cache?","options":["Yes","No"]}},
          {"id":"b","title":"Empty","space":"build","state":"waiting","needsYou":true,"updated":2},
          {"id":"c","title":"Docs","space":"build","state":"idle","needsYou":false,"updated":1,"waitsForReply":"Shall I also update the README?"}]}
        """;

    [Fact]
    public async Task ANeedsYouItemAlwaysHasSomethingToAnswer()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", Wire.ParseObject(Sessions)!);
        // The transcript doesn't say which reply asks (no `asking`): the list's question still gives the buttons.
        w.Rpc.On("session.get", p => Wire.ParseObject($$"""
            {"session":{"id":"{{p.Str("id")}}","title":"x","space":"build","state":"waiting","needsYou":true},"count":1,
             "items":[{"role":"assistant","text":"Done with the first part."}]}
            """)!);
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        w.Rpc.Action("factories.status", Wire.ParseObject("""{"factories":[]}""")!);
        w.Rpc.On("facts.pending", Wire.ParseObject("""{"facts":[]}""")!);
        var vm = new NeedsYouViewModel(w.Services);
        await vm.LoadAsync();

        var card = Assert.Single(vm.Cards);
        Assert.Equal("a", card.Session.Id);
        Assert.Equal(["Yes", "No"], card.Choices.Select(c => c.Label));
        Assert.Equal("Should I keep the old cache?", card.Tail);
        Assert.True(card.CanAnswer);
        await card.PickCommand.ExecuteAsync(card.Choices[0]);
        Assert.Equal("Yes", w.Rpc.CallsTo("session.send").Single().Str("text"));
    }

    [Fact]
    public void AReplyThatAsksWithoutOptionsWaitsQuietly()
    {
        var all = SessionInfo.Parse(Wire.ParseObject(Sessions)!.Objects("sessions")[2]);
        Assert.False(all.NeedsYou);
        Assert.StartsWith(SessionGroups.WaitingForReply, SessionListViewModel.Subtitle(all, DateTimeOffset.UnixEpoch));
        var row = new SessionRowItem(all, 0, "");
        Assert.False(row.NeedsYou);
        Assert.Equal("Shall I also update the README?", row.WaitsFor);
    }

    [Fact]
    public async Task APlainListItAsksFromIsAnsweredWithButtonsInTheChat()
    {
        var w = new TestWorld();
        var reply = "I see two ways.\n\nWhich should I take?\n\n1. The quick fix\n2. The rewrite";
        w.Rpc.On("session.get", Wire.ParseObject($$"""
            {"session":{"id":"s1","title":"Login","space":"build","state":"waiting","busy":false,"asking":1},"count":2,
             "items":[{"role":"user","text":"Fix login"},{"role":"assistant","text":{{System.Text.Json.JsonSerializer.Serialize(reply)}}}]}
            """)!);
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.Equal(["The quick fix", "The rewrite"], vm.Choices.Select(c => c.Label));
    }

    // MARK: Updating MindWheel

    private static UpdateCheckViewModel Updates(TestWorld w, FakeReleases releases, FakeUpdateHost host, string running = "0.3.0") =>
        new(w.Services, running, releases.FetchAsync, releases.Updater(running, host));

    [Fact]
    public async Task UpdateAndRestartShowsEachStepInTheBar()
    {
        var w = new TestWorld();
        var releases = new FakeReleases("0.4.0");
        var host = new FakeUpdateHost();
        var vm = Updates(w, releases, host);
        await vm.CheckAsync(quiet: true);
        Assert.True(vm.IsShown);
        Assert.True(vm.CanUpdateInPlace);
        Assert.Null(vm.CannotUpdateText);
        Assert.True(vm.ShowsOfferButtons);

        var phases = new List<string>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Progress) && vm.Progress is { } p) phases.Add(p.PhaseName);
        };
        vm.UpdateAndRestartCommand.Execute(null);
        await Until(() => host.Quits == 1);
        Assert.Contains("downloading", phases);
        Assert.Contains("verifying", phases);
        Assert.Equal("restarting", phases[^1]);
        Assert.True(vm.IsUpdating);
        Assert.False(vm.ShowsOfferButtons);
        Assert.Equal("Updating MindWheel to 0.4.0", vm.BarTitle);
        Assert.Equal("Restarting MindWheel to finish the update…", vm.BarMessage);
    }

    [Fact]
    public async Task AFailedUpdateSaysWhyAndOffersTryAgain()
    {
        var w = new TestWorld();
        var releases = new FakeReleases("0.4.0") { ShaInFeed = new string('1', 64) };
        var host = new FakeUpdateHost();
        var vm = Updates(w, releases, host);
        await vm.CheckAsync(quiet: true);
        vm.UpdateAndRestartCommand.Execute(null);
        await Until(() => vm.HasFailure);
        Assert.Equal("MindWheel wasn't updated", vm.BarTitle);
        Assert.Contains("didn't match its checksum", vm.BarMessage);
        Assert.False(vm.IsUpdating);
        Assert.False(vm.ShowsOfferButtons);
        Assert.Equal(0, host.Quits);

        await vm.TryAgainCommand.ExecuteAsync(null);
        Assert.False(vm.HasFailure);
        Assert.True(vm.ShowsOfferButtons);
    }

    [Fact]
    public async Task ACopyThatCantUpdateItselfOffersTheDownloadAndSaysWhy()
    {
        var w = new TestWorld();
        var host = new FakeUpdateHost { Cannot = "This MindWheel wasn't installed with its setup file (a development build), so it doesn't update itself." };
        var vm = Updates(w, new FakeReleases("0.4.0"), host);
        await vm.CheckAsync(quiet: true);
        Assert.True(vm.HasOffer);
        Assert.False(vm.CanUpdateInPlace);
        Assert.Equal(host.Cannot, vm.CannotUpdateText);
        Assert.Contains(host.Cannot, vm.BarMessage);
        vm.UpdateAndRestartCommand.Execute(null);
        Assert.Empty(host.Started);
    }

    [Fact]
    public void AnUpdateAPhoneStartedShowsToo()
    {
        var w = new TestWorld();
        var vm = new UpdateCheckViewModel(w.Services, "0.3.0", (_, _, _) => Task.FromResult("{}"));
        vm.Show(new UpdateProgress("0.4.0", UpdatePhase.Downloading, 0.25, "Downloading MindWheel 0.4.0…"));
        Assert.True(vm.IsShown);
        Assert.Equal(25, vm.ProgressPercent);
        Assert.False(vm.ProgressIndeterminate);
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
