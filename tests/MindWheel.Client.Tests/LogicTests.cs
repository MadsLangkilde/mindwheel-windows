using System.Text.Json.Nodes;
using MindWheel.Client.Actions;
using MindWheel.Client.Config;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.Tests.Shared;

namespace MindWheel.Client.Tests;

public class ActionTests
{
    private static readonly JsonObject Catalog = Wire.ParseObject("""
        {"areas":["Overview","Factories"],"confirmsRisky":true,"actions":[
          {"name":"factory.stop","area":"Factories","about":"Stop a factory.","risk":"destructive",
           "input":{"type":"object","properties":{"factory":{"type":"string"},"scope":{"type":"string"}},"required":["factory"]}},
          {"name":"factory.create","area":"Factories","about":"Make one.","risk":"write",
           "input":{"properties":{"name":{"type":"string"},"max_parallel":{"type":"integer"},"pbis":{"type":"boolean"},"scopes":{"type":"array"},
             "questions":{"type":"string","enum":["whenUnsure","never"]},"hours":{"type":"number"}},"required":["name"]}},
          {"name":"overview","area":"Overview","about":"What needs you.","risk":"read"},
          {"name":"zzz.new","area":"Brand new","about":"Added later.","risk":"read"}]}
        """)!;

    [Fact]
    public void CatalogGroupsInTheEnginesOrder()
    {
        var c = ActionCatalog.Parse(Catalog);
        var groups = c.Grouped();
        Assert.Equal(["Overview", "Factories", "Brand new"], groups.Select(g => g.Area));
        Assert.Equal(["factory.create", "factory.stop"], groups[1].Actions.Select(a => a.Name));
        Assert.True(c.Find("factory.stop")!.IsRisky);
        Assert.Single(c.Grouped("stop").SelectMany(g => g.Actions));
        Assert.Equal("Factory stop", c.Find("factory.stop")!.Title);
        Assert.Equal(["factory", "scope"], c.Find("factory.stop")!.Params.Select(p => p.Name));
    }

    [Fact]
    public void FormChecksAndTypesValues()
    {
        var a = ActionCatalog.Parse(Catalog).Find("factory.create")!;
        var values = ActionForm.Initial(a.Params);
        Assert.Equal("Needed", ActionForm.Problems(a.Params, values)["name"]);
        values["name"] = "Bugs";
        values["max_parallel"] = "two";
        values["questions"] = "sometimes";
        values["hours"] = "1,5";
        var problems = ActionForm.Problems(a.Params, values);
        Assert.Equal("A whole number", problems["max_parallel"]);
        Assert.StartsWith("One of", problems["questions"]);
        values["max_parallel"] = "2";
        values["questions"] = "never";
        values["pbis"] = "true";
        values["scopes"] = "acme, android\nweb";
        Assert.Empty(ActionForm.Problems(a.Params, values));
        var p = ActionForm.ToParams(a.Params, values);
        Assert.Equal(2, p.Int("max_parallel"));
        Assert.Equal(1.5, p.Double("hours"));
        Assert.True(p.Bool("pbis"));
        Assert.Equal(["acme", "android", "web"], p.Strings("scopes"));
    }

    [Fact]
    public async Task RunnerConfirmsOrCancelsRiskyActions()
    {
        var rpc = new FakeRpc();
        rpc.NeedsConfirmation.Add("factory.stop");
        string? asked = null;
        var yes = new ActionRunner(rpc, q => { asked = q; return Task.FromResult(true); });
        Assert.Equal(ActionStatus.Done, (await yes.RunAsync("factory.stop", Wire.Of(("factory", "f1")))).Status);
        Assert.Equal("Really factory.stop?", asked);
        Assert.Single(rpc.CallsTo("action.confirm"));

        var no = new ActionRunner(rpc, _ => Task.FromResult(false));
        Assert.Equal(ActionStatus.Cancelled, (await no.RunAsync("factory.stop")).Status);
        Assert.Single(rpc.CallsTo("action.cancel"));
    }

