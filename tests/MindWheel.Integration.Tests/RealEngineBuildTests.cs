using System.Text.Json.Nodes;
using MindWheel.Client.Actions;
using MindWheel.Client.Api;
using MindWheel.Client.Config;
using MindWheel.Client.Connection;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Editors;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Shell;

namespace MindWheel.Integration.Tests;

/// <summary>Build mode against the real engine: sessions on a stub Claude Code, factories, projects, testing.</summary>
public class RealEngineBuildTests
{
    private static async Task<EngineFixture> StartAsync()
    {
        var f = new EngineFixture();
        await f.StartAsync();
        return f;
    }

    private static MindWheelApi Api(EngineFixture f) => new(f.Rpc, new ActionRunner(f.Rpc, _ => Task.FromResult(true)));

    /// <summary>Never start a session unless the engine found the stub: a real claude would run on the user's account.</summary>
    private static async Task RequireStubAsync(EngineFixture f)
    {
        var tools = DesktopTools.Parse(await f.Rpc.CallAsync("desktop.tools", Wire.Of(("refresh", true))));
        Assert.True(tools.Claude.Path == f.StubClaude,
            $"The engine found claude at {tools.Claude.Path ?? "(none)"}, not the stub at {f.StubClaude}; not starting sessions.");
        Assert.True(tools.Claude.Ok, tools.Claude.Detail);
    }

    private static async Task<JsonObject> WaitForReplyAsync(EngineFixture f, string id, Func<JsonObject, bool> done, TimeSpan? timeout = null)
    {
        JsonObject got = new();
        await EngineFixture.Until(() =>
        {
            got = f.Rpc.CallAsync("session.get", Wire.Of(("id", id), ("since", 0))).GetAwaiter().GetResult();
            return done(got);
        }, timeout ?? TimeSpan.FromSeconds(30), () => "session.get: " + got.ToJsonString());
        return got;
    }

    private static bool HasAssistant(JsonObject r, string text) =>
        r.Objects("items").Any(i => i.Str("role") == "assistant" && (i.Str("text") ?? "").Contains(text, StringComparison.Ordinal));

