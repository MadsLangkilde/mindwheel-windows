using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;

namespace MindWheel.ViewModels.Tests;

/// <summary>Always Allow on refusals and its list in Settings; a session's question about its work item on the board; Settings → Work Item States.</summary>
public sealed class TrackerAndAllowTests
{
    private const string Ask = """
        {"workItem":4211,"title":"Apple Pay in checkout","type":"Product Backlog Item","event":"start","current":"New","suggested":"Active",
         "states":[{"name":"New","category":"Proposed"},{"name":"Active","category":"InProgress"},{"name":"Resolved","category":"Resolved"},
                   {"name":"Done","category":"Completed"},{"name":"Removed","category":"Removed"}],
         "tags":["web"],"scope":"shop","scopeTitle":"Shop","tracker":"Azure DevOps",
         "question":"Implementation started on #4211 “Apple Pay in checkout” (Product Backlog Item, New in Azure DevOps). Move it on the board?",
         "remember":[{"title":"Every time for PBIs in Shop"},{"title":"Every time for PBIs tagged web in Shop","tag":"web"}],
         "reason":"Your rule says Committed, which PBIs here don't have."}
        """;

    private static JsonObject SessionGet(string extra = "", string items = "[]") => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Apple Pay","space":"build","state":"waiting","busy":false{{extra}}},"count":0,"items":{{items}}}
        """)!;

    // Always Allow

    [Fact]
    public async Task AlwaysAllowInTheSessionAsksForEverySession()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Wire.ParseObject("""{"session":{"id":"s1","title":"Build","space":"build","state":"blocked","busy":false},"denials":["Bash(npm run build)"],"count":0,"items":[]}""")!);
        w.Rpc.Action("session.allow_always", new JsonObject(), "Allowed it for every session.");
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        Assert.True(vm.HasDenials);
        await vm.AllowAlwaysCommand.ExecuteAsync(null);
        Assert.Equal("s1", Assert.Single(w.Rpc.ActionsNamed("session.allow_always")).Str("id"));
        Assert.Empty(w.Rpc.ActionsNamed("session.allow"));
        Assert.Equal("Allowed it for every session.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AlwaysAllowOnANeedsYouCard()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Wire.ParseObject("""{"session":{"id":"s2","title":"Build","space":"build","state":"blocked","busy":false},"denials":["Bash(npm run build)"],"count":0,"items":[]}""")!);
        var reloaded = 0;
        var card = new NeedsYouCardViewModel(w.Services, SessionInfo.Parse(Wire.ParseObject("""{"id":"s2","title":"Build","space":"build","state":"blocked"}""")!), () => { reloaded++; return Task.CompletedTask; });
        await card.LoadAsync();
        Assert.True(card.HasDenials);
        await card.AllowAlwaysCommand.ExecuteAsync(null);
        Assert.Equal("s2", Assert.Single(w.Rpc.ActionsNamed("session.allow_always")).Str("id"));
        Assert.Equal(1, reloaded);
    }

    [Fact]
    public async Task SettingsListWhatIsAlwaysAllowedAndRemoveSendsTheRest()
    {
        var w = new TestWorld();
        w.Rpc.Action("tools.always_allowed", p => new JsonObject { ["tools"] = p["set"]?.DeepClone() ?? new JsonArray("Bash(git:*)", "Bash(npm:*)", "WebFetch") });
        var vm = new SettingsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.True(vm.HasAlwaysAllowed);
        Assert.Equal(["git commands", "npm commands", "WebFetch"], vm.AlwaysAllowed.Select(r => r.Label));
        Assert.False(vm.AlwaysAllowedIsEmpty);

        await vm.RemoveAlwaysAllowedCommand.ExecuteAsync(vm.AlwaysAllowed[1]);
        var set = w.Rpc.ActionsNamed("tools.always_allowed").Last()["set"]!.AsArray().Select(n => n!.GetValue<string>());
        Assert.Equal(["Bash(git:*)", "WebFetch"], set);
        Assert.Equal(["Bash(git:*)", "WebFetch"], vm.AlwaysAllowed.Select(r => r.Pattern));
        Assert.Contains("npm commands", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AnEngineWithoutAlwaysAllowHidesTheList()
    {
        var w = new TestWorld();
        w.Rpc.FailingAction("tools.always_allowed", "No such action.");
        var vm = new SettingsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.False(vm.HasAlwaysAllowed);
    }

    [Fact]
    public void AllowedToolsReadAsWhatTheyLetRun()
    {
        Assert.Equal("git commands", AllowedTools.Label("Bash(git:*)"));
        Assert.Equal("npm run build commands", AllowedTools.Label("Bash(npm run build)"));
        Assert.Equal("shell commands", AllowedTools.Label("Bash()"));
        Assert.Equal("Edit", AllowedTools.Label("Edit"));
    }

    // The board question

    [Fact]
    public async Task TheSessionShowsTheBoardQuestionAndMovesItAsARuleForTheTag()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        w.Rpc.Action("session.tracker", new JsonObject(), "Moved #4211 to Active in Azure DevOps.");
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();

        Assert.True(vm.HasTrackerAsk);
        var ask = vm.TrackerAsk!;
        Assert.StartsWith("Implementation started on #4211", ask.Question);
        Assert.True(ask.HasReason);
        Assert.Equal("Set to Active", ask.PrimaryTitle);
        Assert.Equal("Move #4211 on the board?", ask.Headline);
        Assert.Equal("PBI · New · Azure DevOps", ask.WhereItIs);
        Assert.Equal("Implementation started.", ask.Happening);
        Assert.Equal("Another State…", ask.OthersTitle);
        Assert.False(ask.HasOtherColumns);
        Assert.Equal(["Active", "Resolved", "Done"], ask.OtherStates);
        Assert.False(ask.TypesState);
        Assert.Equal([TrackerAskViewModel.JustOnce, "Every time for PBIs in Shop", "Every time for PBIs tagged web in Shop"], ask.Remember.Select(r => r.Title));
        Assert.True(ask.Remember[0].IsSelected);

        var loads = w.Rpc.CallsTo("session.get").Count();
        ask.Remember[2].PickCommand.Execute(null);
        Assert.False(ask.Remember[0].IsSelected);
        Assert.True(ask.Remember[2].IsSelected);
        await ask.MoveSuggestedCommand.ExecuteAsync(null);

        var call = Assert.Single(w.Rpc.ActionsNamed("session.tracker"));
        Assert.Equal("s1", call.Str("id"));
        Assert.Equal("Active", call.Str("state"));
        Assert.Equal("always", call.Str("remember"));
        Assert.Equal("web", call.Str("tag"));
        Assert.Null(call["leave"]);
        Assert.Equal("Moved #4211 to Active in Azure DevOps.", w.Services.Notices.Text);
        Assert.True(w.Rpc.CallsTo("session.get").Count() > loads);
    }

    [Fact]
    public async Task LeaveItJustThisOnceAndAnotherState()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();

        await vm.TrackerAsk!.LeaveCommand.ExecuteAsync(null);
        var leave = w.Rpc.ActionsNamed("session.tracker").Last();
        Assert.True(leave.Bool("leave"));
        Assert.Equal("once", leave.Str("remember"));
        Assert.Null(leave["state"]);
        Assert.Null(leave["tag"]);

        vm.TrackerAsk!.Remember[1].PickCommand.Execute(null);
        await vm.TrackerAsk!.MoveToCommand.ExecuteAsync("Resolved");
        var other = w.Rpc.ActionsNamed("session.tracker").Last();
        Assert.Equal("Resolved", other.Str("state"));
        Assert.Equal("always", other.Str("remember"));
        Assert.Null(other["tag"]);
    }

    [Fact]
    public async Task WithoutKnownStatesTheStateIsTyped()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet(""","trackerAsk":{"workItem":12,"type":"Story","event":"pr","current":"In Progress","states":[],"tags":[],"scope":"web","scopeTitle":"Web","tracker":"Jira","question":"A pull request is made for #12. Move it?","remember":[{"title":"Every time for Stories in Web"}]}"""));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var ask = vm.TrackerAsk!;
        Assert.False(ask.HasPrimary);
        Assert.False(ask.HasOtherStates);
        Assert.True(ask.TypesState);
        Assert.False(ask.CanMoveTyped);
        ask.Typed = "  In Review ";
        Assert.True(ask.CanMoveTyped);
        await ask.MoveTypedCommand.ExecuteAsync(null);
        Assert.Equal("In Review", w.Rpc.ActionsNamed("session.tracker").Single().Str("state"));
    }

    [Fact]
    public async Task ARefusedAnswerKeepsTheCard()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        w.Rpc.FailingAction("session.tracker", "Azure DevOps refused the move.");
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var ask = vm.TrackerAsk!;
        await ask.MoveSuggestedCommand.ExecuteAsync(null);
        Assert.Equal(NoticeKind.Problem, w.Services.Notices.Kind);
        Assert.Equal("Azure DevOps refused the move.", w.Services.Notices.Text);
        Assert.Same(ask, vm.TrackerAsk);
        Assert.True(ask.IsIdle);
    }

    [Fact]
    public async Task TheCardGoesWhenTheSessionNoLongerAsks()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}"));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        Assert.True(vm.HasTrackerAsk);
        w.Rpc.On("session.get", SessionGet());
        await vm.LoadAsync();
        Assert.False(vm.HasTrackerAsk);
        Assert.Null(vm.TrackerAsk);
    }

    [Fact]
    public async Task ANeedsYouCardAskingOnlyAboutTheBoardHasItsButtonsAndNoReplyBox()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet($",\"trackerAsk\":{Ask}", """[{"role":"assistant","text":"I've started on the checkout."}]"""));
        var session = SessionInfo.Parse(Wire.ParseObject($$"""{"id":"s1","title":"Apple Pay","space":"build","state":"waiting","needsYou":true,"trackerAsk":{{Ask}}}""")!);
        Assert.NotNull(session.TrackerAsk);
        var card = new NeedsYouCardViewModel(w.Services, session, () => Task.CompletedTask);
        await card.LoadAsync();
        Assert.True(card.ShowsTrackerAsk);
        Assert.True(card.AsksOnlyAboutTheBoard);
        Assert.False(card.ShowsReply);
        Assert.False(card.ShowsTail);
        Assert.False(card.CanDismiss);
        await card.TrackerAsk!.MoveToCommand.ExecuteAsync("Active");
        Assert.Equal("s1", w.Rpc.ActionsNamed("session.tracker").Single().Str("id"));
    }

    [Fact]
    public async Task ANeedsYouCardWithItsOwnQuestionShowsTheQuestionFirst()
    {
        var w = new TestWorld();
        const string reply = "Which provider?\n\n```choices\n- Stripe\n- Adyen\n```";
        w.Rpc.On("session.get", SessionGet($",\"asking\":0,\"trackerAsk\":{Ask}", $$"""[{"role":"assistant","text":{{System.Text.Json.JsonSerializer.Serialize(reply)}}}]"""));
        var session = SessionInfo.Parse(Wire.ParseObject($$"""{"id":"s1","title":"Apple Pay","space":"build","state":"waiting","needsYou":true,"asking":0,"trackerAsk":{{Ask}}}""")!);
        var card = new NeedsYouCardViewModel(w.Services, session, () => Task.CompletedTask);
        await card.LoadAsync();
        Assert.True(card.HasChoices);
        Assert.False(card.ShowsTrackerAsk);
        Assert.True(card.ShowsReply);
    }

    // Settings → Work Item States

    private const string Rules = """
        {"rules":[
           {"id":"r1","event":"merged","scope":null,"type":"Bug","tag":null,"action":"set","state":"Resolved","sentence":"When **it is merged** on a **Bug** in **all projects** → **Move to Resolved**","created":3},
           {"id":"r2","event":"start","scope":"shop","type":null,"tag":null,"action":"set","state":"Active","sentence":"When **work starts** in **Shop** → **Move to Active**","created":1},
           {"id":"r3","event":"start","scope":null,"type":null,"tag":"hotfix","action":"ask","sentence":"When **work starts** on items tagged **hotfix** → **Ask me**","created":2},
           {"id":"r4","event":"pr","scope":"app","type":null,"tag":null,"action":"leave","sentence":"When **a pull request is made** in **App** → **Leave it**","created":4}],
         "events":[{"id":"start","title":"Work starts"},{"id":"pr","title":"A pull request is made"},{"id":"merged","title":"It is merged"}],
         "projects":[{"scope":"shop","title":"Shop","tracker":"Azure DevOps","types":[
             {"name":"Product Backlog Item","states":[{"name":"New","category":"Proposed"},{"name":"Active","category":"InProgress"},{"name":"Removed","category":"Removed"}]},
             {"name":"Bug","states":[{"name":"New","category":"Proposed"},{"name":"Resolved","category":"Resolved"}]}]},
           {"scope":"app","title":"App","tracker":"Jira","types":[]}]}
        """;

    private static TestWorld RulesWorld()
    {
        var w = new TestWorld();
        w.Rpc.Action("tracker.rules", p =>
        {
            var data = Wire.ParseObject(Rules)!;
            if (p.Obj("set") is { } set)
            {
                var rules = data["rules"]!.AsArray();
                var id = set.Str("id") ?? "r9";
                var existing = rules.OfType<JsonObject>().FirstOrDefault(r => r.Str("id") == id);
                if (existing is not null) rules.Remove(existing);
                rules.Add(new JsonObject { ["id"] = id, ["event"] = set.Str("event"), ["scope"] = set["scope"]?.DeepClone(), ["type"] = set["type"]?.DeepClone(),
                    ["tag"] = set["tag"]?.DeepClone(), ["action"] = set.Str("action"), ["state"] = set["state"]?.DeepClone(),
                    ["sentence"] = $"When **{set.Str("event")}** → **{set.Str("action")} {set.Str("state")}**", ["created"] = 9 });
            }
            if (p.Str("remove") is { } gone)
            {
                var rules = data["rules"]!.AsArray();
                rules.Remove(rules.OfType<JsonObject>().First(r => r.Str("id") == gone));
            }
            return data;
        });
        return w;
    }

    [Fact]
    public async Task RulesAreGroupedByProjectWithAllProjectsFirstInEventOrder()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        Assert.False(vm.IsEmpty);
        Assert.Equal(["All Projects", "App", "Shop"], vm.Groups.Select(g => g.Title));
        Assert.Equal(["r3", "r1"], vm.Groups[0].Rules.Select(r => r.Rule.Id));
        Assert.Equal("When it is merged on a Bug in all projects → Move to Resolved", vm.Groups[0].Rules[1].PlainSentence);
        Assert.Equal(["", "shop", "app"], vm.Projects.Select(p => p.Id));
        Assert.Equal(["start", "pr", "merged"], vm.Events.Select(e => e.Id));
    }

    [Fact]
    public async Task NoRulesSaysHowToGetOne()
    {
        var w = new TestWorld();
        w.Rpc.Action("tracker.rules", Wire.ParseObject("""{"rules":[],"events":[],"projects":[]}""")!);
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Groups);
        Assert.Equal(3, vm.Events.Count);
    }

    [Fact]
    public async Task AddingARuleOffersTheProjectsTypesAndStates()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        vm.AddCommand.Execute(null);
        Assert.True(vm.IsEditing);
        Assert.Equal("Add Rule", vm.SaveTitle);
        Assert.Equal("ask", vm.EditAction);
        Assert.True(vm.CanSave);

        vm.EditScope = "shop";
        Assert.Contains(w.Rpc.ActionsNamed("tracker.rules"), p => p.Str("scope") == "shop");
        Assert.Equal(["", "Product Backlog Item", "Bug"], vm.Types.Select(t => t.Id));
        vm.EditType = "Product Backlog Item";
        vm.EditAction = TrackerRulesViewModel.Move;
        Assert.True(vm.PicksTarget);
        Assert.Equal(["New", "Active"], vm.States);
        Assert.False(vm.CanSave);
        Assert.Equal("Choose…", vm.TargetTitle);
        vm.PickTargetCommand.Execute(vm.Targets.Single(t => t.Title == "Active"));
        Assert.Equal("Active", vm.TargetTitle);
        vm.EditTag = " web ";
        await vm.SaveCommand.ExecuteAsync(null);

        var set = w.Rpc.ActionsNamed("tracker.rules").Last().Obj("set")!;
        Assert.Null(set["id"]);
        Assert.Equal("start", set.Str("event"));
        Assert.Equal("shop", set.Str("scope"));
        Assert.Equal("Product Backlog Item", set.Str("type"));
        Assert.Equal("web", set.Str("tag"));
        Assert.Equal("set", set.Str("action"));
        Assert.Equal("Active", set.Str("state"));
        Assert.False(vm.IsEditing);
        Assert.StartsWith("Added: When start", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AProjectWithoutKnownStatesTakesATypedStateAndCommonTypes()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        vm.AddCommand.Execute(null);
        vm.EditScope = "app";
        Assert.Equal(["", .. TrackerRulesViewModel.CommonTypes], vm.Types.Select(t => t.Id));
        vm.EditAction = TrackerRulesViewModel.Move;
        Assert.True(vm.TypesState);
        Assert.False(vm.PicksState);
    }

    [Fact]
    public async Task EditingKeepsTheRulesIdAndRemoveDeletesIt()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        var shop = vm.Groups.Single(g => g.Title == "Shop").Rules.Single();
        vm.EditCommand.Execute(shop);
        Assert.Equal("Save", vm.SaveTitle);
        Assert.Equal("shop", vm.EditScope);
        Assert.Equal("Active", vm.EditState);
        vm.EditAction = "leave";
        await vm.SaveCommand.ExecuteAsync(null);
        var set = w.Rpc.ActionsNamed("tracker.rules").Last().Obj("set")!;
        Assert.Equal("r2", set.Str("id"));
        Assert.Equal("leave", set.Str("action"));
        Assert.Null(set["state"]);
        Assert.StartsWith("Saved: ", w.Services.Notices.Text);

        var app = vm.Groups.Single(g => g.Title == "App").Rules.Single();
        await vm.RemoveCommand.ExecuteAsync(app);
        Assert.Equal("r4", w.Rpc.ActionsNamed("tracker.rules").Last().Str("remove"));
        Assert.DoesNotContain(vm.Groups, g => g.Title == "App");
        Assert.Equal("Removed the rule. MindWheel asks again in its place.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AListEmptiedWhileItsItemsAreReplacedKeepsTheChoice()
    {
        var w = RulesWorld();
        var vm = new TrackerRulesViewModel(w.Services);
        await vm.LoadAsync();
        vm.AddCommand.Execute(null);
        vm.EditType = "Bug";
        vm.EditType = null!;
        Assert.Equal("Bug", vm.EditType);
        vm.EditEvent = null!;
        Assert.Equal("start", vm.EditEvent);
    }

    [Fact]
    public void TheSettingsPageOpensFromItsSection()
    {
        var w = new TestWorld();
        Assert.IsType<TrackerRulesViewModel>(Shell.PageFactory.Create("workItemStates", "Work Item States", Client.Structure.Mode.Build, w.Services, null));
    }
}