    [Fact]
    public async Task VoiceFlagIsSentOnlyWhenTalking()
    {
        var rpc = new FakeRpc();
        var r = new ActionRunner(rpc, _ => Task.FromResult(true));
        await r.RunAsync("overview");
        await r.RunAsync("overview", voice: true);
        var calls = rpc.CallsTo("action.run").ToList();
        Assert.Null(calls[0].Bool("voice"));
        Assert.True(calls[1].Bool("voice"));
    }

    [Fact]
    public void DataViewShowsUnknownData()
    {
        var blocks = DataView.Blocks(Wire.ParseObject("""
            {"scope":"acme","count":2,"body":"A long text\nwith lines","items":[{"id":12,"title":"Fix login","state":"Active","type":"Bug"}],
             "sessions":[{"id":"s1","title":"Plan","space":"plan"}],"tags":["a","b"]}
            """));
        var fields = Assert.IsType<DataBlock.Fields>(blocks[0]);
        Assert.Contains(fields.Items, kv => kv.Key == "Scope");
        var rows = blocks.OfType<DataBlock.Rows>().ToList();
        Assert.Equal("#12 Fix login", rows[0].Items[0].Title);
        Assert.Equal(new DataLink.WorkItem(12), rows[0].Items[0].Link);
        Assert.IsType<DataLink.Session>(rows[1].Items[0].Link);
        Assert.Contains(blocks, b => b is DataBlock.Text { Label: "Tags" });
        Assert.Contains(blocks, b => b is DataBlock.Text { Label: "Body" });
    }
}

public class FactoryDraftTests
{
    private static FactoryConfig Config() => FactoryConfig.Parse(Wire.ParseObject("""
        {"factory":{"id":"f1","name":"Bugs","status":"never","running":false},"name":"Bugs",
         "rules":{"scopes":["acme"],"pbis":false,"futureKey":{"x":1},"until":785000000},
         "problems":["No tracker.",{"message":"Nothing to ask at."}],
         "options":{"scopes":[{"id":"acme","title":"Acme"}],"strategies":[{"slug":"","title":"No strategy"},{"slug":"tdd","title":"Test first"}],
           "checkpoints":[{"id":"planReady","title":"Plan ready","detail":"d","requires":[]},{"id":"beforePR","title":"Before PR","requires":["openPRs"]}],
           "maxParallel":[1,2,4]}}
        """)!);

    [Fact]
    public void ParsesConfigAndKeepsUnknownRules()
    {
        var c = Config();
        Assert.Equal(["No tracker.", "Nothing to ask at."], c.Problems);
        Assert.Equal("f1", c.Draft.Id);
        Assert.False(c.Draft.Pbis);
        Assert.True(c.Draft.Bugs);
        Assert.Equal([1, 2, 4], c.Options.MaxParallel);
        Assert.Equal(2, c.Options.Strategies.Count);
        Assert.Equal(FactoryChoices.Sprint, c.Options.Sprint);
        var saved = c.Draft.SetBool("pbis", true).WithMaxParallel(4).ForSave();
        Assert.Equal(1, saved.Obj("rules").Obj("futureKey").Int("x"));
        Assert.Equal(4, saved.Obj("rules").Int("maxParallel"));
        Assert.Equal("f1", saved.Str("id"));
    }

    [Fact]
    public void EditsReturnNewDraftsAndLeaveTheOldOne()
    {
        var d = Config().Draft;
        var e = d.ToggleScope("android").WithName("All bugs");
        Assert.Equal(["acme"], d.Scopes);
        Assert.Equal(["acme", "android"], e.Scopes);
        Assert.Equal("Bugs", d.Name);
    }

    [Fact]
    public void CheckpointsFollowDeliverySettings()
    {
        var c = Config();
        var d = c.Draft.SetBool("openPRs", false);
        Assert.Equal(["planReady"], d.AskableCheckpoints(c.Options.Checkpoints).Select(o => o.Id));
        d = d.SetBool("openPRs", true).WithCheckpoint("planReady", true).WithCheckpoint("beforePR", false);
        Assert.Equal(["missingKnowledge", "planReady"], d.Checkpoints.OrderBy(x => x));
    }

