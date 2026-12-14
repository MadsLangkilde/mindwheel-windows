using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Knowledge;
using MindWheel.ViewModels.Plan;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

public class PlanTests
{
    private static JsonObject Entries(params (string Id, string Status, string[] Tags)[] list) => Wire.Of(("entries",
        list.Select(e => Wire.Of(("id", e.Id), ("section", "ideas"), ("title", "T " + e.Id), ("tags", e.Tags), ("fields", Wire.Of(("status", e.Status))))).ToList()));

    [Fact]
    public async Task TodayTicksAndUndoesOnFailure()
    {
        var w = new TestWorld();
        w.Rpc.Action("today.plan", Wire.ParseObject("""{"day":"2026-11-23","today":[{"item":0,"text":"Ship","done":false}],"toDecide":[],"sideGoal":[]}""")!);
        var vm = new TodayViewModel(w.Services);
        await vm.LoadAsync();
        Assert.False(vm.IsEmpty);
        var item = vm.Today.Single();
        await vm.ToggleCommand.ExecuteAsync(item);
        Assert.True(item.Done);
        Assert.Equal(0, w.Rpc.ActionsNamed("today.check").Single().Int("item"));
        w.Rpc.FailingAction("today.check", "The plan changed.");
        await vm.ToggleCommand.ExecuteAsync(item);
        Assert.True(item.Done);
        Assert.Equal("The plan changed.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task EmptyAndErrorStates()
    {
        var w = new TestWorld();
        w.Rpc.Action("today.plan", Wire.Of(("day", "x")));
        var vm = new TodayViewModel(w.Services);
        await vm.LoadAsync();
        Assert.True(vm.IsEmpty);
        Assert.Contains("morning routine", vm.EmptyText);
        w.Rpc.IsOpen = false;
        await vm.LoadAsync();
        Assert.Equal(Messages.Offline, vm.Error);
    }

    [Fact]
    public async Task EntryListFiltersByTagsAndOffersTheSectionsCommands()
    {
        var w = new TestWorld();
        w.Rpc.On("entries.list", Entries(("a", "new", ["auth"]), ("b", "shelved", ["ui", "auth"])));
        var vm = new EntryListViewModel(w.Services, "ideas", "Ideas");
        await vm.LoadAsync();
        Assert.Equal(["auth", "ui"], vm.TagChips.Select(t => t.Tag));
        Assert.Contains(vm.Entries[0].Commands, c => c.Title == "Shelve");
        Assert.DoesNotContain(vm.Entries[1].Commands, c => c.Title == "Shelve");
        await vm.ToggleTagCommand.ExecuteAsync(vm.TagChips[1]);
        Assert.Equal(["ui"], w.Rpc.CallsTo("entries.list").Last().Strings("tags"));
        Assert.Equal("acme", w.Rpc.CallsTo("entries.list").Last().Str("scope"));
        await vm.RunAsync(vm.Entries[0], vm.Entries[0].Commands.First(c => c.Title == "Turn into fact"));
        var p = w.Rpc.ActionsNamed("idea.turn").Single();
        Assert.Equal(("a", "fact"), (p.Str("id"), p.Str("into")));
        Assert.Equal("Done.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task InboxUsesItsMethods()
    {
        var w = new TestWorld();
        w.Rpc.On("entries.list", Entries(("i1", "", [])));
        w.Rpc.On("inbox.approve", Wire.Of(("done", true)));
        var vm = new EntryListViewModel(w.Services, "inbox", "Inbox");
        await vm.LoadAsync();
        Assert.False(vm.CanCreate);
        await vm.RunAsync(vm.Entries[0], vm.Commands[0]);
        Assert.Equal(["i1"], w.Rpc.CallsTo("inbox.approve").Single().Strings("ids"));
    }

    [Theory]
    [InlineData("research", "research.start", "question")]
    [InlineData("discussions", "discussion.start", "look_for")]
    [InlineData("facts", "fact.propose", "title")]
    public async Task CreatingUsesTheSectionsOwnAction(string section, string action, string key)
    {
        var w = new TestWorld();
        w.Rpc.On("entries.list", Entries());
        var vm = new EntryListViewModel(w.Services, section, section);
        vm.NewTitle = "How do refunds work?";
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Equal("How do refunds work?", w.Rpc.ActionsNamed(action).Single().Str(key));
        Assert.Equal("", vm.NewTitle);
    }

    [Fact]
    public async Task ReferencesTellLinksFromNotes()
    {
        var w = new TestWorld();
        w.Rpc.On("entries.list", Entries());
        var vm = new EntryListViewModel(w.Services, "references", "References") { NewTitle = "Spec", NewSummary = "https://example.com/spec" };
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Equal("https://example.com/spec", w.Rpc.ActionsNamed("reference.save").Single().Str("url"));
    }

    [Fact]
    public async Task NewEntriesUseEntryNewAndGetSelected()
    {
        var w = new TestWorld();
        w.Rpc.On("entries.list", Entries(("acme/decisions/x", "", [])));
        w.Rpc.On("entry.new", Wire.Of(("id", "acme/decisions/x")));
        w.Rpc.On("entry.get", Wire.ParseObject("""{"id":"acme/decisions/x","frontmatter":{"title":"Use Postgres","status":"decided","tags":["db"]},"body":"Because."}""")!);
        var vm = new EntryListViewModel(w.Services, "decisions", "Decisions") { NewTitle = "Use Postgres" };
        await vm.CreateCommand.ExecuteAsync(null);
        Assert.Equal("decisions", w.Rpc.CallsTo("entry.new").Single().Str("section"));
        Assert.NotNull(vm.Detail);
        await vm.Detail!.LoadAsync();
        Assert.Equal("Because.", vm.Detail.Body);
    }

    [Fact]
    public async Task EntryDetailSavesOnlyWhatChanged()
    {
        var w = new TestWorld();
        w.Rpc.On("entry.get", Wire.ParseObject("""{"id":"e","frontmatter":{"title":"Old","owner":"Me","tags":["a"]},"body":"Body","extra":{"linked":[{"id":"f2"}]}}""")!);
        w.Rpc.On("entry.save", Wire.Of(("saved", true)));
        var vm = new EntryDetailViewModel(w.Services, "e");
        await vm.LoadAsync();
        Assert.Equal(["f2"], vm.Linked);
        Assert.Contains(vm.Fields, f => f.Text == "Owner: Me");
        vm.Body = "New body";
        Assert.True(vm.HasChanges);
        await vm.SaveCommand.ExecuteAsync(null);
        var save = w.Rpc.CallsTo("entry.save").Single();
        Assert.Equal("New body", save.Str("body"));
        Assert.Empty(save.Obj("frontmatter")!);
        await vm.AddTagCommand.ExecuteAsync(null);
        vm.NewTag = "#db";
        await vm.AddTagCommand.ExecuteAsync(null);
        Assert.Equal(["a", "db"], w.Rpc.ActionsNamed("entry.tags").Single().Strings("tags"));
    }

    [Fact]
    public async Task FactsShowProposedAndApprove()
    {
        var w = new TestWorld();
        w.Rpc.On("entries.list", Entries(("f1", "", ["auth"])));
        w.Rpc.On("facts.proposed", Wire.ParseObject("""{"entries":[{"id":"p1","title":"Tokens last an hour"}]}""")!);
        var vm = new FactsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.True(vm.HasProposed);
        await vm.ApproveCommand.ExecuteAsync(vm.Proposed[0]);
        Assert.Equal("p1", w.Rpc.ActionsNamed("fact.approve").Single().Str("id"));
    }

    [Fact]
    public async Task FactGraphFetchesLinksAndDedupsEdges()
    {
        var w = new TestWorld();
        w.Rpc.Action("fact.links", p => p.Str("id") switch
        {
            "a" => Wire.ParseObject("""{"entries":[{"id":"b"},{"id":"elsewhere"}]}""")!,
            "b" => Wire.ParseObject("""{"entries":[{"id":"a"}]}""")!,
            _ => new JsonObject(),
        });
        var facts = new[] { "a", "b", "c" }.Select(id => new EntrySummary(id, "facts", "acme", id, "", "", id == "c" ? ["ui"] : ["auth"], new Dictionary<string, string>())).ToList();
        var vm = new FactGraphViewModel(w.Services);
        await vm.BuildAsync(facts);
        Assert.Equal(3, vm.Nodes.Count);
        Assert.Equal(new GraphEdge("a", "b"), vm.Edges.Single());
        Assert.All(vm.Nodes, n => Assert.InRange(n.X, 0, 1));
        Assert.NotEqual(vm.Nodes.First(n => n.Id == "a").ColourIndex, vm.Nodes.First(n => n.Id == "c").ColourIndex);
    }

    [Fact]
    public async Task QuizRoundRecordsAnswers()
    {
        var w = new TestWorld();
        w.Rpc.Action("quiz.round", Wire.ParseObject("""{"questions":[{"fact":"f1","question":"Q1?","answer":"A1"},{"fact":"f2","question":"Q2?","answer":"A2"}]}""")!);
        var vm = new QuizViewModel(w.Services) { Count = 10 };
        await vm.LoadAsync();
        Assert.Equal(10, w.Rpc.ActionsNamed("quiz.round").Single().Int("count"));
        Assert.Equal("Question 1 of 2", vm.Progress);
        vm.RevealCommand.Execute(null);
        Assert.True(vm.Revealed);
        await vm.AnswerCommand.ExecuteAsync(true);
        await vm.AnswerCommand.ExecuteAsync(false);
        Assert.True(vm.Finished);
        Assert.Equal("1 of 2 right", vm.Score);
        Assert.Equal([true, false], w.Rpc.ActionsNamed("quiz.answer").Select(p => p.Bool("correct") == true));
    }

    [Fact]
    public async Task FollowupsUseTheirFilter()
    {
        var w = new TestWorld();
        w.Rpc.Action("followups.list", p => Entries(("x", "open", [])));
        var vm = new FollowupsViewModel(w.Services);
        await vm.LoadAsync();
        vm.Filter = "waiting";
        await Task.Yield();
        Assert.Equal(["mine", "waiting"], w.Rpc.ActionsNamed("followups.list").Select(p => p.Str("filter")));
        Assert.Contains(vm.Entries[0].Commands, c => c.Title == "Done");
    }

    [Fact]
    public async Task RemindersSplitByStatusAndAskForANewDate()
    {
        var w = new TestWorld();
        w.Rpc.Action("reminders.list", Wire.ParseObject("""{"reminders":[{"id":"1","title":"Call","status":"open","due":"2026-11-24"},{"id":"2","title":"Pay","status":"proposed"}]}""")!);
        w.Dialogs.PromptAnswer = "2026-11-30";
        var vm = new RemindersViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Single(vm.Open);
        Assert.Single(vm.Proposed);
        await vm.MoveCommand.ExecuteAsync(vm.Open[0]);
        Assert.Equal("2026-11-30", w.Rpc.ActionsNamed("reminder.update").Single().Str("due"));
    }

    [Fact]
    public async Task GoalsLogProgressOnTheSelectedGoal()
    {
        var w = new TestWorld();
        w.Rpc.Action("goals.list", Wire.ParseObject("""{"goals":[{"id":"run","title":"Run 10k","status":"active","openSuggestions":2}]}""")!);
        var vm = new GoalsViewModel(w.Services);
        await vm.LoadAsync();
        vm.Selected = vm.Goals[0];
        vm.ProgressText = "Ran 5k";
        await vm.LogProgressCommand.ExecuteAsync(null);
        Assert.Equal("run", w.Rpc.ActionsNamed("goal.progress").Single().Str("id"));
        Assert.Equal("", vm.ProgressText);
    }

    [Fact]
    public async Task MeetingsStartOpensTheCompanion()
    {
        var w = new TestWorld();
        w.Rpc.Action("calendar.upcoming", Wire.ParseObject("""{"events":[{"id":"ev1","title":"Standup","status":"scheduled"}],"next":"ev1"}""")!);
        w.Rpc.Action("meetings.list", Wire.Of(("entries", new JsonArray())));
        w.Rpc.Action("meeting.mac.start", Wire.Of(("meeting", "acme/meetings/standup"), ("transcribing", true)), "Started. Tell everyone it's being transcribed.");
        var vm = new MeetingsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("ev1", vm.Next);
        await vm.StartCommand.ExecuteAsync(vm.Upcoming[0]);
        Assert.Equal("ev1", w.Rpc.ActionsNamed("meeting.mac.start").Single().Str("event"));
        Assert.Equal("meeting:acme/meetings/standup", w.Navigator.Log.Single());
    }

    [Fact]
    public async Task MeetingCompanionFollowsTheMeeting()
    {
        var w = new TestWorld();
        var stage = "live";
        w.Rpc.Action("meeting.mac.status", _ => Wire.ParseObject($$"""
            {"meeting":"m1","title":"Standup","stage":"{{stage}}","transcribing":true,"lines":2,"notes":"",
             "transcript":[{"time":"09:01","speaker":"Room","text":"Morning"}],"proposals":[{"id":"p","title":"Decision"}]}
            """)!);
        var vm = new MeetingCompanionViewModel(w.Services, "m1");
        await vm.LoadAsync();
        Assert.True(vm.IsLive);
        Assert.Equal("Live · transcribing", vm.StageTitle);
        vm.Note = "Ask about budget";
        await vm.AddNoteCommand.ExecuteAsync(null);
        Assert.Equal("Ask about budget", w.Rpc.ActionsNamed("meeting.mac.note").Single().Str("text"));
        stage = "review";
        w.Event("meeting.changed", Wire.Of(("meeting", "m1"), ("state", "review")));
        await Task.Delay(20);
        Assert.True(vm.IsReview);
        Assert.Single(vm.Proposals);
        await vm.ToggleTranscriptionCommand.ExecuteAsync(null);
        Assert.False(w.Rpc.ActionsNamed("meeting.mac.transcribe").Single().Bool("on"));
    }

    [Fact]
    public async Task BacklogProposesAndStartsWork()
    {
        var w = new TestWorld();
        w.Rpc.On("tracker.items", Wire.ParseObject("""{"me":"Mads","items":[{"id":12,"type":"Bug","title":"Crash","state":"New","sprint":"P\\Sprint 4"}]}""")!);
        w.Rpc.Action("backlog.proposed", Wire.Of(("entries", new JsonArray())));
        var vm = new BacklogViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("Sprint 4", vm.Items[0].SprintName);
        Assert.True(w.Rpc.CallsTo("tracker.items").Single().Bool("mine"));
        await vm.ImplementCommand.ExecuteAsync(vm.Items[0]);
        Assert.Equal(12, w.Rpc.ActionsNamed("workitem.implement").Single().Int("id"));
        vm.NewTitle = "Export CSV";
        await vm.ProposeCommand.ExecuteAsync(null);
        Assert.Equal("Export CSV", w.Rpc.ActionsNamed("backlog.propose").Single().Str("title"));
    }

    [Fact]
    public async Task PullRequestsLoadDetailAndConfirmRiskyVotes()
    {
        var w = new TestWorld();
        w.Rpc.Action("prs.list", Wire.ParseObject("""{"prs":[{"id":7,"title":"Login","blockers":[]}]}""")!);
        w.Rpc.Action("pr.get", Wire.ParseObject("""{"id":7,"title":"Login","description":"d","threads":[{"id":1,"status":"active","comments":[{"author":"B","content":"Why?"}]}]}""")!);
        w.Rpc.NeedsConfirmation.Add("pr.approve");
        var vm = new PullRequestsViewModel(w.Services);
        await vm.LoadAsync();
        vm.Selected = vm.PullRequests[0];
        await Task.Delay(20);
        Assert.Equal("Why?", vm.Detail!.Threads[0].Comments[0].Content);
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.Equal("Really pr.approve?", w.Dialogs.Questions.Single());
        Assert.Single(w.Rpc.CallsTo("action.confirm"));
        w.Dialogs.Answer = false;
        await vm.ApproveCommand.ExecuteAsync(null);
        Assert.Single(w.Rpc.CallsTo("action.cancel"));
    }
}

public class SessionTests
{
    [Fact]
    public async Task ChatSendsAndCatchesUpWithSince()
    {
        var w = new TestWorld();
        var items = new List<JsonObject> { Wire.Of(("role", "user"), ("text", "Hi")), Wire.Of(("role", "assistant"), ("text", "Hello")) };
        w.Rpc.On("session.get", p =>
        {
            var since = p.Int("since") ?? 0;
            return Wire.Of(("session", Wire.Of(("busy", false), ("state", "idle"), ("title", "Chat"))), ("count", items.Count), ("items", items.Skip(since).ToList()));
        });
        w.Rpc.On("session.send", p =>
        {
            items.Add(Wire.Of(("role", "user"), ("text", p.Str("text"))));
            return Wire.Of(("sent", true));
        });
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.Equal(2, vm.Items.Count);
        Assert.Equal("Chat", vm.Title);
        vm.Draft = "Plan the release";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.True(vm.Items.Last().Pending);
        Assert.True(vm.Busy);
        items.Add(Wire.Of(("role", "assistant"), ("text", "On it.")));
        w.Event("session.changed", Wire.Of(("id", "s1"), ("count", 4), ("busy", true), ("state", "working")));
        await Task.Delay(20);
        Assert.Equal(["Hi", "Hello", "Plan the release", "On it."], vm.Items.Select(i => i.Text));
        Assert.DoesNotContain(vm.Items, i => i.Pending);
        Assert.Equal(2, w.Rpc.CallsTo("session.get").Last().Int("since"));
    }

    [Fact]
    public async Task FailedSendKeepsTheDraft()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Wire.Of(("count", 0), ("items", new JsonArray())));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        vm.Draft = "Hello?";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Equal("Hello?", vm.Draft);
        Assert.Empty(vm.Items);
        Assert.Equal(NoticeKind.Problem, w.Services.Notices.Kind);
    }

    [Fact]
    public async Task HeaderActionsUseTheSessionsId()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Wire.Of(("count", 0), ("session", Wire.Of(("state", "blocked")))));
        w.Rpc.On("session.archive", Wire.Of(("archived", true)));
        var vm = new ChatViewModel(w.Services, "s9");
        await vm.LoadAsync();
        Assert.True(vm.IsBlocked);
        await vm.AllowCommand.ExecuteAsync(null);
        await vm.ArchiveCommand.ExecuteAsync(true);
        Assert.Equal("s9", w.Rpc.ActionsNamed("session.allow").Single().Str("id"));
        Assert.True(w.Rpc.CallsTo("session.archive").Single().Bool("archived"));
    }

