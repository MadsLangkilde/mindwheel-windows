using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Tests;

public class ProtocolTests
{
    [Fact]
    public void RequestRoundTrips()
    {
        var m = new RemoteMessage.Request("d1", "entries.list", Wire.Of(("scope", "acme"), ("section", "facts"), ("tags", new[] { "a", "b" })));
        var back = Assert.IsType<RemoteMessage.Request>(RemoteMessage.Decode(m.Encode()));
        Assert.Equal("d1", back.Id);
        Assert.Equal("entries.list", back.Method);
        Assert.Equal(["a", "b"], back.Params.Strings("tags"));
    }

    [Fact]
    public void DecodesTheFourShapes()
    {
        Assert.IsType<RemoteMessage.Response>(RemoteMessage.Decode("""{"id":"1","result":{"saved":true}}"""));
        var f = Assert.IsType<RemoteMessage.Failure>(RemoteMessage.Decode("""{"id":"1","error":{"code":"bad_params","message":"No."}}"""));
        Assert.Equal(("bad_params", "No."), (f.Code, f.Message));
        var e = Assert.IsType<RemoteMessage.Event>(RemoteMessage.Decode("""{"event":"session.changed","data":{"id":"s1","count":3}}"""));
        Assert.Equal(3, e.Data.Int("count"));
        var q = Assert.IsType<RemoteMessage.Request>(RemoteMessage.Decode("""{"id":"e4","method":"platform.speak","params":{"text":"Hi","id":"u1"}}"""));
        Assert.Equal("e4", q.Id);
    }

    [Fact]
    public void NumericIdsAndJunkAreHandled()
    {
        var r = Assert.IsType<RemoteMessage.Response>(RemoteMessage.Decode("""{"id":7,"result":{}}"""));
        Assert.Equal("7", r.Id);
        Assert.Null(RemoteMessage.Decode("not json"));
        Assert.Null(RemoteMessage.Decode("""{"result":{}}"""));
        Assert.Null(RemoteMessage.Decode("[1,2]"));
    }

    [Fact]
    public void FailureEncodesAsErrorObject()
    {
        var o = Wire.ParseObject(new RemoteMessage.Failure("e1", "unavailable", "No mic.").Encode())!;
        Assert.Equal("unavailable", o.Obj("error").Str("code"));
    }

    [Fact]
    public void BinaryFrameRoundTrips()
    {
        var f = BinaryFrame.Voice("c1", 5, [1, 2, 3], "pcm24k");
        var back = BinaryFrame.Decode(f.Encode())!;
        Assert.Equal("voice", back.Kind);
        Assert.Equal(5, back.Seq);
        Assert.Equal("pcm24k", back.Format);
        Assert.Equal(new byte[] { 1, 2, 3 }, back.Payload);
    }

    [Fact]
    public void BadBinaryFramesAreRejected()
    {
        Assert.Null(BinaryFrame.Decode(new byte[] { 0, 0 }));
        Assert.Null(BinaryFrame.Decode(new byte[] { 0, 0, 0, 50, 1 }));
        Assert.Null(BinaryFrame.Decode(new byte[] { 0x7f, 0, 0, 0 }));
    }

    [Fact]
    public void HelloReadsDesktopAdditions()
    {
        var h = HelloInfo.Parse(Wire.ParseObject("""
            {"name":"Desk","version":3,"brain":"Claude","scope":"android",
             "scopes":[{"id":"acme","title":"Acme Go","project":"acme","projectTitle":"Acme Go","wide":true},
                       {"id":"android","title":"Android","project":"acme","projectTitle":"Acme Go"}, {"title":"no id"}],
             "sections":["facts","decisions"],"desktop":true,"services":["platform.speak","platform.notify"]}
            """)!);
        Assert.True(h.Desktop);
        Assert.Equal(2, h.Scopes.Count);
        Assert.Equal(["platform.speak", "platform.notify"], h.Services);
        Assert.Equal("Acme Go · Android", h.Scopes[1].Label);
        var again = HelloInfo.Parse(h.ToJson());
        Assert.Equal(h.Scopes, again.Scopes);
        Assert.Equal(h.Services, again.Services);
    }

    [Fact]
    public void ScopesGroupWithProjectWideFirst()
    {
        var groups = Scopes.Grouped([new Scope("a", "Android", "p", "Proj"), new Scope("p", "Proj", "p", "Proj", true), new Scope("x", "Loose")]);
        Assert.Equal(2, groups.Count);
        Assert.Equal("p", groups[0].Scopes[0].Id);
        Assert.Null(groups[1].Title);
        Assert.Equal("a", Scopes.Resolve("a", "p", groups[0].Scopes));
        Assert.Equal("p", Scopes.Resolve("gone", "p", groups[0].Scopes));
    }

