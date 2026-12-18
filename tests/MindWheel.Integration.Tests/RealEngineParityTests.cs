using System.Text.Json.Nodes;
using MindWheel.Client.Actions;
using MindWheel.Client.Api;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Knowledge;
using MindWheel.ViewModels.Plan;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;

namespace MindWheel.Integration.Tests;

/// <summary>What the Mac gained since 2026-11-24, against the real engine: questions, keeping, restoring, usage, facts to approve, meeting notes, testing, skills, instances.</summary>
public class RealEngineParityTests
{
    private static async Task<EngineFixture> StartAsync(Action<EngineFixture>? seed = null)
    {
        var f = new EngineFixture();
        seed?.Invoke(f);
        await f.StartAsync();
        return f;
    }

    private static MindWheelApi Api(EngineFixture f) => new(f.Rpc, new ActionRunner(f.Rpc, _ => Task.FromResult(true)));

    private static AppServices Services(EngineFixture f, HelloInfo? hello = null) =>
        new(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new Navigation()) { Scope = "demo", Hello = hello };

    private static async Task RequireStubAsync(EngineFixture f)
    {
        var tools = DesktopTools.Parse(await f.Rpc.CallAsync("desktop.tools", Wire.Of(("refresh", true))));
        Assert.True(tools.Claude.Path == f.StubClaude, $"The engine found claude at {tools.Claude.Path ?? "(none)"}, not the stub; not starting sessions.");
        Assert.True(tools.Claude.Ok, tools.Claude.Detail);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [EngineFact]
    public async Task HelloSaysWhatTheEngineCanDo()
    {
        await using var f = await StartAsync();
        var hello = f.Connection.LastHello!;
        Assert.Contains("dismissQuestion", hello.Features);
        Assert.Contains("restart", hello.Features);
        var usage = await Api(f).UsageAsync();
        Assert.False(usage.Limited);
        var instances = await Api(f).InstancesAsync();
        Assert.NotEmpty(instances.Instances);
    }

    [EngineFact]
    public async Task AQuestionIsAnsweredFromItsButtonsOrDismissed()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var api = Api(f);
        var id = await api.SessionNewAsync("plan", "Colours", "demo", "Please ASK me which colour");
        await EngineFixture.Until(() => api.SessionsAsync("demo").GetAwaiter().GetResult().Any(s => s.Id == id && s.NeedsYou), TimeSpan.FromSeconds(30));

        var services = Services(f, f.Connection.LastHello);
        var chat = new ChatViewModel(services, id);
        await chat.LoadAsync();
        Assert.Equal(["Red", "Blue"], chat.Choices.Select(c => c.Label));
        Assert.True(chat.CanDismissQuestion);

        var waiting = new NeedsYouViewModel(services);
        await waiting.LoadAsync();
        Assert.Contains(waiting.Cards, c => c.Session.Id == id && c.Choices.Count == 2);

        await chat.DismissQuestionCommand.ExecuteAsync(null);
        var after = (await api.SessionsAsync("demo")).Single(s => s.Id == id);
        Assert.True(after.QuestionLeftBehind);
        Assert.False(after.NeedsYou);
        await chat.LoadAsync();
        Assert.Empty(chat.Choices);
        var dismissed = Assert.Single(chat.Rows, r => r.IsDismissed);
        Assert.False(dismissed.IsBubble);
        Assert.Contains("• Red", dismissed.Text);
        Assert.Contains((await f.Rpc.CallAsync("session.get", Wire.Of(("id", id), ("since", 0)))).Objects("items"), i => i.Bool("dismissed") == true);

        await api.SessionSendAsync(id, "Blue then");
        await EngineFixture.Until(() =>
            f.Rpc.CallAsync("session.get", Wire.Of(("id", id), ("since", 0))).GetAwaiter().GetResult()
                .Objects("items").Any(i => (i.Str("text") ?? "").Contains("Stub reply: Blue then", StringComparison.Ordinal)), TimeSpan.FromSeconds(30));
        chat.Dispose();
        waiting.Dispose();
    }