    [Fact]
    public async Task PlanSessionsGroupAndOpenLinks()
    {
        var w = new TestWorld();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        w.Rpc.On("sessions.list", Wire.ParseObject($$"""
            {"sessions":[{"id":"a","title":"Ask","space":"plan","role":"assistant","updated":{{now}} },
              {"id":"link:m1","title":"Meeting chat","space":"plan","role":"linked","kind":"meetings","updated":{{now}},"link":{"screen":"meeting","id":"m1"} },
              {"id":"old","title":"Old","space":"plan","kind":"research","updated":{{now - 40 * 86400}} },
              {"id":"z","title":"Gone","space":"plan","archived":true,"updated":{{now}} }]}
            """)!);
        var vm = new PlanSessionsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal(["assistant", "meetings", "older", "archived"], vm.Groups.Select(g => g.Id));
        Assert.True(vm.Groups[2].Folded);
        Assert.Equal("Older · 1", vm.Groups[2].Header);
        Assert.True(w.Rpc.CallsTo("sessions.list").Single().Bool("archived"));
        vm.Open(vm.Groups[1].Rows[0].Session);
        Assert.Equal("meeting:m1", w.Navigator.Log.Single());
        Assert.Null(vm.Chat);
    }

    [Fact]
    public async Task AssistantOpensOrStartsFresh()
    {
        var w = new TestWorld();
        w.Rpc.On("assistant.open", p => Wire.Of(("session", Wire.Of(("id", p.Bool("new") == true ? "fresh" : "recent"), ("title", "Assistant"), ("space", "plan"), ("role", "assistant"))), ("created", false)));
        w.Rpc.On("session.get", Wire.Of(("count", 0)));
        var vm = new AssistantViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("recent", vm.Chat!.SessionId);
        await vm.NewConversationCommand.ExecuteAsync(null);
        Assert.Equal("fresh", vm.Chat!.SessionId);
    }
}