    [Fact]
    public void LocalProblems()
    {
        var d = new FactoryDraft(null, " ", new JsonObject())
            .SetBool("pbis", false).SetBool("bugs", false).SetChoice("questions", "checkpointsOnly")
            .WithStrategyRules([FactoryDraft.StrategyRule.New("tag")])
            .WithCustomAsks([FactoryDraft.CustomAsk.New("")]);
        var p = d.LocalProblems([new FactoryOption("beforePR", "PR", Requires: ["openPRs"])]);
        Assert.Contains("Give the factory a name.", p);
        Assert.Contains("Choose at least one project.", p);
        Assert.Contains("Pick PBIs, bugs or both.", p);
        Assert.Contains("Rule 1 needs a value.", p);
        Assert.Contains("Your ask 1 needs a title.", p);
        Assert.DoesNotContain("Tick at least one moment to ask, or turn asking off.", p);
        Assert.Contains("Tick at least one moment to ask, or turn asking off.", d.WithCheckpoint("beforePR", false).LocalProblems([new FactoryOption("beforePR", "PR")]));
    }

    [Fact]
    public void DatesReadSwiftSecondsAndWriteLikeTheOldValue()
    {
        var d = Config().Draft;
        Assert.Equal(new DateTimeOffset(2025, 11, 16, 15, 33, 20, TimeSpan.Zero), d.Until);
        var t = new DateTimeOffset(2026, 11, 23, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(t.ToUnixTimeSeconds() - FactoryDates.ReferenceOffset, d.WithUntil(t).Rules.Double("until"));
        Assert.Equal("2026-11-23T18:00:00Z", new FactoryDraft(null, "x", new JsonObject()).WithUntil(t).Rules.Str("until"));
    }

    [Fact]
    public void AskTextsAndOldCustomAsks()
    {
        var d = new FactoryDraft(null, "x", Wire.ParseObject("""{"customCheckpoints":["When the API changes"]}""")!);
        Assert.Equal("When the API changes", d.CustomAsks.Single().Title);
        var e = d.WithAskText("unsure", "  Ask me  ").WithAskText("beforePR", "");
        Assert.Equal("Ask me", e.AskTexts["unsure"]);
        Assert.False(e.AskTexts.ContainsKey("beforePR"));
    }
}

public class ProjectDraftTests
{
    private static ProjectsConfig Config() => ProjectsConfig.Parse(Wire.ParseObject("""
        {"current":"android","home":"~","projects":[{"id":"acme","title":"Acme Go",
          "locations":[{"name":"app","path":"~/code/app","exists":true,"repository":true},{"name":"web","path":"~/code/web","exists":false}],
          "scopes":[{"id":"acme","title":"Acme Go","wide":true,"paths":[]},{"id":"android","title":"Android","paths":["~/code/app"],"includes":["web"],"related":["other"]},
                    {"id":"web","title":"Web","paths":["~/code/web"]}]},
         {"id":"other","title":"Other","locations":[],"scopes":[{"id":"other","title":"Other","wide":true}]}]}
        """)!);

    [Fact]
    public void ParsesAndListsScopes()
    {
        var c = Config();
        Assert.Equal("android", c.Current);
        Assert.Equal(4, c.AllScopes.Count);
        Assert.False(c.Project("acme")!.Locations[1].Exists);
    }

    [Fact]
    public void RemovingAScopeCleansReferencesAndIsReported()
    {
        var original = Config().Project("acme")!;
        var d = ProjectDraft.From(original).RemoveScope("id:web");
        Assert.Empty(d.Scope("id:android")!.IncludeList);
        Assert.Equal(["web"], d.RemovedScopes(original).Select(s => s.Id));
        Assert.False(d.CanRemove("id:acme"));
        Assert.Same(d, d.RemoveScope("id:acme"));
    }

    [Fact]
    public void NewProjectFlow()
    {
        var d = ProjectDraft.New();
        Assert.Contains("Give the project a title.", d.Problems());
        d = d.WithTitle("Shop").WithNewId("my shop").AddLocation(@"C:\code\shop").AddLocation(@"C:\code\shop").AddScope("Shop").AddScope("Backend");
        Assert.Single(d.LocationList);
        Assert.Equal("shop", d.LocationList[0].Name);
        Assert.True(d.ScopeList[0].Wide);
        Assert.Contains("The id can't have spaces or slashes.", d.Problems());
        d = d.WithNewId("shop").TogglePath("new:2", @"C:\code\shop").SetWide("new:2");
        Assert.Empty(d.Problems());
        var save = d.ForSave();
        Assert.Equal("", save.Str("id"));
        Assert.Equal("shop", save.Obj("project").Str("newId"));
        var scopes = save.Obj("project").Objects("scopes");
        Assert.False(scopes[0].Bool("wide"));
        Assert.True(scopes[1].Bool("wide"));
        Assert.Null(scopes[0].Str("id"));
    }