    [Fact]
    public void DesktopStateFollowsEngineHost()
    {
        var s = DesktopState.Parse(Wire.ParseObject("""
            {"mode":"build","scope":"acme","scopes":[],"notice":"Synced","loadError":"No kb.json in C:\\kb",
             "needsYou":{"count":1,"items":[{"id":"s1","title":"Lead","space":"build","state":"waiting","needsYou":true}]},
             "factories":[{"id":"f1","name":"Bugs","status":"running","maxParallel":2,"questionsMode":"whenUnsure","tasks":[],
               "questions":[{"id":"q","text":"Which?","options":["A"]}]}]}
            """)!);
        Assert.Equal("build", s.Mode);
        Assert.Equal(1, s.NeedsYou.Count);
        Assert.True(s.NeedsYou.Items[0].NeedsYou);
        Assert.Equal("running", s.Factories[0].Status);
        Assert.Equal(1, s.FactoryQuestions);
        Assert.StartsWith("No kb.json", s.LoadError);
        Assert.Equal(4, DesktopState.Parse(Wire.ParseObject("""{"needsYou":4}""")!).NeedsYou.Count);
        Assert.Null(DesktopState.Parse(new JsonObject()).LoadError);
    }

    [Fact]
    public void EntriesAndSessionsParse()
    {
        var e = EntrySummary.Parse(Wire.ParseObject("""
            {"id":"acme/facts/x","section":"facts","scope":"acme","title":"X","date":"2026-11-20","summary":"s","tags":["auth"],
             "fields":{"status":"open","owner":"Me","work_item":1234}}
            """)!);
        Assert.Equal("1234", e.Field("work_item"));
        Assert.Null(e.Field("due"));

        var s = SessionInfo.Parse(Wire.ParseObject("""
            {"id":"link:goals/run","title":"Coach","space":"plan","role":"linked","state":"idle","busy":false,"updated":1763600000.5,
             "count":4,"kind":"goals","kindTitle":"Goals","archived":false,"link":{"screen":"goals","id":"run"}}
            """)!);
        Assert.True(s.IsLink);
        Assert.Equal("goals", s.LinkScreen);
        Assert.False(s.NeedsYou);
        Assert.True(SessionInfo.Parse(Wire.ParseObject("""{"id":"s","state":"waiting"}""")!).NeedsYou);
        Assert.False(SessionInfo.Parse(Wire.ParseObject("""{"id":"s","state":"waiting","archived":true}""")!).NeedsYou);
    }

    [Fact]
    public void PullRequestReadsSnakeCase()
    {
        var pr = PullRequest.Parse(Wire.ParseObject("""
            {"id":42,"title":"Login","repo":"app","repo_id":"r","scope":"acme","url":"u","draft":false,"author":"A","source":"feat","target":"main",
             "created":"2026-11-20","merge_status":"succeeded","auto_complete":true,
             "reviewers":[{"name":"B","vote":10,"required":true,"vote_name":"Approved"}],"work_items":["12"],"open_threads":1,"threads_total":3,
             "policies":[],"blockers":["1 open thread"],"strategies":["squash"],"keep_branch":false,
             "description":"d","threads":[{"id":7,"status":"active","file":"","line":null,"published":true,"comments":[{"id":1,"author":"B","content":"Why?","date":"d"}]}]}
            """)!);
        Assert.False(pr.ReadyToComplete);
        Assert.Equal("Approved", pr.Reviewers[0].VoteName);
        Assert.True(pr.Threads[0].IsGeneral);
        Assert.Equal("Why?", pr.Threads[0].Comments[0].Content);
    }

    [Fact]
    public void TestStatusAndReviewCardParse()
    {
        var t = TestStatus.Parse(Wire.ParseObject("""
            {"targets":[{"id":"android","type":"android","title":"App","method":"apk","methodTitle":"Install on phone","ready":false,"unavailable":"Needs a Mac",
              "checklist":[{"id":"sdk","title":"Android SDK","status":"missing","help":"Install it"}]}],
             "compatibility":{"checked":true,"good":false,"findings":[{"title":"iOS","detail":"Needs a Mac","canStill":"Edit code","cannot":"Build"}]},
             "deliveries":[{"id":"d1","scope":"acme","target":"android","kind":"apk","title":"Build 3","size":1024}]}
            """)!);
        Assert.Equal("missing", t.Targets[0].Checklist[0].Status);
        Assert.Equal("Needs a Mac", t.Targets[0].Unavailable);
        Assert.False(t.Targets[0].CanDeliver);
        Assert.False(t.Compatibility.Good);
        Assert.Equal(1024, t.Deliveries[0].Size);

        var c = ReviewCard.Parse(Wire.ParseObject("""
            {"id":"c1","scope":"acme","title":"Login","summary":"Done","workItem":12,"tests":{"passed":10,"failed":1,"lines":["x failed"]},
             "images":[{"title":"Home","path":"home.png","before":"home-old.png"}],"actions":["approve","change"]}
            """)!);
        Assert.Equal("12", c.WorkItem);
        Assert.Equal(1, c.Failed);
        Assert.Equal("home-old.png", c.Images[0].Before);
    }

