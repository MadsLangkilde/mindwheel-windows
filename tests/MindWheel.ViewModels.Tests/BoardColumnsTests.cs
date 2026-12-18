using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;

namespace MindWheel.ViewModels.Tests;

/// <summary>
/// The Mac's 2026-12-18 round on Windows: the board question with the board's columns and a close X, Work Item States
/// rules that move to a column, and the conversation going to its end when the user's answer starts a turn.
/// </summary>
public sealed class BoardColumnsTests
{
    private const string Ask = """
        {"workItem":7311,"title":"Pay with Apple Pay in the checkout","type":"Product Backlog Item","event":"pr","current":"In Progress","suggested":"Resolved",
         "states":[{"name":"New","category":"Proposed"},{"name":"In Progress","category":"InProgress"},{"name":"Resolved","category":"Resolved"},
                   {"name":"Done","category":"Completed"},{"name":"Removed","category":"Removed"}],
         "tags":[],"scope":"shop","scopeTitle":"Shop","tracker":"Azure DevOps",
         "question":"A pull request was made for #7311 “Pay with Apple Pay in the checkout” (Product Backlog Item, In Progress in Azure DevOps, in the Active column). Move it on the board?",
         "remember":[{"title":"Every time for PBIs in Shop"}],
         "column":"Active","columns":[{"name":"New","state":"New"},{"name":"Active","state":"In Progress"},{"name":"In PR","state":"In Progress"},{"name":"Resolved","state":"Resolved"},{"name":"Done","state":"Done"}],
         "suggestedColumn":"In PR"}
        """;