    [Fact]
    public void DuplicateNamesAreProblems()
    {
        var d = ProjectDraft.New().WithTitle("x").AddLocation("/a/app").AddLocation("/b/App").AddScope("A").AddScope("a");
        var p = d.Problems();
        Assert.Contains("Two locations are called “app”.", p);
        Assert.Contains("Two scopes are called “A”.", p);
    }

    [Fact]
    public void RemovingALocationUnticksIt()
    {
        var d = ProjectDraft.From(Config().Project("acme")!).RemoveLocation("~/code/app");
        Assert.Empty(d.Scope("id:android")!.PathList);
    }
}

public class StructureTests
{
    [Fact]
    public void ParsesStructureAndGroupsRows()
    {
        var s = AppStructure.Parse(Wire.ParseObject("""
            {"scope":"acme","modes":[{"id":"plan","title":"Plan","sections":[
              {"id":"today","title":"Today","icon":"sun.max","count":3},{"id":"sessions","title":"Sessions","count":2,"needsYou":1},
              {"id":"research","title":"Research","group":"Planning","count":1},{"id":"facts","title":"Facts","group":"Planning"},
              {"id":"backlog","title":"Backlog","group":"Work","needsYou":true,"count":4}]},
             {"id":"build","title":"Build","sections":[{"id":"overview","title":"Overview"},{"id":"scope:android","title":"Android","group":"Sessions","count":4,"needsYou":1}]},
             {"id":"weird","sections":[]}]}
            """)!)!;
        Assert.Equal(5, s.NeedsYou(Mode.Plan));
        var groups = s.Grouped(Mode.Plan);
        Assert.Equal([null, "Planning", "Work"], groups.Select(g => g.Group));
        Assert.Equal("android", s.Sections(Mode.Build)[1].ScopeId);
    }

    [Fact]
    public void DefaultsFillMissingModes()
    {
        var s = AppStructure.Parse(Wire.ParseObject("""{"modes":[{"id":"plan","sections":[{"id":"today"}]}]}""")!)!.WithDefaults();
        Assert.Equal(["overview", "factories", "testing", "scope:"], s.Sections(Mode.Build).Select(x => x.Id));
        Assert.Null(AppStructure.Parse(new JsonObject()));
        Assert.DoesNotContain(AppStructure.Default(["facts"]).Sections(Mode.Plan), x => x.Id == "research");
    }

    private static SessionInfo S(string id, string space = "plan", string? kind = null, double updated = 1_763_800_000, bool archived = false, string state = "idle", string? scope = null, string? lead = null, string role = "solo") =>
        new(id, id, space, role, state, false, updated, 1, scope, kind, null, archived, null, lead);

