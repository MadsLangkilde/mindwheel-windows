using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Voice;
using MindWheel.ViewModels.Actions;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Editors;
using MindWheel.ViewModels.Settings;
using MindWheel.ViewModels.Voice;

namespace MindWheel.ViewModels.Tests;

public class BuildTests
{
    private const string FactoryConfigJson = """
        {"factory":{"id":"f1","name":"Bugs","status":"running","running":true},"name":"Bugs",
         "rules":{"scopes":["acme"],"customKey":"keep me"},"problems":[],
         "options":{"scopes":[{"id":"acme","title":"Acme"},{"id":"web","title":"Web"}],
           "checkpoints":[{"id":"planReady","title":"Plan ready","requires":[]},{"id":"beforeComplete","title":"Before merge","requires":["openPRs","completePRs"]}]}}
        """;

    [Fact]
    public async Task FactoryEditorEditsAndSavesWithUnknownRulesKept()
    {
        var w = new TestWorld();
        w.Rpc.On("factory.config.get", Wire.ParseObject(FactoryConfigJson)!);
        w.Rpc.On("factory.config.save", p => Wire.Of(("id", "f1")));
        var vm = new FactoryEditorViewModel(w.Services, "f1");
        await vm.LoadAsync();
        Assert.Equal("Bugs", vm.Name);
        Assert.False(vm.IsDirty);
        Assert.False(vm.Checkpoints.Single(c => c.Id == "beforeComplete").Enabled);
        vm.ToggleScopeCommand.Execute(vm.Scopes.Single(s => s.Id == "web"));
        vm.CompletePRs = true;
        Assert.True(vm.Checkpoints.Single(c => c.Id == "beforeComplete").Enabled);
        vm.MaxParallel = 5;
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);
        await vm.SaveCommand.ExecuteAsync(null);
        var rules = w.Rpc.CallsTo("factory.config.save").Single().Obj("rules")!;
        Assert.Equal(["acme", "web"], rules.Strings("scopes"));
        Assert.Equal("keep me", rules.Str("customKey"));
        Assert.Equal(5, rules.Int("maxParallel"));
        Assert.Contains("sessions at work were told", w.Services.Notices.Text);
    }

    [Fact]
    public async Task FactoryEditorShowsProblemsAndTheEnginesNo()
    {
        var w = new TestWorld();
        w.Rpc.On("factory.config.get", Wire.ParseObject(FactoryConfigJson)!);
        w.Rpc.On("factory.config.save", _ => throw new RemoteException(ErrorCodes.BadParams, "The end time has passed."));
        var vm = new FactoryEditorViewModel(w.Services, "f1");
        await vm.LoadAsync();
        vm.Name = "";
        Assert.Contains("Give the factory a name.", vm.Problems);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(w.Rpc.CallsTo("factory.config.save"));
        vm.Name = "Bugs";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("The end time has passed.", vm.EngineProblems.Single());
    }

    [Fact]
    public async Task DeletingAFactoryAsksFirst()
    {
        var w = new TestWorld();
        w.Rpc.On("factory.config.get", Wire.ParseObject(FactoryConfigJson)!);
        w.Rpc.On("factory.config.delete", Wire.Of(("deleted", true)));
        var vm = new FactoryEditorViewModel(w.Services, "f1");
        await vm.LoadAsync();
        w.Dialogs.Answer = false;
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Empty(w.Rpc.CallsTo("factory.config.delete"));
        Assert.Equal("Stop and delete Bugs?", w.Dialogs.Questions.Single());
        w.Dialogs.Answer = true;
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Equal("section:factories", w.Navigator.Log.Single());
    }

    [Fact]
    public async Task FactoriesAnswerQuestions()
    {
        var w = new TestWorld();
        w.Rpc.Action("factories.status", Wire.ParseObject("""
            {"factories":[{"id":"f1","name":"Bugs","status":"running","maxParallel":2,"tasks":[],"questions":[{"id":"q1","text":"Which DB?","options":["Postgres","SQLite"]}]}]}
            """)!);
        var vm = new FactoriesViewModel(w.Services);
        await vm.LoadAsync();
        await vm.PickOptionCommand.ExecuteAsync((vm.Questions[0], "Postgres"));
        var p = w.Rpc.ActionsNamed("factory.answer").Single();
        Assert.Equal(("q1", "Postgres"), (p.Str("question"), p.Str("answer")));
        Assert.Equal("Finishing what it started", FactoriesViewModel.StatusTitle("windingDown"));
    }

    [Fact]
    public async Task BuildSessionsStartALead()
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", Wire.ParseObject("""{"sessions":[{"id":"l","title":"Lead","space":"build","role":"lead","scope":"android"},{"id":"h","title":"Helper","space":"build","scope":"android","lead":"l"}]}""")!);
        w.Rpc.Action("session.lead", Wire.Of(("id", "new-lead")));
        w.Rpc.On("session.get", Wire.Of(("count", 0)));
        var vm = new Sessions.BuildSessionsViewModel(w.Services, "Android", "android");
        await vm.LoadAsync();
        Assert.Equal([0, 1], vm.Groups.Single().Rows.Select(r => r.Indent));
        vm.Brief = "Add dark mode";
        vm.AsLead = true;
        await vm.StartCommand.ExecuteAsync(null);
        var p = w.Rpc.ActionsNamed("session.lead").Single();
        Assert.Equal(("Add dark mode", "android", 2), (p.Str("brief"), p.Str("scope"), p.Int("helpers")));
        Assert.Equal("new-lead", vm.Chat!.SessionId);
    }

    [Fact]
    public async Task TestScreenShowsBuildsWhyOneFailedAndFixesIt()
    {
        var w = new TestWorld();
        w.Rpc.On("test.status", Wire.ParseObject("""
            {"targets":[{"id":"ios","title":"iPhone app","ready":false,"checklist":[{"id":"xcode","title":"Xcode","status":"missing","help":"Needs a Mac"}]},
                        {"id":"web","title":"Website","ready":true,"checklist":[],"working":{"step":"Starting the dev server…","since":1765283000}}],
             "compatibility":{"checked":true,"good":false,"findings":[{"title":"iOS builds","detail":"Xcode only runs on a Mac","canStill":"Edit and review","cannot":"Build or install"}]},
             "deliveries":[{"id":"b1","scope":"acme","target":"android","kind":"apk","title":"Android app","state":"failed","number":7,"created":1765283000,
                            "message":"Gradle failed","hasLog":true,"diagnosis":{"title":"Java is missing","detail":"Gradle needs a JDK.","fixes":["repair","retry"]}}]}
            """)!);
        w.Rpc.On("test.sources", Wire.ParseObject("""{"local":{"title":"The latest main","branch":"main","latest":true},"sessions":[{"id":"s1","title":"Dark mode","branch":"feature/dark-mode"}]}""")!);
        w.Rpc.On("test.log", Wire.Of(("log", "FAILURE: Build failed"), ("firstError", "FAILURE: Build failed"), ("live", false)));
        w.Rpc.On("test.fix", Wire.Of(("session", "s9"), ("title", "Fix the build"), ("continued", false), ("speech", "A session is fixing it.")));
        w.Rpc.On("test.remove", Wire.Of(("removed", true)));
        var vm = new TestViewModel(w.Services);
        await vm.LoadAsync();
        Assert.False(vm.CompatibilityGood);
        Assert.Equal("Missing", TestViewModel.ChecklistMark(vm.Targets[0].Checklist[0].Status));
        Assert.Equal(["The latest main", "“Dark mode” (dark-mode)"], vm.Sources.Select(x => x.Title));
        Assert.StartsWith("Starting the dev server…", vm.WorkingText(vm.Targets[1]));
        var row = vm.Deliveries.Single();
        Assert.Equal("Java is missing", row.DiagnosisTitle);
        Assert.Equal(["Fix Testing", "Build Again"], row.Fixes.Select(f => f.Title));
        Assert.True(row.CanFix);

        vm.Source = vm.Sources[1];
        await vm.DeliverCommand.ExecuteAsync(vm.Targets[1]);
        Assert.Equal("s1", w.Rpc.ActionsNamed("test.deliver").Single().Str("session"));

        await vm.ShowLogCommand.ExecuteAsync(row);
        Assert.Equal("FAILURE: Build failed", vm.Log);

        row.FixText = "It worked yesterday";
        await vm.FixCommand.ExecuteAsync(row);
        var fix = w.Rpc.CallsTo("test.fix").Single();
        Assert.Equal(("b1", "It worked yesterday"), (fix.Str("delivery"), fix.Str("text")));
        Assert.Equal("A session is fixing it.", w.Services.Notices.Text);

        w.Event("test.delivery", Wire.Of(("id", "d1"), ("kind", "url"), ("url", "http://localhost:5173"), ("title", "Web preview")));
        Assert.Equal("d1", vm.Deliveries[0].Delivery.Id);
        w.Event("test.removed", Wire.Of(("id", "d1")));
        Assert.DoesNotContain(vm.Deliveries, d => d.Delivery.Id == "d1");
        await vm.RemoveCommand.ExecuteAsync(vm.Deliveries.Single());
        Assert.Empty(vm.Deliveries);

        var apk = new Delivery("d2", "acme", "android", "apk", "Build 3", "http://x/app.apk", 10, "android");
        Assert.True(apk.IsForPhone);
        vm.OpenDeliveryCommand.Execute(apk);
        Assert.DoesNotContain(w.Navigator.Log, l => l.StartsWith("url:"));
        w.Rpc.On("test.send", p => Wire.Of(("sent", true), ("platform", "android")));
        await vm.SendToPhoneCommand.ExecuteAsync(apk);
        Assert.Equal("d2", w.Rpc.CallsTo("test.send").Single().Str("delivery"));
        Assert.Equal("Sent to your Android phone.", w.Services.Notices.Text);
        var ios = new TestTarget("ios", "ios", "iPhone app", "testflight", "TestFlight", true, [], "iPhone builds need a Mac.");
        Assert.False(ios.CanDeliver);
        await vm.DeliverCommand.ExecuteAsync(ios);
        Assert.Single(w.Rpc.ActionsNamed("test.deliver"));
        Assert.Equal("iPhone builds need a Mac.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task StrategiesSaveNeedsTitleAndInstructions()
    {
        var w = new TestWorld();
        w.Rpc.Action("strategies.list", Wire.ParseObject("""{"strategies":[{"slug":"tdd","title":"Test first","origin":"builtIn"}]}""")!);
        var vm = new StrategiesViewModel(w.Services);
        await vm.LoadAsync();
        vm.NewCommand.Execute(null);
        vm.EditTitle = "Pairing";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(w.Rpc.ActionsNamed("strategy.save"));
        vm.EditInstructions = "Work in small steps.";
        await vm.SaveCommand.ExecuteAsync(null);
        var p = w.Rpc.ActionsNamed("strategy.save").Single();
        Assert.Null(p.Str("slug"));
        Assert.Equal("Pairing", p.Str("title"));
    }

    [Fact]
    public async Task MyWorkFallsBackToTheTrackerWithoutWorkStartable()
    {
        var w = new TestWorld();
        w.Rpc.FailingAction("work.startable", "work.startable isn't available on Windows yet.");
        w.Rpc.On("tracker.items", Wire.ParseObject("""{"me":"Me","items":[{"id":1,"type":"Bug","title":"Crash","state":"New","mine":true},{"id":2,"type":"Product Backlog Item","title":"Done one","state":"Done"}]}""")!);
        w.Rpc.Action("overview", Wire.Of(("scope", "acme")));
        w.Rpc.Action("factories.status", Wire.Of(("factories", new JsonArray())));
        var vm = new MyWorkViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Null(vm.Error);
        var item = Assert.Single(vm.Startable);
        Assert.Equal(("bug", 1), (item.Kind, item.Id));
        Assert.NotNull(vm.StartableNote);
    }

    [Fact]
    public async Task MyWorkStartsItems()
    {
        var w = new TestWorld();
        w.Rpc.Action("work.startable", Wire.ParseObject("""{"owner":"meAndUnassigned","items":[{"id":5,"kind":"bug","title":"Crash","mine":true}]}""")!);
        w.Rpc.Action("overview", Wire.ParseObject("""{"scope":"acme","sessionsWaiting":[{"id":"s","title":"Lead","state":"waiting"}]}""")!);
        w.Rpc.Action("factories.status", Wire.Of(("factories", new JsonArray())));
        var vm = new MyWorkViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("meAndUnassigned", vm.Owner);
        Assert.Single(w.Rpc.ActionsNamed("work.startable"));
        await vm.StartCommand.ExecuteAsync(vm.Startable[0]);
        Assert.Null(w.Rpc.ActionsNamed("workitem.implement").Single().Str("mode"));
        vm.Mode = "ask";
        await vm.StartCommand.ExecuteAsync(vm.Startable[0]);
        Assert.Equal("ask", w.Rpc.ActionsNamed("workitem.implement").Last().Str("mode"));
    }
}

public class ProjectsEditorTests
{
    private static JsonObject Config() => Wire.ParseObject("""
        {"current":"android","home":"C:\\Users\\me","projects":[{"id":"acme","title":"Acme Go","locations":[{"name":"app","path":"~/code/app"}],
          "scopes":[{"id":"acme","title":"Acme Go","wide":true},{"id":"android","title":"Android","paths":["~/code/app"]}]}]}
        """)!;

    [Fact]
    public async Task AddsLocationsRelativeToHome()
    {
        var w = new TestWorld();
        w.Rpc.On("projects.config.get", Config());
        var vm = new ProjectsEditorViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("acme", vm.Draft!.Id);
        await vm.AddLocationCommand.ExecuteAsync(null);
        Assert.Equal("~/code/shop", vm.Draft.LocationList.Last().Path);
        Assert.True(vm.IsDirty);
        Assert.Equal("D:\\x", ProjectsEditorViewModel.HomeRelative("D:\\x", "C:\\Users\\me"));
        Assert.Equal("~", ProjectsEditorViewModel.HomeRelative("C:\\Users\\me", "C:\\Users\\me"));
    }

    [Fact]
    public async Task DeletingAScopeIsAskedFirst()
    {
        var w = new TestWorld();
        w.Rpc.On("projects.config.get", Config());
        w.Rpc.On("projects.config.save", Wire.Of(("id", "acme")));
        var vm = new ProjectsEditorViewModel(w.Services);
        await vm.LoadAsync();
        vm.RemoveScopeCommand.Execute(vm.Draft!.Scope("id:android"));
        w.Dialogs.Answer = false;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(w.Rpc.CallsTo("projects.config.save"));
        Assert.Equal("Delete Android? Its entries move to Acme Go.", w.Dialogs.Questions.Single());
        w.Dialogs.Answer = true;
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Single(w.Rpc.CallsTo("projects.config.save").Single().Obj("project")!.Objects("scopes"));
    }

    [Fact]
    public async Task NewProjectNeedsALocation()
    {
        var w = new TestWorld();
        w.Rpc.On("projects.config.get", Config());
        var vm = new ProjectsEditorViewModel(w.Services);
        await vm.LoadAsync();
        vm.NewProjectCommand.Execute(null);
        vm.Rename("Shop");
        Assert.Contains("Add at least one location: a folder the project's code is in.", vm.Problems);
        Assert.False(vm.CanSave);
        await vm.AddLocationCommand.ExecuteAsync(null);
        Assert.True(vm.CanSave);
    }
}

public class VoiceTests
{
    private static (VoiceViewModel Vm, TestWorld W, FakeVoiceDevice D) Make(string engine = "keyless", string? picked = null)
    {
        var w = new TestWorld();
        w.Rpc.On("voice.config", Wire.Of(("engine", engine), ("providerName", "OpenAI Realtime"), ("rate", 1.2), ("language", "da-DK")));
        w.Rpc.On("voice.start", p => Wire.Of(("conversation", "c1"), ("engine", p.Str("engine") ?? picked ?? engine)));
        w.Rpc.On("voice.say", Wire.Of(("turn", "t1")));
        w.Rpc.On("voice.interrupt", Wire.Of(("stopped", true)));
        w.Rpc.On("voice.end", Wire.Of(("ended", true)));
        var d = new FakeVoiceDevice();
        return (new VoiceViewModel(w.Services, d), w, d);
    }

    [Fact]
    public async Task KeylessConversationTakesTurns()
    {
        var (vm, w, d) = Make();
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(VoiceEngine.Keyless, vm.Engine);
        Assert.Equal("configure:1.2:da-DK", d.Log[0]);
        Assert.Equal("Listening", vm.Phase);
        d.SayHeard("What's on today?");
        await Task.Delay(20);
        Assert.Equal("What's on today?", w.Rpc.CallsTo("voice.say").Single().Str("text"));
        w.Event("voice.sentence", Wire.Of(("conversation", "c1"), ("turn", "t1"), ("index", 0), ("text", "Two meetings.")));
        w.Event("voice.done", Wire.Of(("conversation", "c1"), ("turn", "t1"), ("text", "Two meetings.")));
        Assert.Contains("speak:t1:0:Two meetings.", d.Log);
        Assert.Equal("Speaking", vm.Phase);
        d.Done("t1:0");
        Assert.Equal("Listening", vm.Phase);
        Assert.Equal(["user", "assistant:t1"], vm.Bubbles.Select(b => b.Role));
        w.Event("voice.action", Wire.Of(("conversation", "c1"), ("name", "reminder.create"), ("status", "done"), ("speech", "Added.")));
        Assert.Single(vm.Cards);
        vm.EndCommand.Execute(null);
        await Task.Delay(10);
        Assert.Single(w.Rpc.CallsTo("voice.end"));
    }

    [Fact]
    public async Task BargeInInterruptsTheEngine()
    {
        var (vm, w, d) = Make();
        await vm.StartCommand.ExecuteAsync(null);
        d.SayHeard("Tell me a story");
        await Task.Delay(20);
        w.Event("voice.sentence", Wire.Of(("conversation", "c1"), ("turn", "t1"), ("index", 0), ("text", "Once upon a time.")));
        d.Talk();
        await Task.Delay(20);
        Assert.Contains("stop-speak", d.Log);
        Assert.Single(w.Rpc.CallsTo("voice.interrupt"));
        Assert.Equal("Listening", vm.Phase);
    }

    [Fact]
    public async Task ApiEngineStreamsAndFallsBackToKeyless()
    {
        var (vm, w, d) = Make("api");
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(VoiceEngine.Api, vm.Engine);
        d.Streaming!([1, 2, 3, 4]);
        var frame = w.Frames.Sent.Single();
        Assert.Equal(("voice", VoiceViewModel.MicFormat, "c1"), (frame.Kind, frame.Format, frame.Header.Str("conversation")));
        w.Frames.Receive(BinaryFrame.Voice("c1", 1, [9], "pcm24k"));
        Assert.Single(d.Played);
        w.Frames.Receive(BinaryFrame.Voice("other", 1, [9], "pcm24k"));
        Assert.Single(d.Played);
        w.Event("voice.fallback", Wire.Of(("conversation", "c1"), ("reason", "The key was refused."), ("speech", "Switching to the built-in voice.")));
        Assert.Equal(VoiceEngine.Keyless, vm.Engine);
        Assert.Contains("stop-stream", d.Log);
        Assert.Contains("speak:note:0:Switching to the built-in voice.", d.Log);
        Assert.Contains("The key was refused.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task WithoutAMicrophoneStreamTheApiEngineIsNotUsed()
    {
        var (vm, w, d) = Make("api");
        d.CanStreamMicrophone = false;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(VoiceEngine.Keyless, vm.Engine);
        Assert.Contains("Windows' own speech recognition", w.Services.Notices.Text);
    }

    [Fact]
    public async Task KeylessOnlyAsksTheEngineForKeyless()
    {
        var (vm, w, _) = Make("api");
        vm.KeylessOnly = true;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal("keyless", w.Rpc.CallsTo("voice.start").Single().Str("engine"));
        Assert.Equal(VoiceEngine.Keyless, vm.Engine);
    }

    [Fact]
    public async Task TheVoiceScreenOwnsTheMicrophone()
    {
        var (vm, w, _) = Make();
        Assert.True(w.Services.Microphone.TryClaim("meeting"));
        await vm.StartCommand.ExecuteAsync(null);
        Assert.False(vm.Active);
        Assert.Contains("in use", w.Services.Notices.Text);
        w.Services.Microphone.Release("meeting");
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal("voice", w.Services.Microphone.Owner);
        vm.EndCommand.Execute(null);
        Assert.False(w.Services.Microphone.IsBusy);
    }

    [Fact]
    public async Task EventsOfOtherConversationsAreIgnored()
    {
        var (vm, w, d) = Make();
        await vm.StartCommand.ExecuteAsync(null);
        w.Event("voice.sentence", Wire.Of(("conversation", "zzz"), ("turn", "t1"), ("index", 0), ("text", "Not mine")));
        Assert.Empty(vm.Bubbles);
    }
}

public class SetupTests
{
    private static TestWorld World()
    {
        var w = new TestWorld();
        w.Rpc.Action("settings.get", Wire.ParseObject("""
            {"ai":{"brain":"claude","tasks":{"work":{"title":"Work","provider":"claude","model":"opus"}},"providers":[{"id":"claude","name":"Claude Code","models":["opus","sonnet"]},{"id":"codex","name":"Codex"}]},
             "voice":{"engine":"keyless","rate":1,"language":"auto","bargeIn":true,"confirmsRisky":true},
             "meetings":{"language":"da-DK","languages":[{"id":"da-DK","name":"Danish"}],"microphone":true,"computerAudio":false},
             "general":{"appearance":"dark","openIn":"plan","morning":true,"calendarMinutes":10},
             "remote":{"enabled":true,"port":7878,"phones":[{"name":"Pixel 10"}]}}
            """)!);
        w.Rpc.On("projects.config.get", Wire.Of(("projects", new JsonArray())));
        w.Rpc.On("settings.set", p => Wire.Of(("ok", true)));
        return w;
    }

    [Fact]
    public async Task OnboardingPutsImportantStepsFirstAndVoiceOnByDefault()
    {
        var w = World();
        w.Rpc.On("settings.get", Wire.Of(("value", (string?)null)));
        var vm = new OnboardingViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal([OnboardingStep.Brain, OnboardingStep.KnowledgeBase], OnboardingViewModel.Steps.Take(2).Select(s => s.Step));
        Assert.True(vm.VoiceOn);
        Assert.Equal("claude", vm.Brain);
        Assert.False(vm.CanSkip);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal("claude", w.Rpc.ActionsNamed("settings.ai").Single().Str("provider"));
        Assert.Equal(OnboardingStep.KnowledgeBase, vm.Step);
        Assert.False(vm.CanGoNext);
        await vm.PickKnowledgeBaseCommand.ExecuteAsync(null);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(@"C:\Users\me\code\shop", w.Rpc.CallsTo("settings.set").Single().Str("value"));
        await vm.SkipCommand.ExecuteAsync(null);
        Assert.Equal(OnboardingStep.Voice, vm.Step);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal("keyless", w.Rpc.ActionsNamed("settings.voice").Single().Str("engine"));
        Assert.Equal(OnboardingStep.VoiceApi, vm.Step);
        Assert.True(vm.CanSkip);
        Assert.Contains("Recommended on Windows", vm.ApiExplanation);
    }

    [Fact]
    public async Task ApiKeyGoesToCredentialManagerNeverTheSocket()
    {
        var w = World();
        var vm = new OnboardingViewModel(w.Services) { Step = OnboardingStep.VoiceApi, ApiProvider = "gemini", ApiKey = "  AIza-secret  " };
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal("AIza-secret", w.Secrets.Stored["MindWheel/voice-api/gemini"]);
        Assert.True(vm.ApiKeySaved);
        Assert.Equal("", vm.ApiKey);
        Assert.DoesNotContain(w.Rpc.Calls, c => c.Params.ToJsonString().Contains("AIza-secret"));
        Assert.Equal("api", w.Rpc.ActionsNamed("settings.voice").Single().Str("engine"));
        Assert.Equal(OnboardingStep.Tracker, vm.Step);
    }

    [Fact]
    public async Task OnboardingConnectsTheTrackerPairsAndFinishes()
    {
        var w = World();
        w.Rpc.On("session.new", Wire.Of(("id", "setup-1")));
        var vm = new OnboardingViewModel(w.Services) { Step = OnboardingStep.Tracker, Tracker = "jira" };
        await vm.ConnectTrackerCommand.ExecuteAsync(null);
        Assert.Contains("Jira", w.Rpc.CallsTo("session.new").Single().Str("message"));
        Assert.Equal("setup-1", vm.TrackerSession);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(OnboardingStep.Phone, vm.Step);
        Assert.Contains("doesn't know", vm.PairingProblem);
        w.Rpc.On("remote.pairing.show", Wire.ParseObject("{\"enabled\":true,\"status\":\"starting\",\"pairing\":{\"code\":\"123456\",\"invite\":null},\"devices\":[]}")!);
        await vm.ShowPairingCommand.ExecuteAsync(null);
        Assert.Equal("123456", vm.Phones.PairingCode);
        Assert.True(vm.Phones.WaitingForInvite);
        Assert.Null(vm.PairingProblem);
        w.Event("remote.changed", Wire.ParseObject("{\"enabled\":true,\"status\":\"running\",\"pairing\":{\"code\":\"123456\",\"invite\":{\"url\":\"kb://pair?v=1&code=123456\"}},\"devices\":[]}"));
        Assert.Equal("kb://pair?v=1&code=123456", vm.Phones.InviteUrl);
        Assert.False(vm.Phones.WaitingForInvite);
        w.Rpc.On("remote.pairing.hide", Wire.Of(("enabled", true), ("status", "running")));
        var finished = false;
        vm.Finished += () => finished = true;
        await vm.NextCommand.ExecuteAsync(null);
        await vm.NextCommand.ExecuteAsync(null);
        Assert.Equal(OnboardingStep.Done, vm.Step);
        Assert.True(finished);
        Assert.Contains(w.Rpc.CallsTo("settings.set"), p => p.Str("key") == DesktopKeys.OnboardingDone);
        Assert.Contains(w.Rpc.CallsTo("settings.set"), p => p.Str("key") == DesktopKeys.KeepWorkingInBackground && p.Bool("value") == true);
        Assert.Single(w.Rpc.CallsTo("remote.pairing.hide"));
    }

    [Fact]
    public async Task OnboardingShowsToolsAndChecksAgain()
    {
        var w = World();
        var refreshed = 0;
        w.Rpc.On("desktop.tools", p =>
        {
            if (p.Bool("refresh") == true) refreshed++;
            return Wire.ParseObject("{\"claude\":{\"found\":" + (refreshed > 0 ? "true" : "false") + ",\"problem\":\"Install Claude Code.\"},\"git\":{\"found\":true},\"python\":{\"found\":true},\"plugin\":{\"found\":true,\"path\":\"p\"},\"knowledgeBase\":{\"path\":\"C:\\\\kb\",\"loaded\":true},\"ready\":" + (refreshed > 0 ? "true" : "false") + "}")!;
        });
        var vm = new OnboardingViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("Install Claude Code.", vm.Tools[0].Detail);
        Assert.False(vm.ToolsReady);
        Assert.Equal("C:\\kb", vm.KnowledgeBasePath);
        await vm.CheckToolsAgainCommand.ExecuteAsync(null);
        Assert.True(vm.ToolsReady);
    }

    [Fact]
    public async Task PhonesFollowRemoteChanged()
    {
        var w = World();
        w.Rpc.On("remote.status", Wire.ParseObject("{\"enabled\":false,\"status\":\"off\",\"port\":7878,\"devices\":[{\"id\":\"d1\",\"name\":\"Pixel\",\"connected\":false}]}")!);
        w.Rpc.On("remote.device.rename", p => Wire.ParseObject("{\"enabled\":false,\"devices\":[{\"id\":\"d1\",\"name\":\"" + p.Str("name") + "\"}]}")!);
        w.Rpc.On("remote.device.remove", _ => Wire.ParseObject("{\"devices\":[]}")!);
        var vm = new PhonesViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("Off", vm.StatusTitle);
        w.Dialogs.PromptAnswer = "Work phone";
        await vm.RenameCommand.ExecuteAsync(vm.Devices[0]);
        Assert.Equal("Work phone", vm.Devices[0].Name);
        await vm.RemoveCommand.ExecuteAsync(vm.Devices[0]);
        Assert.True(vm.IsEmpty);
        Assert.Contains("Remove Work phone?", w.Dialogs.Questions.Single());
        vm.Enabled = true;
        vm.Port = 7900;
        await vm.SaveAccessCommand.ExecuteAsync(null);
        Assert.Equal(["remote.port", "remote.enabled"], w.Rpc.CallsTo("settings.set").Select(p => p.Str("key")));
        w.Event("remote.changed", Wire.ParseObject("{\"enabled\":true,\"status\":\"running\",\"outcome\":{\"paired\":\"Pixel 10\"},\"devices\":[{\"id\":\"d2\",\"name\":\"Pixel 10\",\"connected\":true}]}"));
        Assert.Equal("Pixel 10 paired.", vm.Outcome);
        Assert.Equal("Phones can connect", vm.StatusTitle);
    }

    [Fact]
    public async Task SettingsLoadAndSave()
    {
        var w = World();
        w.Rpc.On("settings.get", Wire.Of((DesktopKeys.KeepWorkingInBackground, true), ("user.name", "Mads")));
        w.Rpc.On("remote.status", Wire.Of(("enabled", false)));
        var vm = new SettingsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.Equal("claude", vm.Brain);
        Assert.Equal(2, vm.Providers.Count);
        Assert.NotNull(vm.Phones);
        Assert.False(vm.MeetingComputerAudio);
        Assert.True(vm.KeepWorkingInBackground);
        Assert.Equal("Mads", vm.UserName);
        vm.VoiceRate = 1.5;
        await vm.SaveVoiceCommand.ExecuteAsync(null);
        Assert.Equal(1.5, w.Rpc.ActionsNamed("settings.voice").Single().Double("rate"));
        vm.ApiKey = "sk-1";
        await vm.SaveApiKeyCommand.ExecuteAsync(null);
        Assert.True(vm.HasApiKey);
        await vm.RemoveApiKeyCommand.ExecuteAsync(null);
        Assert.False(vm.HasApiKey);
        Assert.Equal("keyless", w.Rpc.ActionsNamed("settings.voice").Last().Str("engine"));
    }

    [Fact]
    public async Task ActionBrowserBuildsFormsAndShowsResults()
    {
        var w = World();
        w.Rpc.On("actions.list", Wire.ParseObject("""
            {"areas":["Reminders and Goals"],"actions":[{"name":"reminder.create","area":"Reminders and Goals","about":"Add a reminder.","risk":"write",
              "input":{"properties":{"title":{"type":"string"},"due":{"type":"string"},"scope":{"type":"string"}},"required":["title"]}}]}
            """)!);
        w.Rpc.Action("reminder.create", Wire.Of(("id", "r1")), "Added a reminder.");
        var vm = new ActionBrowserViewModel(w.Services);
        await vm.LoadAsync();
        vm.Selected = vm.Areas[0].Actions[0];
        Assert.Equal("acme", vm.Fields.Single(f => f.Spec.Name == "scope").Value);
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal("Needed", vm.Fields[0].Problem);
        vm.Fields[0].Value = "Call Bo";
        await vm.RunCommand.ExecuteAsync(null);
        Assert.Equal("Added a reminder.", vm.Speech);
        Assert.NotEmpty(vm.Result);
        vm.Query = "nothing like it";
        Assert.True(vm.IsEmpty);
    }
}
