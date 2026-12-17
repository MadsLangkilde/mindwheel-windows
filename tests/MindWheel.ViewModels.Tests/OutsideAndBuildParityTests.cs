using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>
/// 2026-12-17 on the Mac: outside sessions highlighted, followed live and drawn like a session; the user's words from
/// the terminal on their side; Move to Done on factory cards; factory questions in Markdown with their previews; the
/// Testing screen's cached Build from, Builds line and folded older builds.
/// </summary>
public sealed class OutsideAndBuildParityTests
{
    private const string Found = """
        {"sessions":[{"id":"t1","title":"Fix the build","origin":"terminal","originTitle":"Terminal","scope":"app","cwd":"~/work/app","updated":1765000000,"activeNow":false,"ignored":false}]}
        """;

    private static JsonObject Get(params string[] items) => Wire.ParseObject(
        """{"session":{"id":"t1","title":"Fix the build","origin":"terminal","originTitle":"Terminal","scope":"app","cwd":"~/work/app"},"items":[""" + string.Join(",", items) + "]}")!;

    [Fact]
    public async Task AnOutsideRowHighlightsLikeASessionRowWhenPicked()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", Wire.ParseObject("""{"sessions":[{"id":"s1","title":"Work","space":"build","state":"idle","scope":"app"}]}""")!)
            .Action("outside.list", Wire.ParseObject(Found)!).Action("outside.get", Get());
        w.Rpc.On("session.get", Wire.ParseObject("""{"session":{"id":"s1","title":"Work","space":"build","state":"idle"},"count":0,"items":[]}""")!);
        using var vm = new BuildSessionsViewModel(w.Services, "App", "app");
        await vm.LoadAsync();
        var outside = vm.Outside.Single();
        var row = vm.Groups.Single().Rows.Single();
        Assert.False(outside.IsSelected);

        await vm.OpenOutsideCommand.ExecuteAsync(outside);
        Assert.True(outside.IsSelected);
        Assert.False(row.IsSelected);

        vm.OpenRowCommand.Execute(row);
        Assert.True(row.IsSelected);
        Assert.False(outside.IsSelected);
    }

    [Fact]
    public async Task AnOutsideSessionReadsLikeASessionAndFollowsWhatIsWrittenThere()
    {
        var w = new TestWorld();
        w.Rpc.Action("outside.get", Get(
            """{"role":"user","text":"Fix the build","at":1765000000}""",
            """{"role":"tool","text":"Bash\tRun the tests"}""",
            """{"role":"tool","text":"Read\tLogin.kt"}""",
            """{"role":"assistant","text":"**Fixed.** See [the docs](https://example.invalid/docs).","at":1765000060}"""));
        var o = OutsideSession.Parse(Wire.ParseObject(Found)!.Objects("sessions")[0]);
        using var detail = new OutsideSessionViewModel(w.Services, o, _ => { }, () => { }, TimeSpan.FromMilliseconds(10));
        await detail.LoadAsync();

        Assert.Equal("What's written in Terminal shows here as it happens. Terminal itself only shows what you write here once the session is opened there again.", detail.Explanation);
        Assert.Equal("Reply… (works on it together with Terminal)", detail.Placeholder);
        Assert.Equal(3, detail.Rows.Count);
        var mine = detail.Rows[0];
        Assert.True(mine.IsUser);
        Assert.False(mine.IsFromSomeoneElse);
        Assert.True(mine.ShowsFull);
        Assert.Equal("Terminal", mine.WrittenElsewhere);
        Assert.Equal("From Terminal", mine.RoleTitle);
        Assert.NotNull(mine.Day);
        Assert.True(detail.Rows[1].IsSteps);
        Assert.Equal(2, detail.Rows[1].Steps.Count);
        var reply = detail.Rows[2];
        Assert.Contains(reply.Pieces, p => p.Bold && p.Text == "Fixed.");
        Assert.Contains(reply.Pieces, p => p.Text == "the docs" && p.Link?.ToString() == "https://example.invalid/docs");

        var first = detail.Rows[0];
        w.Rpc.Action("outside.get", Get(
            """{"role":"user","text":"Fix the build","at":1765000000}""",
            """{"role":"tool","text":"Bash\tRun the tests"}""",
            """{"role":"tool","text":"Read\tLogin.kt"}""",
            """{"role":"assistant","text":"**Fixed.** See [the docs](https://example.invalid/docs).","at":1765000060}""",
            """{"role":"user","text":"Now the release notes","at":1765000120}"""));
        detail.Follow();
        for (var i = 0; i < 200 && detail.Rows.Count < 4; i++) await Task.Delay(10);
        Assert.Equal(4, detail.Rows.Count);
        Assert.Same(first, detail.Rows[0]);
        Assert.Equal("Now the release notes", detail.Rows[3].Text);
    }

    [Fact]
    public async Task WhatTheUserWroteInTheTerminalIsTheirsInASharedSession()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"s1","title":"Work","space":"build","state":"idle","busy":false,"carry":"together","canTakeBack":true},"count":2,"items":[
              {"role":"user","text":"Typed here"},
              {"role":"user","text":"Written in the terminal","from":{"name":"Terminal","kind":"outside"}}]}
            """)!);
        using var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var outside = vm.Rows.Last();
        Assert.True(outside.IsUser);
        Assert.False(outside.IsFromSomeoneElse);
        Assert.True(outside.ShowsFull);
        Assert.False(outside.ShowsFolded);
        Assert.Equal("From Terminal", outside.RoleTitle);
        Assert.Equal("You wrote this in Terminal, where this session was started", outside.ElsewhereTooltip);
        Assert.False(outside.ShowsTakeBack);
    }

    private const string Board = """
        {"factory":{"id":"f1","name":"Shop","status":"running"},"summary":"Running.",
         "lanes":[{"id":"review","title":"In review","count":2,"cards":[
           {"workItem":31,"title":"Merged already","kind":"task","lane":"review","session":"s31","canFinish":true},
           {"workItem":32,"title":"Still working","kind":"task","lane":"review","session":"s32","busy":true}],"empty":"Nothing"},
          {"id":"needsYou","title":"Needs you","count":1,"cards":[
           {"workItem":33,"title":"Colours","kind":"task","lane":"needsYou","session":"s33",
            "waits":{"kind":"question","question":"q1","text":"Which look?","options":["A","B"],"previews":{"id":"p9","titles":["A","B"]}}}],"empty":"Nothing"}]}
        """;

    private static async Task<(TestWorld World, FactoriesViewModel Page)> Factories()
    {
        var w = new TestWorld("shop");
        w.Rpc.Action("factories.status", Wire.ParseObject("""
            {"factories":[{"id":"f1","name":"Shop","status":"running","scopes":["shop"],"tasks":[],
              "questions":[{"id":"q1","text":"Which look? See **[the mockups](https://example.invalid/m)**.","options":["A","B"],"workItem":33}]}]}
            """)!);
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() });
        w.Rpc.Action("factory.board", Wire.ParseObject(Board)!);
        var vm = new FactoriesViewModel(w.Services);
        await vm.LoadAsync();
        return (w, vm);
    }

    [Fact]
    public async Task ACardInReviewMovesToDoneByHand()
    {
        var (w, vm) = await Factories();
        await vm.OpenBoardCommand.ExecuteAsync(vm.Factories[0]);
        var cards = vm.Lanes.SelectMany(l => l.Cards).ToList();
        var merged = cards.Single(c => c.Card.WorkItem == 31);
        Assert.True(merged.CanFinish);
        Assert.False(cards.Single(c => c.Card.WorkItem == 32).CanFinish);

        w.Rpc.Action("factory.item.done", Wire.Of(("text", "#31 is in Done; its session closes the work out.")));
        await merged.FinishCommand.ExecuteAsync(null);
        var call = w.Rpc.ActionsNamed("factory.item.done").Single();
        Assert.Equal("f1", call.Str("factory"));
        Assert.Equal(31, call.Int("work_item"));
        Assert.Equal("#31 is in Done; its session closes the work out.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AFactoryQuestionIsMarkdownWithItsPreviewsAndCanBeDismissed()
    {
        var (w, vm) = await Factories();
        var q = vm.Questions.Single();
        Assert.Contains(q.Pieces, p => p.Bold && p.Text == "the mockups" && p.Link is not null);
        Assert.True(q.HasPreviews);
        Assert.Equal("2 options to look at", q.PreviewsLine);
        vm.OpenQuestionPreviewsCommand.Execute(q);
        Assert.Contains("preview:p9/index.html", w.Navigator.Log);
        Assert.Equal("Dismiss: Let It Decide", FactoryQuestionViewModel.DismissTitle);

        w.Rpc.Action("factory.question.skip", new JsonObject());
        await vm.LetItDecideCommand.ExecuteAsync(q);
        Assert.Equal("q1", w.Rpc.ActionsNamed("factory.question.skip").Single().Str("question"));
    }

    private const string Status = """
        {"targets":[{"id":"web","title":"Website","ready":true,"checklist":[]}],
         "deliveries":[{"id":"d2","scope":"acme","target":"web","kind":"url","title":"Website","state":"delivered","number":2,"created":1765283100},
                       {"id":"d1","scope":"acme","target":"web","kind":"url","title":"Website","state":"delivered","number":1,"created":1765283000}]}
        """;

    [Fact]
    public async Task BuildingWaitsUntilWhatItBuildsFromIsKnownThenSaysWhat()
    {
        var w = new TestWorld();
        w.Rpc.On("test.status", Wire.ParseObject(Status)!);
        var answer = new TaskCompletionSource<JsonObject>();
        w.Rpc.On("test.sources", _ => answer.Task.GetAwaiter().GetResult());
        var vm = new TestViewModel(w.Services);
        Assert.False(vm.SourcesKnown);
        Assert.Equal(TestViewModel.SourcesPending, vm.BuildFromText);

        var load = Task.Run(vm.LoadAsync);
        for (var i = 0; i < 200 && vm.Cards.Count == 0; i++) await Task.Delay(10);
        var card = vm.Cards.Single();
        Assert.False(card.CanBuild);
        Assert.Equal("Wait until MindWheel knows what it can build from", card.BuildTooltip);

        answer.SetResult(Wire.ParseObject("""{"local":{"title":"The latest main","branch":"main","latest":true},"sessions":[{"id":"s1","title":"Dark mode","branch":"feature/dark-mode"}],"checked":1765283000}""")!);
        await load;
        Assert.True(vm.SourcesKnown);
        Assert.False(vm.SourcesLoading);
        Assert.True(card.CanBuild);
        Assert.Equal("Builds: Website from the latest main", card.BuildsLine);
        vm.Source = vm.Sources[1];
        Assert.Equal("Builds: Website from “Dark mode” on feature/dark-mode", card.BuildsLine);

        // Back on the screen later: the answer found before shows at once, the session still picked if it is there.
        var again = new TestViewModel(w.Services);
        Assert.True(again.SourcesKnown);
        Assert.Equal(["The latest main", "“Dark mode” (dark-mode)"], again.Sources.Select(s => s.Title));
    }

    [Fact]
    public async Task OlderBuildsAreFoldedAndDeletedTogether()
    {
        var w = new TestWorld();
        w.Rpc.On("test.status", Wire.ParseObject(Status)!);
        w.Rpc.On("test.sources", Wire.ParseObject("""{"local":{"title":"The latest main"},"sessions":[]}""")!);
        w.Rpc.On("test.remove", Wire.Of(("removed", true)));
        var vm = new TestViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("d2", vm.Recent.Single().Delivery.Id);
        Assert.Equal("d1", vm.Older.Single().Delivery.Id);
        Assert.Equal("Older builds · 1", vm.OlderHeader);
        Assert.True(vm.CanDeleteOlder);

        await vm.DeleteOlderCommand.ExecuteAsync(null);
        Assert.Equal("Delete 1 older build?", w.Dialogs.Questions.Single());
        Assert.Equal("d1", w.Rpc.CallsTo("test.remove").Single().Str("delivery"));
        Assert.False(vm.HasOlder);
        Assert.Equal("d2", vm.Deliveries.Single().Delivery.Id);
        Assert.Equal("Deleted 1 older build.", w.Services.Notices.Text);
    }
}