    [EngineFact]
    public async Task TheEngineFindsTheStubClaude()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
    }

    [EngineFact]
    public async Task SessionsRunListWaitAndShow()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var api = Api(f);

        var plan = await api.SessionNewAsync("plan", "Stub chat", "demo", "Hello there");
        Assert.False(string.IsNullOrEmpty(plan));
        await f.EventAsync("session.changed", e => e.Data.Text("id") == plan, TimeSpan.FromSeconds(30));
        await WaitForReplyAsync(f, plan, r => HasAssistant(r, "Stub reply: Hello there"));
        var listed = await api.SessionsAsync("demo");
        var item = listed.Single(s => s.Id == plan);
        Assert.Equal("plan", item.Space);
        Assert.Contains(listed, s => s.Id == plan);

        await api.SessionSendAsync(plan, "Please ASK me which colour");
        await EngineFixture.Until(() => f.Services.Toasts.Any(t => t.Action == "session:" + plan), TimeSpan.FromSeconds(30),
            () => "No platform.notify session:" + plan + "; toasts: " + string.Join(", ", f.Services.Toasts.Select(t => t.Action)));
        var waiting = (await api.SessionsAsync("demo")).Single(s => s.Id == plan);
        Assert.True(waiting.NeedsYou, $"state {waiting.State}");
        var needs = await f.EventAsync("desktop.needsYou", e => NeedsYou.Parse(e.Data).Items.Any(s => s.Id == plan), TimeSpan.FromSeconds(10));
        Assert.True(NeedsYou.Parse(needs.Data).Count >= 1);
        var state = await f.Rpc.DesktopStateAsync();
        Assert.Contains(state.NeedsYou.Items, s => s.Id == plan);

        await api.SessionSendAsync(plan, "Red");
        await WaitForReplyAsync(f, plan, r => HasAssistant(r, "Stub reply: Red"));

        var build = await api.SessionNewAsync("build", "Stub build", "demo", "Build the thing");
        await WaitForReplyAsync(f, build, r => HasAssistant(r, "Stub reply: Build the thing"));
        Assert.Contains(await api.SessionsAsync(), s => s.Id == build && s.Space == "build");

        var moved = await api.RunAsync("session.to_build", Wire.Of(("id", plan)));
        Assert.True(moved.Ok, moved.Speech);
        var show = await f.EventAsync("desktop.show", e => e.Data.Str("screen") == "session" && e.Data.Text("id") == plan, TimeSpan.FromSeconds(10));
        Assert.Equal(plan, show.Data.Text("id"));

        await api.SessionArchiveAsync(build, true);
        Assert.DoesNotContain(await api.SessionsAsync(), s => s.Id == build);
        Assert.Contains(await api.SessionsAsync(archived: true), s => s.Id == build && s.Archived);

        var (assistant, _) = await api.AssistantAsync("demo", fresh: false);
        Assert.Equal("assistant", assistant.Role);
        Assert.True(File.ReadAllText(f.StubLog).Contains("stream-json"), "The stub never ran a session.");
    }

    [EngineFact]
    public async Task TheChatAndSessionListViewModelsFollowTheEngine()
    {
        await using var f = new EngineFixture();
        var shell = new ShellViewModel(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), f.Connection, frames: f.Connection.Rpc);
        await f.StartAsync();
        await RequireStubAsync(f);
        await EngineFixture.Until(() => shell.Services.Scope == "demo", TimeSpan.FromSeconds(10));

        var sessions = new BuildSessionsViewModel(shell.Services, "Demo", "demo") { Brief = "Make the header navy" };
        await sessions.StartCommand.ExecuteAsync(null);
        Assert.NotNull(sessions.Chat);
        var chat = sessions.Chat!;
        await EngineFixture.Until(() => chat.Items.Any(i => i.Role == "assistant" && i.Text.Contains("Stub reply")), TimeSpan.FromSeconds(30),
            () => "chat: " + string.Join(" | ", chat.Items.Select(i => $"{i.Role}: {i.Text}")));
        await sessions.LoadAsync();
        Assert.Contains(sessions.Groups.SelectMany(g => g.Rows), r => r.Session.Id == chat.SessionId);

        chat.Draft = "And the footer";
        await chat.SendCommand.ExecuteAsync(null);
        await EngineFixture.Until(() => chat.Items.Any(i => i.Role == "assistant" && i.Text.Contains("And the footer")), TimeSpan.FromSeconds(30));
        await chat.RetryCommand.ExecuteAsync(null);
        await chat.StopCommand.ExecuteAsync(null);
        Assert.NotEqual(NoticeKind.Problem, shell.Notices.Kind);
        shell.Dispose();
    }

    [EngineFact]
    public async Task ASessionsProgressShowsAboveTheChatAndNeverInIt()
    {
        await using var f = new EngineFixture();
        var shell = new ShellViewModel(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), f.Connection, frames: f.Connection.Rpc);
        await f.StartAsync();
        await RequireStubAsync(f);
        await EngineFixture.Until(() => shell.Services.Scope == "demo", TimeSpan.FromSeconds(10));

        var sessions = new BuildSessionsViewModel(shell.Services, "Demo", "demo") { Brief = "Make the header navy" };
        await sessions.StartCommand.ExecuteAsync(null);
        var chat = sessions.Chat!;
        await EngineFixture.Until(() => chat.Items.Any(i => i.Role == "assistant"), TimeSpan.FromSeconds(30));
        chat.Draft = "And the footer";
        await chat.SendCommand.ExecuteAsync(null);
        await EngineFixture.Until(() => chat.Progress.IsShown, TimeSpan.FromSeconds(45),
            () => "no progress; chat: " + string.Join(" | ", chat.Items.Select(i => $"{i.Role}: {i.Text}")));

        Assert.Equal("Step 2 of 3 · Change the header", chat.Progress.Headline);
        Assert.EndsWith("Changing the header colour · Next: Check it works", chat.Progress.Detail);
        Assert.Equal([ProgressStepState.Done, ProgressStepState.Current, ProgressStepState.Later], chat.Progress.Steps.Select(s => s.State));
        var listed = (await Api(f).SessionsAsync("demo")).Single(s => s.Id == chat.SessionId);
        Assert.Equal(["Read the task", "Change the header", "Check it works"], listed.Progress!.Steps);
        Assert.DoesNotContain(chat.Items, i => i.Text.Contains("Change the header", StringComparison.Ordinal));
        shell.Dispose();
    }

    [EngineFact]
    public async Task TryAgainSitsUnderTheLastErrorWhileTheEngineCanRetryIt()
    {
        await using var f = new EngineFixture();
        var shell = new ShellViewModel(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), f.Connection, frames: f.Connection.Rpc);
        await f.StartAsync();
        await RequireStubAsync(f);
        await EngineFixture.Until(() => shell.Services.Scope == "demo", TimeSpan.FromSeconds(10));
        Assert.True(shell.Services.Has("retry"));

        var sessions = new BuildSessionsViewModel(shell.Services, "Demo", "demo") { Brief = "Make the header navy" };
        await sessions.StartCommand.ExecuteAsync(null);
        var chat = sessions.Chat!;
        Assert.False(chat.RetryInMenu);
        string Why() => "chat: " + string.Join(" | ", chat.Items.Select(i => $"{i.Role}: {i.Text}"));
        await EngineFixture.Until(() => chat.Items.Any(i => i.Role == "assistant"), TimeSpan.FromSeconds(30), Why);
        Assert.DoesNotContain(chat.Rows, r => r.ShowsRetry);

        chat.Draft = "BREAK the build";
        await chat.SendCommand.ExecuteAsync(null);
        await EngineFixture.Until(() => chat.Rows.Any(r => r.ShowsRetry), TimeSpan.FromSeconds(30), Why);
        var broke = chat.Rows.Single(r => r.ShowsRetry);
        Assert.Same(chat.Rows.Last(r => r.IsError), broke);
        Assert.False(broke.WaitsForConnection);
        Assert.True(chat.Session!.CanRetry);
        Assert.False(chat.Session.ConnectionLost);
        await chat.RetryCommand.ExecuteAsync(null);
        await EngineFixture.Until(() => chat.Items.Any(i => i.Role == "assistant" && i.Text.Contains("BREAK the build")) && !chat.Rows.Any(r => r.ShowsRetry),
            TimeSpan.FromSeconds(30), Why);

        chat.Draft = "DROP the cache";
        await chat.SendCommand.ExecuteAsync(null);
        await EngineFixture.Until(() => chat.Rows.Any(r => r.ShowsRetry && r.WaitsForConnection), TimeSpan.FromSeconds(30), Why);
        var listed = (await Api(f).SessionsAsync("demo")).Single(s => s.Id == chat.SessionId);
        Assert.True(listed.ConnectionLost);
        Assert.True(listed.CanRetry);
        var dropped = chat.Rows.Single(r => r.ShowsRetry);
        Assert.Same(chat.Rows.Last(r => r.IsError), dropped);
        var retrying = chat.RetryCommand.ExecuteAsync(null);
        Assert.True(dropped.IsRetrying);
        Assert.Equal(ChatRowViewModel.RetryingTitle, dropped.RetryTitle);
        await retrying;
        await EngineFixture.Until(() => chat.Items.Any(i => i.Role == "assistant" && i.Text.Contains("DROP the cache")) && !chat.Rows.Any(r => r.ShowsRetry || r.WaitsForConnection),
            TimeSpan.FromSeconds(30), Why);
        listed = (await Api(f).SessionsAsync("demo")).Single(s => s.Id == chat.SessionId);
        Assert.False(listed.ConnectionLost);
        Assert.False(listed.CanRetry);
        Assert.NotEqual(NoticeKind.Problem, shell.Notices.Kind);
        shell.Dispose();
    }

    [EngineFact]
    public async Task FactoryConfigRoundTrip()
    {
        await using var f = await StartAsync();
        var api = Api(f);
        await SaveShopAsync(api);
        await api.KbRunAsync(["settings", "set", "tracker.kind", "local", "--project", "web"]);
        var fresh = await api.FactoryConfigAsync(null);
        Assert.Null(fresh.Draft.Id);
        Assert.Contains(fresh.Options.Scopes, s => s.Id == "web");

        var bad = await Assert.ThrowsAsync<RemoteException>(() => api.SaveFactoryAsync(fresh.Draft.WithName("No scope").WithScopes([])));
        Assert.Equal(ErrorCodes.BadParams, bad.Code);
        Assert.False(string.IsNullOrWhiteSpace(bad.Message));

        var draft = fresh.Draft.WithName("Demo bugs").WithScopes(["web"]).SetBool("pbis", false).WithMaxParallel(2);
        var id = await api.SaveFactoryAsync(draft);
        Assert.False(string.IsNullOrEmpty(id));
        var saved = await api.FactoryConfigAsync(id);
        Assert.Equal("Demo bugs", saved.Draft.Name);
        Assert.Equal(["web"], saved.Draft.Scopes);
        Assert.False(saved.Draft.Pbis);
        Assert.Equal(2, saved.Draft.MaxParallel);

        var status = await api.DataAsync("factories.status");
        Assert.Contains(status.Objects("factories").Select(Factory.Parse), x => x.Id == id && x.Status == "never");

        var editor = new FactoryEditorViewModel(new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()), id);
        await editor.LoadAsync();
        Assert.Null(editor.Error);
        editor.MaxParallel = 3;
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(3, (await api.FactoryConfigAsync(id)).Draft.MaxParallel);

        await api.DeleteFactoryAsync(id);
        Assert.DoesNotContain((await api.DataAsync("factories.status")).Objects("factories"), x => x.Text("id") == id);
    }

    [EngineFact]
    public async Task AFactoryShowsItsBoardAndTakesQuestionsAboutIt()
    {
        await using var f = await StartAsync();
        var api = Api(f);
        await SaveShopAsync(api);
        await api.KbRunAsync(["settings", "set", "tracker.kind", "local", "--project", "web"]);
        var draft = (await api.FactoryConfigAsync(null)).Draft.WithName("Web board").WithScopes(["web"]);
        var id = await api.SaveFactoryAsync(draft);

        var board = await api.FactoryBoardAsync(id, refresh: false);
        Assert.Equal(id, board.Factory.Id);
        Assert.NotEmpty(board.Lanes);
        Assert.All(board.Lanes, l => Assert.False(string.IsNullOrWhiteSpace(l.Title)));

        var vm = new FactoriesViewModel(new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()) { Scope = "web" });
        await vm.LoadAsync();
        Assert.Null(vm.Error);
        var row = Assert.Single(vm.Rows, r => r.Factory.Id == id);
        Assert.False(row.HasAbout);
        await vm.OpenBoardCommand.ExecuteAsync(row.Factory);
        Assert.True(vm.ShowsBoard);
        Assert.Equal(board.Lanes.Count, vm.Lanes.Count);
        vm.CloseBoardCommand.Execute(null);
        Assert.False(vm.ShowsBoard);
        vm.Dispose();
        await api.DeleteFactoryAsync(id);
    }

    /// <summary>A project with an iPhone app and a web site, each its own scope, the project-wide one first.</summary>
    private static async Task<ProjectInfo> SaveShopAsync(MindWheelApi api)
    {
        var draft = ProjectDraft.New().WithTitle("Shop").WithNewId("shop")
            .AddLocation("~/code/app", "app").AddLocation("~/code/site", "site")
            .AddScope("Shop").AddScope("iPhone").AddScope("Web");
        draft = draft.TogglePath(draft.ScopeList[1].Key, "~/code/app").TogglePath(draft.ScopeList[2].Key, "~/code/site");
        Assert.Empty(draft.Problems());
        var saved = await api.SaveProjectAsync(draft);
        Assert.Equal("shop", saved.Str("id"));
        Assert.Equal(["shop-wide", "iphone", "web"], saved.Strings("scopes"));
        return (await api.ProjectsConfigAsync()).Project("shop")!;
    }

    [EngineFact]
    public async Task ProjectsConfigSaveAndTestingWithAnIPhoneApp()
    {
        await using var f = await StartAsync();
        var api = Api(f);
        var shop = await SaveShopAsync(api);
        await f.EventAsync("projects.changed", timeout: TimeSpan.FromSeconds(10));
        Assert.Equal(3, shop.Scopes.Count);
        Assert.True(shop.Locations.All(l => l.Exists), string.Join(", ", shop.Locations.Select(l => $"{l.Path} {l.Exists}")));

        var editor = new ProjectsEditorViewModel(new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()), "shop");
        await editor.LoadAsync();
        editor.AddScopeCommand.Execute(null);
        editor.RenameScope(editor.SelectedScopeKey!, "Docs");
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(4, (await api.ProjectsConfigAsync()).Project("shop")!.Scopes.Count);
        editor.RemoveScopeCommand.Execute(editor.Draft!.ScopeList.Single(s => s.Title == "Docs"));
        await editor.SaveCommand.ExecuteAsync(null);
        Assert.Equal(3, (await api.ProjectsConfigAsync()).Project("shop")!.Scopes.Count);

        var detected = await api.RunAsync("test.detect", Wire.Of(("scope", "iphone")));
        Assert.True(detected.Ok, detected.Speech);
        var status = await api.TestStatusAsync("iphone");
        var ios = Assert.Single(status.Targets, t => t.Type == "ios");
        Assert.NotNull(ios.Unavailable);
        Assert.False(ios.CanDeliver);
        Assert.Contains("Mac", ios.Unavailable);

        var vm = new TestViewModel(new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()) { Scope = "iphone" });
        await vm.LoadAsync();
        Assert.Null(vm.Error);
        await vm.DeliverCommand.ExecuteAsync(vm.Targets.Single(t => t.Type == "ios"));
        Assert.Contains("Mac", vm.Targets.Single().Unavailable);
    }

    [EngineFact]
    public async Task TestSendGoesToThePhonesAgain()
    {
        await using var f = await StartAsync();
        var api = Api(f);
        var missing = await Assert.ThrowsAsync<RemoteException>(() => api.SendToPhoneAsync("no-such-delivery"));
        Assert.Equal(ErrorCodes.NotFound, missing.Code);

        var status = await api.TestStatusAsync("demo");
        var seeded = Assert.Single(status.Deliveries, d => d.Id == EngineFixture.SeededDelivery);
        Assert.True(seeded.IsForPhone);
        Assert.Equal("android", await api.SendToPhoneAsync(seeded.Id));

        var vm = new TestViewModel(new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()) { Scope = "demo" });
        await vm.LoadAsync();
        await vm.SendToPhoneCommand.ExecuteAsync(vm.Deliveries.Single(d => d.Delivery.Id == EngineFixture.SeededDelivery).Delivery);
    }

    [EngineFact]
    public async Task EveryBuildScreenLoads()
    {
        await using var f = await StartAsync();
        await RequireStubAsync(f);
        var services = new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()) { Scope = "demo" };
        var api = Api(f);
        var item = await api.RunAsync("workitem.create", Wire.Of(("title", "Crash on start"), ("kind", "bug"), ("scope", "demo")));
        Assert.True(item.Ok, item.Speech);
        var pages = new PageViewModel[]
        {
            new BuildOverviewViewModel(services), new MyWorkViewModel(services), new FactoriesViewModel(services),
            new StrategiesViewModel(services), new TestViewModel(services), new MindWheel.ViewModels.Plan.BacklogViewModel(services),
            new MindWheel.ViewModels.Plan.PullRequestsViewModel(services), new MindWheel.ViewModels.Plan.ProjectViewModel(services),
            new BuildSessionsViewModel(services, "Demo", "demo"), new PlanSessionsViewModel(services), new AssistantViewModel(services),
        };
        ((MindWheel.ViewModels.Plan.BacklogViewModel)pages[5]).MineOnly = false;
        // The new bug is unassigned; work.startable shows only the user's own work unless asked for everyone's.
        ((MyWorkViewModel)pages[1]).Owner = "everyone";
        var problems = new List<string>();
        foreach (var page in pages)
        {
            await page.LoadAsync();
            if (page.Error is { } e) problems.Add($"{page.GetType().Name}: {e}");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems) + "\n(workitem.create: " + item.Speech + ")");
        Assert.NotEmpty(((StrategiesViewModel)pages[3]).Strategies);
        Assert.Contains(((MyWorkViewModel)pages[1]).Startable, i => i.Title == "Crash on start");
        Assert.Contains(((MindWheel.ViewModels.Plan.BacklogViewModel)pages[5]).Items, i => i.Title == "Crash on start");
    }

    /// <summary>
    /// A session started in a terminal in a project's folder: found, read like a session and followed live while it
    /// shows; carried on together, what is written in the terminal afterwards is the user's own (<c>from.kind</c>
    /// <c>outside</c>), on their side with where it was written.
    /// </summary>
    [EngineFact]
    public async Task AnOutsideSessionIsFollowedLiveAndWhatIsWrittenThereIsTheUsers()
    {
        var f = new EngineFixture();
        await using var _ = f;
        var cwd = Path.Combine(f.Code, "app");
        Directory.CreateDirectory(cwd);
        File.WriteAllText(Path.Combine(f.Kb, "kb.json"), new JsonObject
        {
            ["version"] = 1,
            ["projects"] = new JsonArray(new JsonObject { ["id"] = "demo", ["title"] = "Demo", ["paths"] = new JsonArray(cwd) }),
        }.ToJsonString());
        var id = Guid.NewGuid().ToString();
        var folder = Path.Combine(f.Home, ".claude", "projects", new string(cwd.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()));
        Directory.CreateDirectory(folder);
        var transcript = Path.Combine(folder, id + ".jsonl");
        string Line(string type, JsonNode content) => new JsonObject
        {
            ["type"] = type, ["sessionId"] = id, ["cwd"] = cwd, ["entrypoint"] = "cli",
            ["timestamp"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"),
            ["message"] = new JsonObject { ["role"] = type, ["content"] = content },
        }.ToJsonString() + "\n";
        static JsonArray Text(string t) => new(new JsonObject { ["type"] = "text", ["text"] = t });
        File.WriteAllText(transcript, Line("user", "Fix the build") + Line("assistant", Text("**Fixed.**")));
        await f.StartAsync();

        var services = new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()) { Scope = "demo" };
        await EngineFixture.Until(() => OutsideSession.ParseList(Api(f).RunAsync("outside.list").GetAwaiter().GetResult().Data).Any(o => o.Id == id),
            TimeSpan.FromSeconds(60), () => "outside.list never found the terminal session");
        using var vm = new BuildSessionsViewModel(services, "Demo", "demo");
        await vm.LoadAsync();
        var row = Assert.Single(vm.Outside, o => o.Session.Id == id);
        await vm.OpenOutsideCommand.ExecuteAsync(row);
        Assert.True(row.IsSelected);
        var detail = vm.OutsideDetail!;
        Assert.Equal(2, detail.Rows.Count);
        Assert.Equal("Terminal", detail.Rows[0].WrittenElsewhere);
        Assert.Contains(detail.Rows[1].Pieces, p => p.Bold && p.Text == "Fixed.");

        File.AppendAllText(transcript, Line("assistant", Text("Also ran the tests.")));
        await EngineFixture.Until(() => detail.Rows.Count == 3, TimeSpan.FromSeconds(20), () => $"{detail.Rows.Count} rows");

        await detail.TogetherCommand.ExecuteAsync(null);
        var shared = vm.Chat?.SessionId;
        Assert.NotNull(shared);
        File.AppendAllText(transcript, Line("user", "Written in the terminal"));
        await WaitForReplyAsync(f, shared!, r => r.Objects("items").Any(i => i.Str("text") == "Written in the terminal" || i.Str("body") == "Written in the terminal"));
        using var chat = new ChatViewModel(services, shared!, space: "build");
        await chat.LoadAsync();
        var mine = chat.Rows.Last(r => r.IsMessage);
        Assert.True(mine.IsUser);
        Assert.Equal("Terminal", mine.WrittenElsewhere);
        Assert.False(mine.IsFromSomeoneElse);
    }

    [EngineFact]
    public async Task TestingKnowsWhatItBuildsFromAndSaysSo()
    {
        await using var f = await StartAsync();
        var sources = await Api(f).TestSourcesAsync("demo");
        Assert.NotNull(sources.Checked);
        var vm = new TestViewModel(new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()) { Scope = "demo" });
        await vm.LoadAsync();
        await EngineFixture.Until(() => vm.SourcesKnown, TimeSpan.FromSeconds(30));
        Assert.Equal(sources.ChoiceTitle(null), vm.BuildsFrom);
        Assert.Equal(TestViewModel.SourcesHelp, vm.BuildFromText);
    }

    [EngineFact]
    public async Task MoveToDoneIsAskedOfTheEngineAndItsAnswerShows()
    {
        await using var f = await StartAsync();
        var api = Api(f);
        await SaveShopAsync(api);
        await api.KbRunAsync(["settings", "set", "tracker.kind", "local", "--project", "web"]);
        var id = await api.SaveFactoryAsync((await api.FactoryConfigAsync(null)).Draft.WithName("Web board").WithScopes(["web"]));
        var services = new AppServices(f.Rpc, f.Connection.Rpc.Events, new InlineDispatcher(), new Dialogs(), new NoNavigation()) { Scope = "web" };
        var card = new BoardCardViewModel(services, id, new BoardCard(99, "Not one of its tasks", "web", "task", "review", false, null, null) { CanFinish = true }, () => Task.CompletedTask);
        await card.FinishCommand.ExecuteAsync(null);
        Assert.Equal(NoticeKind.Problem, services.Notices.Kind);
        Assert.Contains("#99", services.Notices.Text);
        await api.DeleteFactoryAsync(id);
    }

    private sealed class NoNavigation : INavigator
    {
        public void OpenSection(string sectionId) { }
        public void OpenEntry(string id) { }
        public void OpenSession(string id) { }
        public void OpenFactoryEditor(string? id) { }
        public void OpenNewTasks(string? factoryId = null) { }
        public void GoBack() { }
        public void OpenProjectsEditor(string? projectId) { }
        public void OpenMeeting(string? meetingId) { }
        public void OpenWorkItem(int id) { }
        public void OpenUrl(string url) { }
        public void OpenPreview(string delivery, string path, string title) { }
        public void OpenDiagram(string source, string title) { }
        public void OpenCapture(string session, string url) { }
    }
}
