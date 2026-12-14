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
}
