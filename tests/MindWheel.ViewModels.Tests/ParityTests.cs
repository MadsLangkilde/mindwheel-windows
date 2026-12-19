using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Knowledge;
using MindWheel.ViewModels.Plan;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;

namespace MindWheel.ViewModels.Tests;

/// <summary>What the Mac gained since 2026-11-24, on Windows: chat, Waiting on you, panes, meeting notes and the rest.</summary>
public sealed class ParityTests
{
    private const string Reply = "Which database?\n\n```choices\n- Postgres (Recommended)\n- SQLite\n```";
    private const string Asking = ""","asking":1""";

    private static TestWorld WithFeatures(params string[] features)
    {
        var w = new TestWorld();
        w.Services.Hello = new HelloInfo("MindWheel", 1, "Claude", "acme", [], [], true, []) { Features = features };
        return w;
    }

    private static JsonObject Session(string state, string extra = "", string items = "") => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Database","space":"plan","state":"{{state}}","busy":false{{extra}}},"count":2,
         "items":[{"role":"user","text":"Set up the database"},{"role":"assistant","text":{{System.Text.Json.JsonSerializer.Serialize(Reply)}}}{{items}}]}
        """)!;

    [Fact]
    public async Task ChoicesAreButtonsAndAnswerAtOnce()
    {
        var w = WithFeatures("dismissQuestion");
        w.Rpc.On("session.get", Session("waiting", Asking));
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.Equal(["Postgres", "SQLite"], vm.Choices.Select(c => c.Label));
        Assert.True(vm.Choices[0].Recommended);
        Assert.True(vm.CanDismissQuestion);
        Assert.Equal("Which database?", vm.Rows[1].Text);
        await vm.PickCommand.ExecuteAsync(vm.Choices[1]);
        Assert.Equal("SQLite", w.Rpc.CallsTo("session.send").Single().Str("text"));
        Assert.Empty(vm.Choices);
        Assert.True(vm.Busy);
    }

    private static JsonObject WentOnAfterAsking(bool asking) => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Database","space":"build","state":"working","busy":true{{(asking ? ""","asking":1""" : "")}}},"count":5,
         "items":[{"role":"user","text":"Set up the database"},{"role":"assistant","text":{{System.Text.Json.JsonSerializer.Serialize(Reply)}}},
                  {"role":"tool","text":"Agent\tSchema helper"},{"role":"status","text":"Helper “Schema helper” reported back."},
                  {"role":"assistant","text":"The helper found two old tables; I'm reading them now."}]}
        """)!;

    [Fact]
    public async Task ButtonsSitOnTheAskingReplyAndAnswerWhileClaudeGoesOn()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", WentOnAfterAsking(asking: true));
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.True(vm.Busy);
        Assert.Equal(["Postgres", "SQLite"], vm.Choices.Select(c => c.Label));
        var asking = vm.Rows.Single(r => r.HasChoices);
        Assert.Equal(1, asking.Row.Index);
        Assert.Equal("Which database?", asking.Text);
        Assert.Equal(vm.Choices, asking.Choices);
        Assert.False(asking.HasPastOptions);
        Assert.False(vm.Rows.Last().HasChoices);
        await vm.PickCommand.ExecuteAsync(asking.Choices[1]);
        Assert.Equal("SQLite", w.Rpc.CallsTo("session.send").Single().Str("text"));
        Assert.Empty(vm.Choices);
        Assert.DoesNotContain(vm.Rows, r => r.HasChoices);
    }

    [Fact]
    public async Task NoAskingMeansNoButtons()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("waiting"));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.Empty(vm.Choices);
        Assert.DoesNotContain(vm.Rows, r => r.HasChoices);
        Assert.Equal(["· Postgres", "· SQLite"], vm.Rows[1].PastOptions);

        var busy = new TestWorld();
        busy.Rpc.On("session.get", WentOnAfterAsking(asking: false));
        var went = new ChatViewModel(busy.Services, "s1");
        await went.LoadAsync();
        Assert.Empty(went.Choices);
        Assert.DoesNotContain(went.Rows, r => r.HasChoices);
    }

    [Fact]
    public async Task ACardShowsTheAskingReplyAndTakesAnAnswerWhileClaudeGoesOn()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", WentOnAfterAsking(asking: true));
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        var session = SessionInfo.Parse(WentOnAfterAsking(asking: true).Obj("session")!);
        var card = new NeedsYouCardViewModel(w.Services, session, () => Task.CompletedTask);
        await card.LoadAsync();
        Assert.Equal("Which database?", card.Tail);
        Assert.Equal(["Postgres", "SQLite"], card.Choices.Select(c => c.Label));
        Assert.True(card.CanAnswer);
        card.Reply = "Postgres, and keep the old tables";
        await card.SendCommand.ExecuteAsync(null);
        Assert.Equal("Postgres, and keep the old tables", w.Rpc.CallsTo("session.send").Single().Str("text"));

        var busy = new TestWorld();
        busy.Rpc.On("session.get", WentOnAfterAsking(asking: false));
        busy.Rpc.On("session.send", Wire.Of(("sent", true)));
        var plain = new NeedsYouCardViewModel(busy.Services, SessionInfo.Parse(WentOnAfterAsking(asking: false).Obj("session")!), () => Task.CompletedTask);
        await plain.LoadAsync();
        Assert.Equal("The helper found two old tables; I'm reading them now.", plain.Tail);
        Assert.Empty(plain.Choices);
        Assert.False(plain.CanAnswer);
        plain.Reply = "Hello";
        await plain.SendCommand.ExecuteAsync(null);
        Assert.Empty(busy.Rpc.CallsTo("session.send"));
    }

    [Fact]
    public async Task MultiChoicesAreTickedThenSentTogether()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"s1","title":"T","state":"waiting","asking":0},"count":1,"items":[{"role":"assistant","text":"Which?\n```choices multi\n- A\n- B\n- C\n```"}]}
            """)!);
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.True(vm.IsMultiChoice);
        Assert.False(vm.CanSendChoices);
        await vm.PickCommand.ExecuteAsync(vm.Choices[0]);
        await vm.PickCommand.ExecuteAsync(vm.Choices[2]);
        Assert.True(vm.CanSendChoices);
        Assert.Empty(w.Rpc.CallsTo("session.send"));
        await vm.SendChoicesCommand.ExecuteAsync(null);
        Assert.Equal("A, C", w.Rpc.CallsTo("session.send").Single().Str("text"));
    }

    [Fact]
    public async Task AQuestionLeftBehindShowsNoButtonsAndCanBeDismissed()
    {
        var w = WithFeatures("dismissQuestion");
        w.Rpc.On("session.get", Session("waiting", ""","questionLeftBehind":true"""));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.Empty(vm.Choices);
        Assert.False(vm.NeedsYou);

        var w2 = WithFeatures("dismissQuestion");
        w2.Rpc.On("session.get", Session("waiting"));
        w2.Rpc.On("session.dismissQuestion", Wire.Of(("dismissed", true)));
        var vm2 = new ChatViewModel(w2.Services, "s1");
        await vm2.LoadAsync();
        await vm2.DismissQuestionCommand.ExecuteAsync(null);
        Assert.Equal("s1", w2.Rpc.CallsTo("session.dismissQuestion").Single().Str("id"));
    }

    [Fact]
    public async Task QueuedMessagesSendersAndOverviewAsksShow()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("waiting", ""","queued":2,"asks":{"question":"Ship it?","options":["Yes (Recommended)","No"]}""",
            """,{"role":"user","text":"A long message from the overview session that goes on and on","from":{"name":"Overview","kind":"overview"}}"""));
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.Equal("2 messages waiting: they go together when Claude is done with this turn.", vm.QueuedText);
        Assert.True(vm.HasAsk);
        Assert.Equal("Ship it?", vm.AskQuestion);
        Assert.Empty(vm.Choices);
        var from = vm.Rows.Last();
        Assert.True(from.IsFromSomeoneElse);
        Assert.True(from.ShowsFolded);
        from.ToggleCommand.Execute(null);
        Assert.True(from.ShowsFull);
        await vm.AnswerAskCommand.ExecuteAsync(vm.AskOptions[0]);
        Assert.Equal("Yes", w.Rpc.CallsTo("session.send").Single().Str("text"));
    }

    [Fact]
    public async Task PreviewsOpenFindsAndIncognitoSwitch()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("waiting", "", """,{"role":"assistant","text":"Three looks","previews":{"id":"p1","titles":["A","B","C"]}}"""));
        w.Rpc.On("session.keeping", Wire.Of(("keeping", "incognito")));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        var row = vm.Rows.Single(r => r.HasPreviews);
        Assert.Equal("Review options (3)", row.PreviewsTitle);
        vm.OpenPreviewsCommand.Execute(row);
        Assert.Contains("preview:p1/index.html", w.Navigator.Log);

        vm.FindText = "database";
        Assert.Equal("1 of 2", vm.FindSummary);
        vm.FindNextCommand.Execute(null);
        Assert.Equal("2 of 2", vm.FindSummary);
        vm.FindText = "nothing like this";
        Assert.Equal("No matches", vm.FindSummary);

        var fresh = new TestWorld();
        fresh.Rpc.On("session.get", Wire.ParseObject("""{"session":{"id":"n","title":"New","state":"idle","keeping":"undecided"},"count":0,"items":[]}""")!);
        fresh.Rpc.On("session.keeping", Wire.Of(("keeping", "incognito")));
        var empty = new ChatViewModel(fresh.Services, "n");
        await empty.LoadAsync();
        Assert.True(empty.ShowsIncognitoSwitch);
        Assert.Equal("Saved with the first message. Leave it empty and it goes.", empty.IncognitoCaption);
        await empty.SetIncognitoCommand.ExecuteAsync(true);
        Assert.Equal("incognito", fresh.Rpc.CallsTo("session.keeping").Single().Str("keeping"));
        Assert.True(empty.IsIncognito);
    }

    [Fact]
    public async Task ALimitLocksTheMessageBox()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("idle", ""","limitStopped":true"""));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.True(vm.CanSend);
        w.Services.Usage.Usage = Usage.Parse(Wire.ParseObject("""{"brain":"Claude","limited":true,"limit":{"title":"5-hour limit","text":"Claude's 5-hour limit is reached.","resetsAt":4102444800}}""")!);
        Assert.False(vm.CanSend);
        Assert.StartsWith("You can send again when Claude's 5-hour limit resets at", vm.LimitLine);
        Assert.EndsWith("This session carries on by itself then.", vm.LimitLine);
        vm.Draft = "Hello";
        await vm.SendCommand.ExecuteAsync(null);
        Assert.Empty(w.Rpc.CallsTo("session.send"));
        Assert.Equal("Hello", vm.Draft);
    }

    [Fact]
    public async Task SlashListsSkills()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("idle"));
        w.Rpc.On("skills.list", Wire.ParseObject("""{"skills":[{"name":"idea","command":"/mindwheel:idea","description":"Note an idea","source":"plugin"},{"name":"review","command":"/review","description":"Review a PR","source":"user"}]}""")!);
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        vm.Draft = "/ide";
        await Task.Delay(20);
        Assert.Equal(["/mindwheel:idea"], vm.SkillMatches.Select(s => s.Command));
        vm.PickSkillCommand.Execute(vm.SkillMatches[0]);
        Assert.Equal("/mindwheel:idea ", vm.Draft);
        Assert.False(vm.ShowsSkills);
    }

    [Fact]
    public async Task AnArchivedSessionIsBroughtBackAfterAsking()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", Wire.ParseObject("""{"sessions":[{"id":"a","title":"Old","space":"plan","archived":true,"updated":1}]}""")!);
        w.Rpc.On("session.restore", Wire.ParseObject("""{"restored":true,"session":{"id":"a","title":"Old","space":"plan","state":"idle"}}""")!);
        w.Rpc.On("session.get", Wire.ParseObject("""{"session":{"id":"a","title":"Old","state":"idle"},"count":0,"items":[]}""")!);
        var vm = new PlanSessionsViewModel(w.Services);
        await vm.LoadAsync();
        vm.Open(vm.Groups.SelectMany(g => g.Rows).Single().Session);
        await Task.Delay(20);
        Assert.Equal("Bring “Old” back?", w.Dialogs.Questions.Single());
        Assert.Single(w.Rpc.CallsTo("session.restore"));
        Assert.Equal("It goes back with your sessions and opens.", w.Services.Notices.Text);
        Assert.Equal("a", vm.Chat!.SessionId);
    }

    private sealed class FakeTerminal : ITerminal
    {
        public List<string> Ran { get; } = [];
        public void Run(string command, string? directory = null) => Ran.Add(command);
    }

    [Fact]
    public async Task BackgroundSessionsShowACardInsteadOfTheMessageBox()
    {
        var w = new TestWorld();
        var terminal = new FakeTerminal();
        w.Services.Terminal = terminal;
        w.Rpc.On("sessions.list", Wire.ParseObject("""
            {"sessions":[{"id":"s1","title":"Twin run","space":"plan","updated":2},
                         {"id":"bg","title":"ios","space":"plan","role":"member","lead":"s1","state":"idle","updated":1,
                          "background":{"id":"a1b2","name":"ios","attach":"claude attach a1b2"}}]}
            """)!);
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"bg","title":"ios","space":"build","role":"member","lead":"s1","state":"idle",
             "background":{"id":"a1b2","name":"ios","attach":"claude attach a1b2"}},"count":0,"items":[]}
            """)!);
        w.Rpc.On("session.stop", Wire.Of(("stopped", true)));
        var vm = new PlanSessionsViewModel(w.Services);
        await vm.LoadAsync();
        vm.OpenRowCommand.Execute(vm.Groups.SelectMany(g => g.Rows).Single(r => r.Session.Id == "bg"));
        await Task.Delay(20);
        var chat = vm.Chat!;
        Assert.True(chat.IsBackground);
        Assert.True(chat.ShowsComposer);
        Assert.False(chat.ShowsIncognitoSwitch);
        Assert.Equal("Claude Code runs this session in the background, and “Twin run” talks to it. What you write below goes to it too.", chat.BackgroundText);
        Assert.True(chat.CanStopBackground);
        chat.OpenInTerminalCommand.Execute(null);
        Assert.Equal(["claude attach a1b2"], terminal.Ran);
        await chat.StopCommand.ExecuteAsync(null);
        Assert.Equal("bg", w.Rpc.CallsTo("session.stop").Single().Text("id"));
        chat.State = "blocked";
        Assert.Equal("It finished and waits for a reply. Write it below. Claude Code runs this session in the background, and “Twin run” talks to it too.", chat.BackgroundText);
        chat.State = "stopped";
        Assert.False(chat.CanStopBackground);

        var plain = new ChatViewModel(w.Services, "s1");
        Assert.True(plain.ShowsComposer);
        Assert.Null(plain.BackgroundText);
    }

    [Fact]
    public async Task ABlockedBackgroundSessionIsAnsweredWithItsOptions()
    {
        var w = new TestWorld();
        var blocked = Wire.ParseObject("""
            {"session":{"id":"bg","title":"ios","space":"build","role":"member","lead":"s1","state":"blocked",
             "background":{"id":"a1b2","name":"ios","attach":"claude attach a1b2",
              "prompt":{"title":"Allow Bash?","detail":"./gradlew assembleDebug","options":["Yes","No"]}}},
             "count":0,"items":[]}
            """)!;
        var gets = 0;
        w.Rpc.On("session.get", _ => { gets++; return blocked.Clone(); });
        w.Rpc.On("session.backgroundAnswer", Wire.Of(("answered", true)));
        var chat = new ChatViewModel(w.Services, "bg");
        await chat.LoadAsync();
        Assert.True(chat.HasBackgroundPrompt);
        Assert.False(chat.ShowsBackgroundNote);
        Assert.True(chat.CanStopBackground);
        Assert.Equal("Allow Bash?", chat.BackgroundPromptTitle);
        Assert.Equal("./gradlew assembleDebug", chat.BackgroundPromptDetail);
        Assert.Equal(["Yes", "No"], chat.BackgroundOptions.Select(o => o.Label));
        Assert.Equal("It asks you", chat.BackgroundPromptCaption);
        Assert.True(chat.HasBackgroundQuestionDetail && !chat.HasBackgroundPermissionDetail);
        chat.Session = chat.Session! with { Background = chat.Session.Background! with {
            Prompt = new("Allow it to run a command?", "rm -rf build", ["Allow", "Don’t allow"], Permission: true) } };
        Assert.Equal("It asks for your permission", chat.BackgroundPromptCaption);
        Assert.True(chat.HasBackgroundPermissionDetail && !chat.HasBackgroundQuestionDetail);
        chat.Session = chat.Session with { Background = chat.Session.Background with {
            Prompt = new("Allow Bash?", "./gradlew assembleDebug", ["Yes", "No"]) } };

        var loaded = gets;
        await chat.AnswerBackgroundCommand.ExecuteAsync(chat.BackgroundOptions[1]);
        var call = w.Rpc.CallsTo("session.backgroundAnswer").Single();
        Assert.Equal("bg", call.Text("id"));
        Assert.Equal(1, call.Int("option"));
        Assert.True(gets > loaded);
        Assert.All(chat.BackgroundOptions, o => Assert.True(o.IsEnabled));

        w.Rpc.On("session.backgroundAnswer", _ => throw new RemoteException("gone", "It no longer waits for that."));
        loaded = gets;
        await chat.AnswerBackgroundCommand.ExecuteAsync(chat.BackgroundOptions[0]);
        Assert.True(gets > loaded);

        w.Rpc.On("session.backgroundAnswer", _ => throw new RemoteException(ErrorCodes.UnknownMethod, "no"));
        await chat.AnswerBackgroundCommand.ExecuteAsync(chat.BackgroundOptions[0]);
        Assert.Equal("Update MindWheel on the Mac to answer this here.", w.Services.Notices.Text);

        chat.State = "working";
        Assert.False(chat.HasBackgroundPrompt);
        Assert.True(chat.ShowsBackgroundNote);
        Assert.Empty(chat.BackgroundOptions);
    }

    [Fact]
    public async Task PanesShowSessionsSideBySide()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", Wire.ParseObject("""{"sessions":[{"id":"a","title":"A","space":"plan","updated":2},{"id":"b","title":"B","space":"plan","updated":1}]}""")!);
        w.Rpc.On("session.get", p => Wire.ParseObject($$"""{"session":{"id":"{{p.Str("id")}}","title":"x","state":"idle"},"count":0,"items":[]}""")!);
        var vm = new PlanSessionsViewModel(w.Services);
        await vm.LoadAsync();
        var rows = vm.Groups.SelectMany(g => g.Rows).ToList();
        vm.OpenRowCommand.Execute(rows[0]);
        Assert.Equal("a", vm.Chat!.SessionId);
        vm.OpenBesideCommand.Execute(rows[1]);
        Assert.True(vm.Panes.IsSplit);
        Assert.Equal("a", vm.Chat!.SessionId);
        Assert.Equal(["a", "b"], vm.Panes.Rows.Single().Panes.Select(p => p.Chat!.SessionId));
        vm.Panes.Rows.Single().Panes[1].ActivateCommand.Execute(null);
        Assert.Equal("b", vm.Chat!.SessionId);
        Assert.Equal("b", vm.SelectedId);
        vm.Panes.Rows.Single().Panes[0].ActivateCommand.Execute(null);
        Assert.Equal("a", vm.Chat!.SessionId);
        Assert.Equal("a", vm.SelectedId);
        vm.Panes.Rows.Single().Panes[1].CloseCommand.Execute(null);
        Assert.False(vm.Panes.IsSplit);
    }

    [Fact]
    public async Task WaitingOnYouAnswersInPlace()
    {
        var w = WithFeatures("dismissQuestion");
        w.Rpc.On("sessions.list", Wire.ParseObject("""
            {"sessions":[{"id":"s1","title":"Database","space":"build","scope":"acme","state":"waiting","needsYou":true,"updated":2},
                         {"id":"s2","title":"Merged one","space":"build","state":"idle","prOutcome":{"number":7,"state":"merged","asks":true,"cleanUp":true,"text":"PR 7 merged."},"updated":1}]}
            """)!);
        w.Rpc.On("session.get", Session("waiting", Asking));
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        w.Rpc.On("session.prAnswer", Wire.Of(("text", "Archived and cleaned up."), ("archived", true)));
        w.Rpc.Action("factories.status", Wire.ParseObject("""{"factories":[{"id":"f1","name":"Bugs","status":"running","questions":[{"id":"q","text":"?","options":[]}]}]}""")!);
        w.Rpc.On("facts.pending", Wire.ParseObject("""{"entries":[{"id":"f","title":"Uses Postgres","scope":"acme","kind":"new","text":"x"}]}""")!);
        var vm = new NeedsYouViewModel(w.Services);
        await vm.LoadAsync();
        var card = vm.Cards.Single();
        Assert.Equal("Answer Database…", card.ReplyPlaceholder);
        Assert.Equal(["Postgres", "SQLite"], card.Choices.Select(c => c.Label));
        Assert.Equal("Which database?", card.Tail);
        Assert.Equal("Bugs has 1 question for you", vm.Factories.Single().Text);
        Assert.Equal("1 proposed fact waits for your yes.", vm.ProposedFactsText);
        await card.PickCommand.ExecuteAsync(card.Choices[0]);
        Assert.Equal(("s1", "Postgres"), (w.Rpc.CallsTo("session.send").Single().Str("id"), w.Rpc.CallsTo("session.send").Single().Str("text")));
        var done = vm.Done.Single();
        Assert.True(done.CanCleanUp);
        await done.AnswerCommand.ExecuteAsync("cleanUp");
        Assert.Equal("Archived and cleaned up.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task ProposedFactsAreApprovedAcrossScopesOrPerScopeOnOlderEngines()
    {
        var w = new TestWorld();
        w.Rpc.On("facts.pending", Wire.ParseObject("""{"entries":[{"id":"f1","title":"A","scope":"acme","kind":"new","text":"x"},{"id":"f2","title":"B","scope":"go","kind":"change","text":"y","updatesTitle":"Old B"}]}""")!);
        w.Rpc.On("facts.decide", Wire.Of(("message", "Approved.")));
        var vm = new ProposedFactsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("2 waiting. Approve the ones worth keeping.", vm.Summary);
        Assert.True(vm.Facts[1].IsChange);
        await vm.ApproveCommand.ExecuteAsync(vm.Facts[0]);
        Assert.Equal(("f1", "approve"), (w.Rpc.CallsTo("facts.decide").Single().Str("id"), w.Rpc.CallsTo("facts.decide").Single().Str("decision")));
        Assert.Equal("1 waiting. Approve the ones worth keeping.", vm.Summary);

        var old = new TestWorld();
        old.Rpc.On("facts.proposed", Wire.ParseObject("""{"entries":[{"id":"f3","title":"C","section":"facts"}]}""")!);
        var vm2 = new ProposedFactsViewModel(old.Services);
        await vm2.LoadAsync();
        await vm2.DeclineCommand.ExecuteAsync(vm2.Facts.Single());
        Assert.Single(old.Rpc.ActionsNamed("fact.decline"));
    }

    [Fact]
    public async Task MeetingNotesFilterAndEdit()
    {
        var w = new TestWorld();
        w.Rpc.On("meetings.notes", Wire.ParseObject("""
            {"kinds":[{"key":"standup","title":"Stand-up","count":2}],"total":2,
             "notes":[{"id":"m1","title":"Daily","date":"2026-12-08","start":"09:30","scope":"acme","kind":"standup","kindTitle":"Stand-up","summary":"All good","notes":"- x","preview":"x"},
                      {"id":"m2","title":"Daily","date":"2026-12-07","scope":"acme","kind":"standup","kindTitle":"Stand-up","summary":"","notes":"- y","preview":"y"}]}
            """)!);
        w.Rpc.On("meeting.notes.save", Wire.ParseObject("""{"saved":true,"note":{"id":"m1","title":"Daily","date":"2026-12-08"}}""")!);
        var vm = new MeetingNotesViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal(["All 2", "Stand-up 2"], vm.Kinds.Select(k => k.Label));
        Assert.Equal(2, vm.Days.Count);
        Assert.Equal("09:30 · Stand-up · acme · Summary", vm.Days[0].Notes[0].Caption);
        vm.PickKindCommand.Execute(vm.Kinds[1]);
        await Task.Delay(10);
        Assert.Equal("standup", w.Rpc.CallsTo("meetings.notes").Last().Str("kind"));
        vm.PickDayCommand.Execute(new DateOnly(2026, 12, 7));
        vm.PickDayCommand.Execute(new DateOnly(2026, 12, 8));
        await Task.Delay(10);
        var last = w.Rpc.CallsTo("meetings.notes").Last();
        Assert.Equal(("2026-12-07", "2026-12-08"), (last.Str("from"), last.Str("to")));
        vm.EditCommand.Execute(vm.Days[0].Notes[0]);
        vm.EditSummary = "All good, ship Friday";
        await vm.SaveEditCommand.ExecuteAsync(null);
        var save = w.Rpc.CallsTo("meeting.notes.save").Single();
        Assert.Equal("All good, ship Friday", save.Str("summary"));
        Assert.Equal("- x", save.Str("notes"));
        Assert.False(vm.IsEditing);
    }

    [Fact]
    public async Task InstancesSwitchAfterAskingAndRestartAsksAboutUnsavedChanges()
    {
        var w = new TestWorld();
        w.Rpc.On("instances.list", Wire.ParseObject("""{"current":"main","instances":[{"id":"main","name":"MindWheel","path":"~/knowledgebase","exists":true,"projects":3},{"id":"work","name":"Work","path":"~/work-kb","exists":false,"projects":1}]}""")!);
        w.Rpc.On("instance.switch", Wire.Of(("switching", true)));
        var vm = new InstancesViewModel(w.Services);
        await vm.LoadAsync();
        Assert.True(vm.Instances[0].IsOpen);
        Assert.Equal(InstancesViewModel.GoneText, vm.Instances[1].Caption);
        await vm.SwitchCommand.ExecuteAsync(vm.Instances[1]);
        Assert.Equal("Switch to Work?", w.Dialogs.Questions.Single());
        Assert.Equal("work", w.Rpc.CallsTo("instance.switch").Single().Str("id"));

        var calls = 0;
        w.Rpc.On("app.restart", p => ++calls == 1 ? Wire.Of(("restarting", false), ("reason", "An entry has unsaved changes.")) : Wire.Of(("restarting", true)));
        await RestartMindWheel.RunAsync(w.Services);
        Assert.Equal(true, w.Rpc.CallsTo("app.restart").Last().Bool("force"));
        Assert.Equal("Restarting MindWheel…", w.Services.Notices.Text);
    }

    [Fact]
    public async Task UpdateCheckOffersANewerWindowsRelease()
    {
        var w = new TestWorld();
        var json = """{"releases":[{"version":"1.2","notes":["Panes"],"platforms":{"windows":{"url":"https://example.com/1.2.msix"}}}]}""";
        var vm = new UpdateCheckViewModel(w.Services, "1.1", (_, _, _) => Task.FromResult(json));
        await vm.CheckAsync(quiet: true);
        Assert.Equal("MindWheel 1.2 is available", vm.OfferTitle);
        Assert.Equal("You have 1.1.", vm.RunningText);
        vm.SkipCommand.Execute(null);
        await vm.CheckAsync(quiet: true);
        Assert.False(vm.HasOffer);
        await vm.CheckAsync(quiet: false);
        vm.DownloadCommand.Execute(null);
        Assert.Contains("url:https://example.com/1.2.msix", w.Navigator.Log);
        var current = new UpdateCheckViewModel(w.Services, "1.2", (_, _, _) => Task.FromResult(json));
        await current.CheckAsync(quiet: false);
        Assert.Equal("MindWheel 1.2 is the newest version.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task SkillsAreWrittenByDescribingThem()
    {
        var w = new TestWorld();
        w.Rpc.On("skills.list", Wire.ParseObject("""{"skills":[{"name":"review","command":"/review","description":"Review","source":"user","location":"user","editable":true}]}""")!);
        w.Rpc.On("skill.draft", Wire.Of(("name", "Release Notes"), ("content", "---\nname: release-notes\n---\nWrite them.")));
        w.Rpc.On("skill.save", Wire.Of(("saved", true)));
        var vm = new SkillsSettingsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Single(vm.FilteredSkills);
        vm.NewSkillCommand.Execute(null);
        vm.SkillDescription = "Write release notes from merged PRs";
        await vm.DraftCommand.ExecuteAsync(null);
        Assert.Equal("release-notes", vm.SkillName);
        await vm.SaveSkillCommand.ExecuteAsync(null);
        var save = w.Rpc.CallsTo("skill.save").Single();
        Assert.Equal(("release-notes", "user"), (save.Str("name"), save.Str("location")));
        Assert.False(vm.IsEditing);
    }

    [Fact]
    public async Task FactoriesShowTheirBoardAndKeepRunning()
    {
        var w = new TestWorld();
        w.Rpc.Action("factories.status", Wire.ParseObject("""{"factories":[{"id":"f1","name":"Bugs","status":"windingDown","lanes":{"working":2,"review":1}}]}""")!);
        w.Rpc.On("sessions.list", Wire.ParseObject("""{"sessions":[{"id":"q","title":"Why so slow?","space":"build","ask":true,"aboutFactory":{"id":"f1","name":"Bugs"}}]}""")!);
        w.Rpc.Action("factory.board", Wire.ParseObject("""
            {"factory":{"id":"f1","name":"Bugs","status":"windingDown"},"summary":"Finishing up.","main":{"text":"Main has #1."},
             "lanes":[{"id":"working","title":"Working","count":1,"cards":[{"workItem":12,"title":"Crash","kind":"task","lane":"working","session":"s12"}],"empty":"Nothing"}]}
            """)!);
        var vm = new FactoriesViewModel(w.Services);
        await vm.LoadAsync();
        var row = vm.Rows.Single();
        Assert.True(row.IsWindingDown);
        Assert.Equal("Finishing up", row.StatusTitle);
        Assert.Equal("2 working · 1 in review", row.LanesText);
        Assert.Equal("Why so slow?", row.About.Single().Title);
        await vm.KeepRunningCommand.ExecuteAsync(row.Factory);
        Assert.Single(w.Rpc.ActionsNamed("factory.start"));
        await vm.OpenBoardCommand.ExecuteAsync(row.Factory);
        Assert.Equal("Main has #1.", vm.Board!.MainText);
        await vm.RequeueCommand.ExecuteAsync(vm.Lanes[0].Cards[0]);
        Assert.Equal(12, w.Rpc.ActionsNamed("factory.item.requeue").Single().Int("work_item"));
    }

    [Fact]
    public async Task ShellFollowsUsageAndOpensNewPages()
    {
        var w = new TestWorld();
        var vm = new MindWheel.ViewModels.Shell.ShellViewModel(w.Rpc, w.Events, new MindWheel.ViewModels.Infrastructure.InlineDispatcher(), w.Dialogs, new FakeConnection());
        w.Event("usage.changed", Wire.ParseObject("""{"brain":"Claude","limited":false,"windows":[{"title":"5-hour","percent":42}]}""")!);
        Assert.Equal("42%", vm.Usage.ButtonLabel);
        Assert.IsType<NeedsYouViewModel>(MindWheel.ViewModels.Shell.PageFactory.Create("needsYou", "", Mode.Build, w.Services, null));
        Assert.IsType<ArchitectureViewModel>(MindWheel.ViewModels.Shell.PageFactory.Create("architecture", "Architecture", Mode.Plan, w.Services, null));
        Assert.IsType<MeetingNotesViewModel>(MindWheel.ViewModels.Shell.PageFactory.Create("meetingNotes", "", Mode.Plan, w.Services, null));
        vm.Dispose();
    }

    [Fact]
    public async Task ASessionThatAsksToBeArchivedWaitsForTheUsersWord()
    {
        var w = WithFeatures("dismissQuestion", "archiveAsk");
        w.Rpc.On("session.get", Session("waiting", ""","asksArchive":true"""));
        w.Rpc.On("session.archiveAnswer", Wire.Of(("answered", true), ("archived", false)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.True(vm.HasArchiveAsk);
        Assert.Equal("Archive this session?", ChatViewModel.ArchiveAskTitle);
        Assert.False(vm.CanDismissQuestion);
        await vm.AnswerArchiveCommand.ExecuteAsync(false);
        var call = w.Rpc.CallsTo("session.archiveAnswer").Single();
        Assert.Equal(("s1", false), (call.Str("id"), call.Bool("archive") == true));

        w.Rpc.On("session.archiveAnswer", Wire.Of(("answered", true), ("archived", true)));
        await vm.AnswerArchiveCommand.ExecuteAsync(true);
        Assert.True(w.Rpc.CallsTo("session.archiveAnswer").Last().Bool("archive"));
        Assert.Equal("Archived.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task ASessionThatAsksForTrustIsAnsweredWithTrustOrNotNow()
    {
        var w = WithFeatures("dismissQuestion");
        w.Rpc.On("session.get", Session("waiting", ""","trustAsk":{"folders":["/Users/me/app"],"why":"To start a background session"}"""));
        w.Rpc.On("session.trust", Wire.Of(("trusted", true)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.True(vm.HasTrustAsk);
        Assert.Equal("Trust this folder in Claude Code?", vm.TrustAskTitle);
        Assert.Equal(["~/app"], vm.TrustAskFolders);
        Assert.StartsWith("To start a background session. ", vm.TrustAskCaption);

        w.Rpc.On("session.get", Session("working"));
        await vm.AnswerTrustCommand.ExecuteAsync(true);
        var call = w.Rpc.CallsTo("session.trust").Single();
        Assert.Equal(("s1", true), (call.Str("id"), call.Bool("trust") == true));
        Assert.False(vm.HasTrustAsk);

        w.Rpc.On("session.get", Session("waiting", ""","trustAsk":{"folders":["/opt/work"]}"""));
        await vm.LoadAsync();
        w.Rpc.On("session.trust", _ => throw new RemoteException(ErrorCodes.UnknownMethod, "no"));
        await vm.AnswerTrustCommand.ExecuteAsync(false);
        Assert.False(w.Rpc.CallsTo("session.trust").Last().Bool("trust") == true);
        Assert.Equal(ChatViewModel.TrustNeedsNewerMac, w.Services.Notices.Text);
        Assert.Equal(NoticeKind.Problem, w.Services.Notices.Kind);
    }

    [Fact]
    public async Task WaitingOnYouAsksBeforeArchivingAndItsXKeepsItOpen()
    {
        var w = WithFeatures("dismissQuestion", "archiveAsk");
        w.Rpc.On("sessions.list", Wire.ParseObject("""
            {"sessions":[{"id":"s1","title":"Database","space":"build","scope":"acme","state":"waiting","needsYou":true,"asksArchive":true,"updated":2}]}
            """)!);
        w.Rpc.On("session.get", Session("waiting", ""","asksArchive":true"""));
        w.Rpc.On("session.archiveAnswer", Wire.Of(("answered", true), ("archived", true)));
        w.Rpc.On("session.dismissQuestion", Wire.Of(("dismissed", true)));
        w.Rpc.Action("factories.status", Wire.ParseObject("""{"factories":[]}""")!);
        w.Rpc.On("facts.pending", Wire.ParseObject("""{"entries":[]}""")!);
        var vm = new NeedsYouViewModel(w.Services);
        await vm.LoadAsync();
        var card = vm.Cards.Single();
        Assert.True(card.AsksArchive);
        Assert.False(card.ShowsTail);
        Assert.Equal("Asks to be archived", NeedsYouCardViewModel.ArchiveAskLine);
        Assert.True(card.CanDismiss);
        await card.AnswerArchiveCommand.ExecuteAsync(true);
        Assert.True(w.Rpc.CallsTo("session.archiveAnswer").Single().Bool("archive"));
        await card.DismissCommand.ExecuteAsync(null);
        Assert.Equal("s1", w.Rpc.CallsTo("session.dismissQuestion").Single().Str("id"));
    }

    [Fact]
    public async Task ADismissedQuestionStaysSmallAndLinksAreClickable()
    {
        var w = WithFeatures("dismissQuestion");
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"s1","title":"T","state":"idle"},"count":3,
             "items":[{"role":"user","text":"Look at https://example.com/plan"},
                      {"role":"assistant","text":"Which?\n\n```choices\n- A\n- B\n```","dismissed":true},
                      {"role":"assistant","text":"Done."}]}
            """)!);
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        var dismissed = vm.Rows[1];
        Assert.True(dismissed.IsDismissed);
        Assert.False(dismissed.IsBubble);
        Assert.Equal("Which?\n• A\n• B", dismissed.Text);
        Assert.False(dismissed.HasPastOptions);
        Assert.Empty(vm.Choices);
        Assert.True(vm.Rows[2].IsBubble);
        Assert.Equal(new Uri("https://example.com/plan"), vm.Rows[0].Pieces.Single(p => p.Link is not null).Link);
    }

    [Fact]
    public async Task EscClosesTheFindBarFirst()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("idle"));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.False(vm.Escape());
        vm.ToggleFindCommand.Execute(null);
        vm.FindText = "database";
        Assert.True(vm.Escape());
        Assert.False(vm.IsFinding);
        Assert.Equal("", vm.FindText);
        Assert.False(vm.Escape());
    }

    [Fact]
    public async Task CancelAndEditTakesTheLastMessageBackAlsoOnEsc()
    {
        var w = WithFeatures("cancelMessage");
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"s1","title":"T","state":"working","busy":true,"queued":1,"canTakeBack":true},"count":3,
             "items":[{"role":"user","text":"First"},{"role":"assistant","text":"On it."},{"role":"user","text":"Also do the docs"}]}
            """)!);
        w.Rpc.On("session.cancelMessage", Wire.Of(("taken", true), ("text", "Also do the docs"), ("attachments", 0)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.True(vm.CanTakeBack);
        var last = vm.Rows.Last();
        Assert.True(last.ShowsTakeBack);
        Assert.True(last.WaitsForTurn);
        Assert.False(vm.Rows[0].ShowsTakeBack);
        Assert.Contains("(Esc)", ChatRowViewModel.TakeBackTooltip);

        var focused = 0;
        vm.ComposerFocusRequested += () => focused++;
        vm.Draft = "and tests";
        await vm.TakeBackCommand.ExecuteAsync(null);
        Assert.Equal("s1", w.Rpc.CallsTo("session.cancelMessage").Single().Str("id"));
        Assert.Equal("Also do the docs\n\nand tests", vm.Draft);
        Assert.Equal(1, focused);

        vm.ToggleFindCommand.Execute(null);
        Assert.True(vm.Escape());
        Assert.False(vm.IsFinding);
        Assert.Single(w.Rpc.CallsTo("session.cancelMessage"));
        vm.Draft = "";
        Assert.True(vm.Escape());
        for (var n = 0; n < 50 && w.Rpc.CallsTo("session.cancelMessage").Count() < 2; n++) await Task.Delay(10);
        Assert.Equal(2, w.Rpc.CallsTo("session.cancelMessage").Count());
        Assert.Equal("Also do the docs", vm.Draft);

        w.Rpc.On("session.get", Session("idle"));
        await vm.LoadAsync();
        Assert.False(vm.CanTakeBack);
        Assert.DoesNotContain(vm.Rows, r => r.ShowsTakeBack);
        Assert.False(vm.Escape());
    }

    [Fact]
    public async Task ALongPasteIsATokenInTheBoxAndABlockInTheMessage()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("waiting"));
        w.Rpc.On("session.send", Wire.Of(("sent", true)));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        Assert.Null(vm.TakePaste("short"));
        var log = string.Join("\n", Enumerable.Range(1, 12).Select(n => $"error {n}"));
        var token = vm.TakePaste(log);
        Assert.Equal("[Pasted text #1 · 12 lines]", token);
        vm.Draft = $"Why does {token} fail?";
        await vm.SendCommand.ExecuteAsync(null);
        var sent = w.Rpc.CallsTo("session.send").Single();
        Assert.Equal($"Why does\n<pasted-text lines=\"12\">\n{log}\n</pasted-text>\nfail?", sent.Str("text"));
        Assert.Null(sent.Str("display"));
        Assert.Empty(vm.Pastes);
        Assert.Equal("", vm.Draft);

        var row = vm.Rows.Last(r => r.IsUser);
        Assert.True(row.ShowsParts);
        Assert.False(row.ShowsPlainText);
        Assert.Equal([false, true, false], row.Parts.Select(p => p.IsPaste));
        var paste = row.Parts[1];
        Assert.True(paste.ShowsPill);
        Assert.Equal("Pasted text · 12 lines", paste.Label);
        Assert.Equal("error 1", paste.FirstLine);
        paste.ExpandCommand.Execute(null);
        Assert.True(paste.ShowsOpen);
        Assert.Equal(log, paste.Text);
        paste.CollapseCommand.Execute(null);
        Assert.True(paste.ShowsPill);

        Assert.Equal("[Pasted text #1 · 12 lines]", vm.TakePaste(log));
        Assert.Equal("[Pasted text #2 · 12 lines]", vm.TakePaste(log));
    }

    [Fact]
    public async Task CancelAndEditPutsAPasteBackAsItsToken()
    {
        var w = new TestWorld();
        var log = string.Join("\n", Enumerable.Range(1, 9).Select(n => $"error {n}"));
        w.Rpc.On("session.get", Session("waiting"));
        w.Rpc.On("session.cancelMessage", Wire.Of(("taken", true), ("text", $"Look:\n<pasted-text lines=\"9\">\n{log}\n</pasted-text>")));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        await vm.TakeBackCommand.ExecuteAsync(null);
        Assert.Equal("Look:\n[Pasted text #1 · 9 lines]", vm.Draft);
        Assert.Equal(log, Assert.Single(vm.Pastes).Text);
    }

    [Fact]
    public async Task CaptureBlocksOpenInTheAppsBrowser()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Session("waiting", "", """,{"role":"assistant","text":"Open it for me\n```capture\nhttps://example.com/wiki\n```"}"""));
        var vm = new ChatViewModel(w.Services, "s1");
        await vm.LoadAsync();
        var row = vm.Rows.Single(r => r.HasCaptures);
        Assert.Equal("Open it for me", row.Text);
        vm.OpenCaptureCommand.Execute(row.Captures[0]);
        Assert.Contains("capture:s1/https://example.com/wiki", w.Navigator.Log);
    }
}

public sealed class PaneGridTests
{
    [Fact]
    public void PanesSitSideBySideOnlyWhenEachGetsItsWidth()
    {
        var (wide, h) = MindWheel.ViewModels.Layout.PaneGridMath.Arrange([2, 1], 1000, 800);
        Assert.Equal(3, wide.Count);
        Assert.Equal(0, wide[0].Y);
        Assert.Equal(wide[0].Y, wide[1].Y);
        Assert.True(wide[1].X > 0);
        Assert.True(wide[2].Y > 0);
        Assert.Equal(800, h, 3);

        var (narrow, h2) = MindWheel.ViewModels.Layout.PaneGridMath.Arrange([2, 1], 350, 600);
        Assert.All(narrow, r => Assert.Equal(350, r.Width, 3));
        Assert.Equal(3, narrow.Select(r => r.Y).Distinct().Count());
        Assert.True(h2 > 600);
        Assert.All(narrow, r => Assert.True(r.Height >= 280));
    }
}