    [Fact]
    public void PlanSessionsGroupByKindWithOlderAndArchivedApart()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_763_800_000);
        var g = SessionGroups.Plan([
            S("a", kind: "research"), S("b", kind: "assistant"), S("c", kind: "mystery"),
            S("old", kind: "research", updated: 1_763_800_000 - 20 * 86400),
            S("oldButWaiting", kind: "ideas", updated: 1_763_800_000 - 20 * 86400, state: "waiting"),
            S("arch", archived: true), S("build", space: "build"),
        ], now);
        Assert.Equal(["assistant", "research", "ideas", "mystery"], g.Groups.Select(x => x.Id));
        Assert.Equal("Mystery", g.Groups[3].Title);
        Assert.Equal(["old"], g.Older.Select(x => x.Id));
        Assert.Equal(["arch"], g.Archived.Select(x => x.Id));
        Assert.Equal(1, g.Groups[2].NeedsYou);
    }

    [Fact]
    public void BuildRowsNestHelpersAndHideTheOverseer()
    {
        var rows = SessionGroups.BuildRows([
            S("lead", "build", scope: "android", updated: 3), S("helper", "build", scope: "android", lead: "lead", updated: 4),
            S("other", "build", scope: "web"), S("over", "build", scope: "android", role: "overseer"), S("none", "build"),
        ], "android");
        Assert.Equal([("lead", 0), ("helper", 1)], rows.Select(r => (r.Session.Id, r.Indent)));
        Assert.Equal(["none"], SessionGroups.BuildRows([S("none", "build"), S("x", "build", scope: "a")], "").Select(r => r.Session.Id));
        Assert.Equal("From Research", SessionGroups.OriginTitle("acme/research/2026-auth"));
        Assert.Equal("From Goals", SessionGroups.OriginTitle("goals/run"));
    }

    [Fact]
    public void ChatLogFollowsSinceAndPendingMessages()
    {
        var log = new ChatLog();
        log.AddPending("Hello");
        Assert.True(log.Items.Single().Pending);
        Assert.False(log.Apply(Wire.ParseObject("""{"session":{"busy":true,"title":"T","state":"working"},"count":2,"items":[{"role":"user","text":"Hello "},{"role":"assistant","text":"Hi"}]}""")!, 0));
        Assert.Equal(2, log.Since);
        Assert.DoesNotContain(log.Items, i => i.Pending);
        Assert.True(log.Busy);
        Assert.False(log.Apply(Wire.ParseObject("""{"count":3,"items":[{"role":"assistant","text":"More"}]}""")!, 2));
        Assert.Equal(["Hello ", "Hi", "More"], log.Items.Select(i => i.Text));
        Assert.True(log.Apply(Wire.ParseObject("""{"count":1,"items":[]}""")!, 3));
        Assert.True(log.IsBehind(5));
        Assert.False(log.IsBehind(3));
    }
}

public sealed class MarkdownTextTests
{
    [Fact]
    public void EmphasisCodeLinksAndBulletsBecomeStyledPieces()
    {
        var pieces = MindWheel.Client.Structure.MarkdownText.Pieces("# Plan\n- **Bold** and *soft* with `code`\nSee [docs](https://example.invalid/d) or www.example.invalid, not [a file](mock.png).\n```\nlet x = 1\n```");
        Assert.Contains(pieces, p => p.Bold && p.Text == "Plan");
        Assert.Contains(pieces, p => p.Text.Contains("• "));
        Assert.Contains(pieces, p => p.Bold && p.Text == "Bold");
        Assert.Contains(pieces, p => p.Italic && p.Text == "soft");
        Assert.Contains(pieces, p => p.Code && p.Text == "code");
        Assert.Contains(pieces, p => p.Text == "docs" && p.Link?.Host == "example.invalid");
        Assert.Contains(pieces, p => p.Link?.ToString() == "https://www.example.invalid/");
        Assert.Contains(pieces, p => p.Text.Contains("a file") && p.Link is null);
        Assert.Contains(pieces, p => p.Code && p.Text == "let x = 1");
        Assert.DoesNotContain(pieces, p => p.Text.Contains("**") || p.Text.Contains('#') || p.Text.Contains("```"));
    }

    /// <summary>A fenced block, with a language or not, is one piece of its lines as written: the message's TextBlock wraps it, nothing scrolls sideways.</summary>
    [Fact]
    public void AFencedBlockKeepsItsLongLinesWhole()
    {
        var longLine = string.Join(" ", Enumerable.Repeat("a fairly long line of output", 12));
        var pieces = MindWheel.Client.Structure.MarkdownText.Pieces($"Here:\n```text\n{longLine}\nsecond\n```\nDone.");
        var code = Assert.Single(pieces, p => p.Code);
        Assert.Equal(longLine + "\nsecond", code.Text);
        Assert.DoesNotContain(pieces, p => p.Text.Contains("```") || p.Text.Contains("text\n"));
    }

    [Fact]
    public void PlainTextStaysAsItIs()
    {
        var pieces = MindWheel.Client.Structure.MarkdownText.Pieces("snake_case_name and 2 * 3 * 4");
        Assert.Equal("snake_case_name and 2 * 3 * 4", string.Concat(pieces.Select(p => p.Text)));
        Assert.DoesNotContain(pieces, p => p.Italic);
    }
}