    [EngineFact]
    public async Task ASessionAsksBeforeItIsArchived()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var api = Api(f);
        Assert.Contains("archiveAsk", f.Connection.LastHello!.Features);
        var id = await api.SessionNewAsync("build", "Wrap-up", "demo", "Please WRAP UP");
        SessionInfo Now() => api.SessionsAsync("demo").GetAwaiter().GetResult().Single(s => s.Id == id);
        await EngineFixture.Until(() => Now().AsksArchive, TimeSpan.FromSeconds(30));
        Assert.Equal("waiting", Now().State);
        Assert.False(Now().Archived);

        var services = Services(f, f.Connection.LastHello);
        var chat = new ChatViewModel(services, id);
        await chat.LoadAsync();
        Assert.True(chat.HasArchiveAsk);
        await chat.AnswerArchiveCommand.ExecuteAsync(false);
        Assert.False(Now().AsksArchive);
        Assert.False(Now().Archived);
        Assert.False(chat.HasArchiveAsk);

        await api.SessionSendAsync(id, "WRAP UP now");
        await EngineFixture.Until(() => Now().AsksArchive, TimeSpan.FromSeconds(30));
        var waiting = new NeedsYouViewModel(services);
        await waiting.LoadAsync();
        var card = Assert.Single(waiting.Cards, c => c.Session.Id == id);
        Assert.True(card.AsksArchive);
        Assert.True(card.CanDismiss);
        await card.DismissCommand.ExecuteAsync(null);
        Assert.False(Now().AsksArchive);
        Assert.False(Now().Archived);