    private static JsonObject SessionGet(string extra = "", string items = "[]", bool busy = false) => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Apple Pay","space":"build","state":"waiting","busy":{{(busy ? "true" : "false")}}{{extra}}},"count":0,"items":{{items}}}
        """)!;

    // The board question

    [Fact]
    public async Task TheCardSaysWhereTheItemIsAndOffersItsColumnFirst()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        w.Rpc.Action("session.tracker", new JsonObject(), "Moved #7311 to the In PR column in Azure DevOps, still In Progress.");
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var ask = vm.TrackerAsk!;

        Assert.Equal("Move #7311 on the board?", ask.Headline);
        Assert.Equal("Pay with Apple Pay in the checkout", ask.ItemTitle);
        Assert.Equal("PBI · In Progress · column Active · Azure DevOps", ask.WhereItIs);
        Assert.Equal("A pull request was made.", ask.Happening);
        Assert.Equal("Move to In PR (stays In Progress)", ask.PrimaryTitle);
        Assert.Equal("Another Column or State…", ask.OthersTitle);
        Assert.Equal(["New", "In PR", "Resolved", "Done"], ask.OtherColumns.Select(c => c.Name));
        Assert.Equal("In PR (In Progress)", ask.OtherColumns[1].Label);
        Assert.Equal(["New", "Resolved", "Done"], ask.OtherStates);
        Assert.False(ask.TypesState);

        await ask.MoveSuggestedCommand.ExecuteAsync(null);
        var call = Assert.Single(w.Rpc.ActionsNamed("session.tracker"));
        Assert.Equal("In PR", call.Str("column"));
        Assert.Null(call["state"]);
        Assert.Null(call["leave"]);
        Assert.Equal("once", call.Str("remember"));
        Assert.Equal("Moved #7311 to the In PR column in Azure DevOps, still In Progress.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AnotherColumnIsMovedToAndCanBeRemembered()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var ask = vm.TrackerAsk!;
        ask.Remember[1].PickCommand.Execute(null);
        await ask.MoveToColumnCommand.ExecuteAsync("Resolved");
        var call = w.Rpc.ActionsNamed("session.tracker").Single();
        Assert.Equal("Resolved", call.Str("column"));
        Assert.Equal("always", call.Str("remember"));
    }

    [Fact]
    public void AColumnInAnotherStateSaysNoStays()
    {
        var o = Wire.ParseObject(Ask)!;
        o["suggestedColumn"] = "Resolved";
        Assert.Equal("Move to Resolved", TrackerAsk.Parse(o)!.PrimaryTitle);
        o.Remove("suggestedColumn");
        Assert.Equal("Set to Resolved", TrackerAsk.Parse(o)!.PrimaryTitle);
    }

    [Fact]
    public async Task TheXClosesItWithoutMovingAnything()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        w.Rpc.Action("session.tracker", new JsonObject(), "Left #7311 where it is.");
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var loads = w.Rpc.CallsTo("session.get").Count();
        w.Rpc.On("session.get", SessionGet());

        await vm.TrackerAsk!.DismissCommand.ExecuteAsync(null);

        var call = Assert.Single(w.Rpc.ActionsNamed("session.tracker"));
        Assert.Equal("s1", call.Str("id"));
        Assert.True(call.Bool("dismiss"));
        Assert.Null(call["column"]);
        Assert.Null(call["state"]);
        Assert.Null(call["remember"]);
        Assert.True(w.Rpc.CallsTo("session.get").Count() > loads);
        Assert.False(vm.HasTrackerAsk);
    }

    [Fact]
    public async Task ANeedsYouCardHasTheSameCardAndItsX()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        var session = SessionInfo.Parse(Wire.ParseObject($$"""{"id":"s1","title":"Apple Pay","space":"build","state":"waiting","needsYou":true,"trackerAsk":{{Ask}}}""")!);
        var reloaded = 0;
        var card = new NeedsYouCardViewModel(w.Services, session, () => { reloaded++; return Task.CompletedTask; });
        await card.LoadAsync();
        Assert.True(card.ShowsTrackerAsk);
        Assert.Equal("Move to In PR (stays In Progress)", card.TrackerAsk!.PrimaryTitle);
        await card.TrackerAsk.DismissCommand.ExecuteAsync(null);
        Assert.True(w.Rpc.ActionsNamed("session.tracker").Single().Bool("dismiss"));
        Assert.Equal(1, reloaded);
    }

    [Fact]
    public async Task WithoutABoardItOffersStatesOnly()
    {
        var w = new TestWorld();
        var plain = Wire.ParseObject(Ask)!;
        plain.Remove("column");
        plain.Remove("columns");
        plain.Remove("suggestedColumn");
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{plain.ToJsonString()}"));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var ask = vm.TrackerAsk!;
        Assert.Equal("Another State…", ask.OthersTitle);
        Assert.False(ask.HasOtherColumns);
        Assert.Equal("PBI · In Progress · Azure DevOps", ask.WhereItIs);
        Assert.Equal("Set to Resolved", ask.PrimaryTitle);
    }

    // Work Item States: Move on the board

    private const string Rules = """
        {"rules":[
           {"id":"r1","event":"pr","scope":"shop","type":"Bug","tag":null,"action":"column","column":"In PR","sentence":"When **a pull request is made** for a **Bug** in **Shop** → **Move to the In PR column** (stays In Progress)","created":1},
           {"id":"r2","event":"merged","scope":"shop","type":null,"tag":null,"action":"set","state":"Resolved","sentence":"When **it is merged** in **Shop** → **Move to Resolved**","created":2}],
         "events":[{"id":"start","title":"Work starts"},{"id":"pr","title":"A pull request is made"},{"id":"merged","title":"It is merged"}],
         "projects":[{"scope":"shop","title":"Shop","tracker":"Azure DevOps","types":[
             {"name":"Bug","states":[{"name":"New","category":"Proposed"},{"name":"In Progress","category":"InProgress"},{"name":"Resolved","category":"Resolved"},{"name":"Removed","category":"Removed"}],
              "columns":[{"name":"New","state":"New"},{"name":"Active","state":"In Progress"},{"name":"In PR","state":"In Progress"},{"name":"Resolved","state":"Resolved"}]},
             {"name":"Task","states":[{"name":"To Do","category":"Proposed"},{"name":"Doing","category":"InProgress"}],
              "columns":[{"name":"New","state":"To Do"},{"name":"Active","state":"Doing"}]}]}]}
        """;

    private static TestWorld RulesWorld()
    {
        var w = new TestWorld();
        w.Rpc.Action("tracker.rules", _ => Wire.ParseObject(Rules)!);
        return w;
    }

    [Fact]
    public void ARuleAndATypeReadTheirColumns()
    {
        var set = TrackerRuleSet.Parse(Wire.ParseObject(Rules)!);
        Assert.Equal("column", set.Rules[0].Action);
        Assert.Equal("In PR", set.Rules[0].Column);
        Assert.Null(set.Rules[1].Column);
        Assert.Equal(["New", "Active", "In PR", "Resolved"], set.Projects[0].Types[0].BoardColumns.Select(c => c.Name));
        Assert.Equal("In Progress", set.Projects[0].Types[0].BoardColumns[2].State);
    }

    [Fact]
    public async Task DoOffersMoveOnTheBoardWithColumnsAndStates()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal(["move", "ask", "leave"], TrackerRulesViewModel.ActionChoices.Select(c => c.Id));
        Assert.Equal("Move on the board", TrackerRulesViewModel.ActionChoices[0].Title);

        vm.AddCommand.Execute(null);
        vm.EditScope = "shop";
        vm.EditType = "Bug";
        vm.EditEvent = "pr";
        vm.EditAction = TrackerRulesViewModel.Move;
        Assert.True(vm.PicksTarget);
        Assert.False(vm.TypesState);
        Assert.False(vm.CanSave);
        Assert.Equal(
            ["The New column (New)", "The Active column (In Progress)", "The In PR column (In Progress)", "The Resolved column (Resolved)", "New", "In Progress", "Resolved"],
            vm.Targets.Select(t => t.Title));
        Assert.Equal([true, true, true, true, false, false, false], vm.Targets.Select(t => t.IsColumn));

        vm.PickTargetCommand.Execute(vm.Targets[2]);
        Assert.Equal("The In PR column", vm.TargetTitle);
        Assert.True(vm.CanSave);
        await vm.SaveCommand.ExecuteAsync(null);
        var set = w.Rpc.ActionsNamed("tracker.rules").Last().Obj("set")!;
        Assert.Equal("column", set.Str("action"));
        Assert.Equal("In PR", set.Str("column"));
        Assert.Null(set["state"]);
        Assert.Equal("pr", set.Str("event"));
        Assert.Equal("Bug", set.Str("type"));
    }

    [Fact]
    public async Task AnyTypeListsEveryColumnOnceWithoutItsState()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        vm.AddCommand.Execute(null);
        vm.EditScope = "shop";
        vm.EditAction = TrackerRulesViewModel.Move;
        Assert.Equal(["New", "Active", "In PR", "Resolved"], vm.Columns.Select(c => c.Name));
        Assert.All(vm.Columns, c => Assert.Equal("", c.State));
        Assert.Equal("The In PR column", vm.Targets.First(t => t.IsColumn && t.Id == "column:In PR").Title);
    }

    [Fact]
    public async Task EditingAColumnRuleShowsItsColumnAndAStateRuleItsState()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        var rows = vm.Groups.Single().Rules;

        vm.EditCommand.Execute(rows.Single(r => r.Rule.Id == "r1"));
        Assert.Equal(TrackerRulesViewModel.Move, vm.EditAction);
        Assert.Equal("column:In PR", vm.EditTarget);
        Assert.Equal("The In PR column", vm.TargetTitle);

        vm.EditCommand.Execute(rows.Single(r => r.Rule.Id == "r2"));
        Assert.Equal(TrackerRulesViewModel.Move, vm.EditAction);
        Assert.Equal("Resolved", vm.TargetTitle);
        await vm.SaveCommand.ExecuteAsync(null);
        var set = w.Rpc.ActionsNamed("tracker.rules").Last().Obj("set")!;
        Assert.Equal("r2", set.Str("id"));
        Assert.Equal("set", set.Str("action"));
        Assert.Equal("Resolved", set.Str("state"));
        Assert.Null(set["column"]);
    }

    // The conversation's end

    private const string Reply = "Shall I open the pull request?\n\n```choices\n- Approve\n- Not yet\n```";

    private static string Items(bool answered) => "[{\"role\":\"user\",\"text\":\"Fix the login\"},{\"role\":\"assistant\",\"text\":"
        + System.Text.Json.JsonSerializer.Serialize(Reply) + "}" + (answered ? ",{\"role\":\"user\",\"text\":\"Open it as a draft\"}" : "") + "]";

    [Fact]
    public async Task AnAnswerAndTheTurnItStartsTakeTheViewToTheEnd()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet(",\"asking\":1", Items(false)));
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var wanted = 0;
        vm.EndWanted += (_, _) => wanted++;

        await vm.PickCommand.ExecuteAsync(vm.Choices[0]);
        Assert.True(wanted >= 1);
        Assert.Equal("Approve", vm.Items.Last().Text);

        wanted = 0;
        vm.Busy = false;
        vm.Busy = true;
        Assert.Equal(1, wanted);
    }

    [Fact]
    public async Task ATurnStartingAfterAReplyDoesNotMoveTheView()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet(items: Items(false)));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var wanted = 0;
        vm.EndWanted += (_, _) => wanted++;
        vm.Busy = true;
        w.Rpc.On("session.get", SessionGet(items: Items(false), busy: true));
        await vm.LoadAsync();
        Assert.Equal(0, wanted);
    }

    [Fact]
    public async Task TheSameLastMessageAsksForTheEndOnce()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet(items: Items(true)));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        var wanted = 0;
        vm.EndWanted += (_, _) => wanted++;
        await vm.LoadAsync();
        await vm.LoadAsync();
        Assert.Equal(1, wanted);
    }

    [Fact]
    public void TheViewFollowsOnlyAtTheEnd()
    {
        var f = new ChatFollow();
        Assert.False(f.RowsChanged(0));
        Assert.True(f.RowsChanged(3));
        Assert.True(f.RowsChanged(4));

        f.Viewed(400, intermediate: true);
        Assert.False(f.AtEnd);
        Assert.False(f.RowsChanged(5));
        f.Viewed(400, intermediate: false);
        Assert.False(f.RowsChanged(0));
        Assert.False(f.RowsChanged(5));

        f.Viewed(30, intermediate: false);
        Assert.False(f.AtEnd);
        f.Viewed(2, intermediate: false);
        Assert.True(f.AtEnd);
        Assert.True(f.RowsChanged(6));

        f.Viewed(30, intermediate: false);
        Assert.True(f.AtEnd);
        f.Viewed(300, intermediate: false);
        Assert.False(f.AtEnd);
        Assert.True(f.Wanted());
        Assert.True(f.AtEnd);
        Assert.True(f.RowsChanged(7));
    }
}