    [Fact]
    public void ActionDataShapesParse()
    {
        var plan = TodayPlan.Parse(Wire.ParseObject("""
            {"day":"2026-11-23","today":[{"item":0,"text":"Ship","done":false,"notRelevant":false}],"toDecide":[{"item":1,"text":"Hire?","done":true}],"sideGoal":[]}
            """)!);
        Assert.True(plan.ToDecide[0].Done);
        var f = Factory.Parse(Wire.ParseObject("""
            {"id":"f","name":"Bugs","status":"running","progress":0.5,"maxParallel":2,"questionsMode":"whenUnsure",
             "tasks":[{"workItem":3,"title":"Fix","session":"s1","milestone":"planReady"}],"questions":[{"id":"q","text":"Which?","options":["A","B"],"workItem":3}]}
            """)!);
        Assert.True(f.IsRunning);
        Assert.Equal(["A", "B"], f.Questions[0].Options);
        var ev = CalendarEvent.Parse(Wire.ParseObject("""{"id":"m","title":"Standup","start":"2026-11-23T09:30:00+01:00","online":"teams","status":"scheduled"}""")!);
        Assert.True(ev.Online);
        Assert.Equal("09:30", CalendarEvent.Clock(ev.Start));
        var o = OverviewData.Parse(Wire.ParseObject("""{"scope":"acme","proposedFacts":[{"id":1},{"id":2}],"followupsMine":3,"sessionsWaiting":[{"id":"s"}]}""")!);
        Assert.Equal(2, o.ProposedFacts);
        Assert.Single(o.SessionsWaiting);
    }

    [Fact]
    public void WireReadersAreLenient()
    {
        var o = Wire.ParseObject("""{"n":"12","d":1.5,"b":"yes","s":["x"],"one":"y","nul":null}""")!;
        Assert.Equal(12, o.Int("n"));
        Assert.Equal(1, o.Int("d"));
        Assert.Null(o.Bool("b"));
        Assert.Equal(["y"], o.Strings("one"));
        Assert.Empty(o.Strings("nul"));
        Assert.Null(o.Str("missing"));
        Assert.Equal("Max parallel", Wire.Humanize("max_parallel"));
        Assert.Equal("Open PRs", Wire.Humanize("openPRs".Replace("PRs", "Prs")));
        Assert.False(Wire.Of(("a", null), ("b", 1)).ContainsKey("a"));
    }
    [Fact]
    public void ATrackerAskAndRulesReadLeniently()
    {
        var s = SessionInfo.Parse(Wire.ParseObject("""
            {"id":"s1","title":"Pay","space":"build","state":"waiting",
             "trackerAsk":{"workItem":7,"type":"Bug","event":"merged","current":"Active","suggested":" ","states":[{"name":"Active"},{"name":"Closed","category":"Completed"},{"name":"Gone","category":"Removed"},{"category":"Proposed"}],"remember":[{"title":"Every time for Bugs in Shop"},{"title":""}]}}
            """)!);
        var a = Assert.IsType<TrackerAsk>(s.TrackerAsk);
        Assert.Equal("Move #7 on the board?", a.Question);
        Assert.Null(a.Suggested);
        Assert.Equal(["Closed"], a.OtherStates);
        Assert.Single(a.Remember);
        Assert.Null(SessionInfo.Parse(Wire.ParseObject("""{"id":"s2","trackerAsk":{"title":"no number"}}""")!).TrackerAsk);

        var set = TrackerRuleSet.Parse(Wire.ParseObject("""{"rules":[{"id":"r1","event":"pr","scope":null,"type":"","action":"set","state":"In Review","sentence":"x"},{"event":"start"}],"projects":[{"scope":"shop","types":[{"name":"Bug","states":[]},{"name":""}]}]}""")!);
        var r = Assert.Single(set.Rules);
        Assert.Null(r.Scope);
        Assert.Null(r.Type);
        Assert.Equal("In Review", r.State);
        Assert.Equal(TrackerRuleSet.StandardEvents, set.Events);
        Assert.Equal("shop", Assert.Single(set.Projects).Title);
        Assert.Single(set.Projects[0].Types);
    }
}