        await api.SessionSendAsync(id, "WRAP UP for good");
        await EngineFixture.Until(() => Now().AsksArchive, TimeSpan.FromSeconds(30));
        await waiting.LoadAsync();
        await Assert.Single(waiting.Cards, c => c.Session.Id == id).AnswerArchiveCommand.ExecuteAsync(true);
        var all = await api.SessionsAsync("demo", archived: true);
        Assert.True(all.Single(s => s.Id == id).Archived);
        chat.Dispose();
        waiting.Dispose();
    }

    [EngineFact]
    public async Task AMessageWaitingForTheTurnIsTakenBack()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var api = Api(f);
        Assert.Contains("cancelMessage", f.Connection.LastHello!.Features);
        var id = await api.SessionNewAsync("plan", "Slow one", "demo", "Take it SLOW please");
        SessionInfo Now() => api.SessionsAsync("demo").GetAwaiter().GetResult().Single(s => s.Id == id);
        await EngineFixture.Until(() => Now().Busy, TimeSpan.FromSeconds(30));
        await api.SessionSendAsync(id, "Also write the docs");
        await EngineFixture.Until(() => Now().CanTakeBack, TimeSpan.FromSeconds(10));

        var chat = new ChatViewModel(Services(f, f.Connection.LastHello), id);
        await chat.LoadAsync();
        Assert.True(chat.CanTakeBack);
        var row = Assert.Single(chat.Rows, r => r.ShowsTakeBack);
        Assert.Equal("Also write the docs", row.Text);
        Assert.True(row.WaitsForTurn);
        chat.Draft = "and the tests";
        Assert.True(chat.Escape());
        await EngineFixture.Until(() => chat.Draft.StartsWith("Also write the docs", StringComparison.Ordinal), TimeSpan.FromSeconds(10));
        Assert.Equal("Also write the docs\n\nand the tests", chat.Draft);
        await EngineFixture.Until(() => !Now().CanTakeBack, TimeSpan.FromSeconds(10));
        Assert.Equal(0, Now().Queued);

        await EngineFixture.Until(() => !Now().Busy, TimeSpan.FromSeconds(30));
        var items = (await f.Rpc.CallAsync("session.get", Wire.Of(("id", id), ("since", 0)))).Objects("items");
        Assert.DoesNotContain(items, i => i.Str("role") == "user" && (i.Str("text") ?? "").Contains("Also write the docs", StringComparison.Ordinal));
        Assert.False((await api.CancelMessageAsync(id)).Taken);
        chat.Dispose();
    }

    [EngineFact]
    public async Task SessionsAreKeptIncognitoArchivedAndBroughtBack()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var api = Api(f);
        var quiet = await api.SessionNewAsync(new NewSession("plan", "Private", "demo", null) { Incognito = true });
        Assert.Contains(await api.SessionsAsync("demo"), s => s.Id == quiet && s.Incognito);
        Assert.Equal("saved", (await api.SessionKeepingAsync(quiet, "saved")).Str("keeping"));

        var id = await api.SessionNewAsync("plan", "Keep me", "demo", "Hello there");
        await EngineFixture.Until(() =>
            f.Rpc.CallAsync("session.get", Wire.Of(("id", id), ("since", 0))).GetAwaiter().GetResult()
                .Objects("items").Any(i => i.Str("role") == "assistant"), TimeSpan.FromSeconds(30));
        await api.SessionArchiveAsync(id, true);
        Assert.Contains(await api.SessionsAsync("demo", archived: true), s => s.Id == id && s.Archived);
        var back = await SessionRestore.RestoreAsync(api, id, "Keep me");
        Assert.False(back.Gone);
        Assert.Contains(await api.SessionsAsync("demo"), s => s.Id == id && !s.Archived);
    }

    [EngineFact]
    public async Task ProposedFactsWaitAcrossScopesAndAreDecided()
    {
        await using var f = await StartAsync(f => Write(Path.Combine(f.Kb, "projects", "demo", "inbox", "2026-12-09-the-shell-is-winui.md"),
            "---\ntitle: The shell is WinUI 3\ndate: 2026-12-09\nproposed_section: facts\nproposed_by: test\nreason: Seen in the code\n---\nThe Windows shell uses WinUI 3.\n"));
        var services = Services(f);
        var vm = new ProposedFactsViewModel(services);
        await vm.LoadAsync();
        var fact = Assert.Single(vm.Facts);
        Assert.Equal("The shell is WinUI 3", fact.Title);
        Assert.False(fact.IsChange);
        await vm.ApproveCommand.ExecuteAsync(fact);
        Assert.Empty(vm.Facts);
        Assert.Empty(await Api(f).FactsPendingAsync());
        Assert.Contains(await Api(f).EntriesAsync("demo", "facts"), e => e.Title == "The shell is WinUI 3");
        vm.Dispose();
    }

    [EngineFact]
    public async Task MeetingNotesAreListedAndEdited()
    {
        await using var f = await StartAsync(f => Write(Path.Combine(f.Kb, "projects", "demo", "meetings", "2026-12-08-daily-standup.md"),
            "---\ntitle: Daily stand-up\ndate: 2026-12-08\nstart: \"09:30\"\n---\n- Engine builds on Windows\n"));
        var vm = new MeetingNotesViewModel(Services(f));
        await vm.LoadAsync();
        var row = vm.Days.SelectMany(d => d.Notes).Single();
        Assert.Equal("Daily stand-up", row.Title);
        Assert.Contains("Engine builds on Windows", row.Note.Notes);
        Assert.Contains(vm.Kinds, k => k.Key == "standup");

        vm.EditCommand.Execute(row);
        vm.EditSummary = "Ship the Windows shell on Friday.";
        await vm.SaveEditCommand.ExecuteAsync(null);
        var page = await Api(f).MeetingNotesAsync("demo", null, "2026-12-08", null, null);
        var note = Assert.Single(page.Notes);
        Assert.Equal("Ship the Windows shell on Friday.", note.Summary);
        Assert.Contains("Engine builds on Windows", note.Notes);
        vm.Dispose();
    }

    [EngineFact]
    public async Task TestingListsSourcesLogsAndRemovesBuilds()
    {
        await using var f = await StartAsync();
        var api = Api(f);
        var sources = await api.TestSourcesAsync("demo");
        Assert.False(string.IsNullOrWhiteSpace(sources.LocalTitle));
        var missing = await Assert.ThrowsAsync<RemoteException>(() => api.TestLogAsync(EngineFixture.SeededDelivery));
        Assert.Equal(ErrorCodes.NotFound, missing.Code);
        await api.TestRemoveAsync(EngineFixture.SeededDelivery);
        await f.EventAsync("test.removed", e => e.Data.Text("id") == EngineFixture.SeededDelivery, TimeSpan.FromSeconds(10));
        Assert.DoesNotContain((await api.TestStatusAsync("demo")).Deliveries, d => d.Id == EngineFixture.SeededDelivery);
    }

    [EngineFact]
    public async Task SkillsFromThePluginAreListed()
    {
        await using var f = await StartAsync();
        var skills = await Api(f).SkillsAsync(null, "demo");
        Assert.Contains(skills, s => s.Command.StartsWith("/mindwheel:", StringComparison.Ordinal));
        Assert.NotEmpty(SkillInfo.Matches(skills, "mindwheel"));
    }

    private sealed class Navigation : INavigator
    {
        public List<string> Log { get; } = [];
        public void OpenSection(string sectionId) => Log.Add("section:" + sectionId);
        public void OpenEntry(string id) => Log.Add("entry:" + id);
        public void OpenSession(string id) => Log.Add("session:" + id);
        public void OpenFactoryEditor(string? id) { }
        public void OpenNewTasks(string? factoryId = null) { }
        public void GoBack() { }
        public void OpenProjectsEditor(string? projectId) { }
        public void OpenMeeting(string? meetingId) { }
        public void OpenWorkItem(int id) { }
        public void OpenUrl(string url) => Log.Add("url:" + url);
        public void OpenPreview(string delivery, string path, string title) => Log.Add("preview:" + delivery);
        public void OpenDiagram(string source, string title) { }
        public void OpenCapture(string session, string url) { }
    }

    [EngineFact]
    public async Task ArchitectureDiagramsAndSharingDefaults()
    {
        await using var f = await StartAsync(f => Write(Path.Combine(f.Kb, "projects", "demo", "architecture", "engine-host.md"),
            "---\ntitle: Engine host\n---\nHow the shell reaches the engine.\n\n```mermaid\nflowchart LR\n  Shell --> Engine\n```\n"));
        var vm = new ArchitectureViewModel(Services(f));
        await vm.LoadAsync();
        Assert.Null(vm.Error);
        Assert.Contains(vm.Entries, e => e.Title == "Engine host");
        vm.Tab = ArchitectureTab.Diagrams;
        for (var i = 0; i < 50 && (vm.DiagramsLoading || vm.Diagrams.Count == 0); i++) await Task.Delay(100);
        var diagram = Assert.Single(vm.Diagrams);
        Assert.Equal("Engine host", diagram.Title);
        Assert.Contains("Shell --> Engine", diagram.Source);
        vm.OpenDiagramCommand.Execute(diagram);
        vm.Dispose();

        var defaults = await Api(f).SharingDefaultsAsync("demo");
        Assert.NotNull(defaults);
    }
    [EngineFact]
    public async Task AlwaysAllowedToolsAreListedAndRemovedInSettings()
    {
        await using var f = await StartAsync();
        // The list lives in the engine's preferences, which outlive the throwaway home on a Mac: start empty.
        Assert.True((await Api(f).RunAsync("tools.always_allowed", Wire.Of(("set", Array.Empty<string>())))).Ok);
        var settings = new SettingsViewModel(Services(f));
        await settings.LoadAsync();
        Assert.True(settings.HasAlwaysAllowed);
        Assert.True(settings.AlwaysAllowedIsEmpty);

        var set = await Api(f).RunAsync("tools.always_allowed", Wire.Of(("set", new[] { "Bash(git:*)", "WebFetch" })));
        Assert.True(set.Ok, set.Speech);
        await settings.LoadAsync();
        Assert.Equal(["Bash(git:*)", "WebFetch"], settings.AlwaysAllowed.Select(r => r.Pattern));
        Assert.Equal("git commands", settings.AlwaysAllowed[0].Label);

        await settings.RemoveAlwaysAllowedCommand.ExecuteAsync(settings.AlwaysAllowed[0]);
        Assert.Equal(["WebFetch"], settings.AlwaysAllowed.Select(r => r.Pattern));
        var after = await Api(f).RunAsync("tools.always_allowed");
        Assert.Equal(["WebFetch"], after.Data.Strings("tools"));
        await Api(f).RunAsync("tools.always_allowed", Wire.Of(("set", Array.Empty<string>())));
        settings.Dispose();
    }

    [EngineFact]
    public async Task WorkItemStateRulesAreAddedChangedAndRemoved()
    {
        await using var f = await StartAsync();
        var vm = new TrackerRulesViewModel(Services(f));
        await vm.LoadAsync();
        Assert.Null(vm.Error);
        Assert.True(vm.IsEmpty);
        Assert.Equal(["start", "pr", "merged"], vm.Events.Select(e => e.Id));

        vm.AddCommand.Execute(null);
        vm.EditEvent = "merged";
        vm.EditType = "Bug";
        vm.EditAction = TrackerRulesViewModel.Move;
        vm.EditState = "Resolved";
        vm.EditTarget = "state:Resolved";
        Assert.True(vm.CanSave);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.False(vm.IsEditing);
        var row = Assert.Single(Assert.Single(vm.Groups, g => g.Title == "All Projects").Rules);
        Assert.Equal("merged", row.Rule.Event);
        Assert.Equal("Bug", row.Rule.Type);
        Assert.Equal("Resolved", row.Rule.State);
        Assert.Contains("Resolved", row.PlainSentence);

        vm.EditCommand.Execute(row);
        vm.EditAction = "leave";
        await vm.SaveCommand.ExecuteAsync(null);
        var changed = Assert.Single(vm.Groups.SelectMany(g => g.Rules));
        Assert.Equal(row.Rule.Id, changed.Rule.Id);
        Assert.Equal("leave", changed.Rule.Action);

        await vm.RemoveCommand.ExecuteAsync(changed);
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Groups);
        vm.Dispose();
    }

    [EngineFact]
    public async Task ARuleMovesToABoardColumn()
    {
        await using var f = await StartAsync();
        var vm = new TrackerRulesViewModel(Services(f));
        await vm.LoadAsync();
        var r = await Api(f).RunAsync("tracker.rules", Wire.Of(("set", new System.Text.Json.Nodes.JsonObject
        {
            ["event"] = "pr", ["scope"] = null, ["type"] = "Bug", ["tag"] = null, ["action"] = "column", ["column"] = "In PR",
        })));
        Assert.True(r.Ok, r.Speech);
        await vm.LoadAsync();
        var row = Assert.Single(vm.Groups.SelectMany(g => g.Rules));
        Assert.Equal("column", row.Rule.Action);
        Assert.Equal("In PR", row.Rule.Column);
        Assert.Contains("In PR", row.PlainSentence);

        vm.EditCommand.Execute(row);
        Assert.Equal(TrackerRulesViewModel.Move, vm.EditAction);
        Assert.Equal("column:In PR", vm.EditTarget);
        await vm.RemoveCommand.ExecuteAsync(row);
        Assert.True(vm.IsEmpty);
        vm.Dispose();
    }

    [EngineFact]
    public async Task ClosingTheBoardQuestionForASessionThatDoesntAskIsAccepted()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var id = await Api(f).SessionNewAsync("build", "Board", "demo");
        var r = await Api(f).RunAsync("session.tracker", Wire.Of(("id", id), ("dismiss", true)));
        Assert.True(r.Ok, r.Speech);
        var column = await Api(f).RunAsync("session.tracker", Wire.Of(("id", id), ("column", "In PR")));
        Assert.True(column.Ok, column.Speech);
        Assert.Equal("It doesn't ask about the board now.", column.Speech);
    }

    [EngineFact]
    public async Task ABoardAnswerForASessionThatDoesntAskSaysSo()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var id = await Api(f).SessionNewAsync("build", "Board", "demo");
        var r = await Api(f).RunAsync("session.tracker", Wire.Of(("id", id), ("state", "Active")));
        Assert.True(r.Ok, r.Speech);
        Assert.Equal("It doesn't ask about the board now.", r.Speech);
    }

    [EngineFact]
    public async Task NotificationRulesAreShownChangedAndTested()
    {
        // A second project to mute: tests running beside this one notify about "demo".
        await using var f = await StartAsync(f => File.WriteAllText(Path.Combine(f.Kb, "kb.json"),
            """{"version": 1, "projects": [{"id": "demo", "title": "Demo", "paths": []}, {"id": "quiet", "title": "Quiet", "paths": []}]}"""));
        // The engine keeps the rules in its preferences, which outlive the throwaway home on a Mac: start from the
        // defaults and put them back afterwards, so other tests' notifications aren't held back.
        await ResetNotificationRulesAsync(f);
        try
        {
            await ChangeNotificationRulesAsync(f);
        }
        finally
        {
            await ResetNotificationRulesAsync(f);
        }
    }

    private static async Task ResetNotificationRulesAsync(EngineFixture f)
    {
        var defaults = Wire.ParseObject("""
            {"kinds":{"needsYou":true,"permission":true,"factoryQuestion":true,"reviewReady":true,"prComments":true,"buildFailed":true,
                      "limit":true,"workItemAsk":true,"prMerged":false,"sessionDone":false,"factoryDone":false,"errors":false},
             "onlyInBackground":true,"perSessionMinutes":10,"quietHours":false,"quietFrom":"22:00","quietTo":"07:00","mutedScopes":[]}
            """)!;
        var r = await Api(f).RunAsync("notifications.rules", Wire.Of(("set", defaults)));
        Assert.True(r.Ok, r.Speech);
    }

    private static async Task ChangeNotificationRulesAsync(EngineFixture f)
    {
        var vm = new NotificationSettingsViewModel(Services(f));
        await vm.LoadAsync();
        Assert.Null(vm.Error);
        Assert.True(vm.IsAvailable);
        Assert.False(vm.CantNotify);
        Assert.Contains(vm.Kinds, k => k.Id == "needsYou" && k.IsOn);
        Assert.Contains(vm.Kinds, k => k.Id == "prComments" && k.IsOn);
        Assert.Contains(vm.Kinds, k => k.Id == "sessionDone" && !k.IsOn);
        Assert.All(vm.Kinds, k => Assert.False(string.IsNullOrWhiteSpace(k.Detail)));
        Assert.True(vm.OnlyInBackground);
        Assert.Equal("10", vm.PerSessionMinutes);
        Assert.Contains(vm.MinuteChoices, c => c.Id == "0" && c.Title == "No limit");
        Assert.Contains(vm.Projects, p => p.Scope == "demo");
        Assert.Contains(vm.Projects, p => p.Scope == "quiet" && p.Title == "Quiet");

        // Quiet hours that don't hold back the notifications of tests running now.
        var now = DateTime.Now.TimeOfDay;
        var from = new TimeSpan((now.Hours + 2) % 24, 0, 0);
        var to = new TimeSpan((now.Hours + 3) % 24, 0, 0);
        vm.Kinds.Single(k => k.Id == "sessionDone").IsOn = true;
        vm.PerSessionMinutes = "5";
        vm.QuietTo = to;
        vm.QuietFrom = from;
        vm.QuietHours = true;
        vm.Projects.Single(p => p.Scope == "quiet").IsMuted = true;

        // Each change is saved as it is made; read the rules afresh until the last one is in.
        var again = new NotificationSettingsViewModel(Services(f));
        for (var end = DateTime.UtcNow.AddSeconds(10); ; await Task.Delay(100))
        {
            await again.LoadAsync();
            if (again.Projects.Single(p => p.Scope == "quiet").IsMuted || DateTime.UtcNow > end) break;
        }
        Assert.True(again.Kinds.Single(k => k.Id == "sessionDone").IsOn);
        Assert.Equal("5", again.PerSessionMinutes);
        Assert.True(again.QuietHours);
        Assert.Equal(from, again.QuietFrom);
        Assert.Equal(to, again.QuietTo);
        Assert.True(again.Projects.Single(p => p.Scope == "quiet").IsMuted);
        Assert.False(again.Projects.Single(p => p.Scope == "demo").IsMuted);

        await again.SendTestCommand.ExecuteAsync(null);
        await EngineFixture.Until(() => f.Services.Toasts.Any(t => t.Title == "MindWheel"), TimeSpan.FromSeconds(10),
            () => "No test toast; toasts: " + string.Join(", ", f.Services.Toasts.Select(t => t.Title)));
        vm.Dispose();
        again.Dispose();
    }
}
