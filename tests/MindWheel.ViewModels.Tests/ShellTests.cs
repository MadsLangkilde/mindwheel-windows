using System.Text.Json.Nodes;
using MindWheel.Client.Connection;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Structure;
using MindWheel.Tests.Shared;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Knowledge;
using MindWheel.ViewModels.Layout;
using MindWheel.ViewModels.Plan;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;
using MindWheel.ViewModels.Shell;

namespace MindWheel.ViewModels.Tests;

public class ShellTests
{
    private static readonly HelloInfo Hello = new("Desk", 1, "Claude", "android",
        [new Scope("acme", "Acme Go", "acme", "Acme Go", true), new Scope("android", "Android", "acme", "Acme Go"), new Scope("loose", "Loose")],
        ["facts", "decisions"], true, []);

    private static (ShellViewModel Shell, FakeRpc Rpc, EventBus Events, FakeConnection Conn) Make(bool onboarded = true)
    {
        var rpc = new FakeRpc();
        rpc.On("desktop.state", Wire.ParseObject("""{"mode":"plan","needsYou":3,"notice":"Synced 2 minutes ago"}""")!);
        rpc.On("app.structure", p => Wire.ParseObject("""
            {"modes":[{"id":"plan","sections":[{"id":"today","title":"Today","icon":"sun.max"},{"id":"sessions","title":"Sessions","needsYou":2},
              {"id":"facts","title":"Facts","group":"Planning"},{"id":"decisions","title":"Decisions","group":"Planning"}]},
             {"id":"build","sections":[{"id":"overview","title":"Overview"},{"id":"factories","title":"Software Factories"},
              {"id":"scope:android","title":"Android","group":"Sessions","needsYou":1}]}]}
            """)!);
        rpc.On("settings.get", p => Wire.Of(("value", onboarded)));
        rpc.On("desktop.mode", p => Wire.Of(("mode", p.Str("mode"))));
        rpc.Action("today.plan", Wire.Of(("day", "2026-11-23")));
        var events = new EventBus();
        var conn = new FakeConnection();
        var shell = new ShellViewModel(rpc, events, new InlineDispatcher(), new FakeDialogs(), conn);
        return (shell, rpc, events, conn);
    }

    [Fact]
    public void ShowsWhyItIsNotConnected()
    {
        var (shell, _, _, conn) = Make();
        Assert.False(shell.IsConnected);
        Assert.Equal("Starting MindWheel's engine…", shell.ConnectionText);
        conn.Set(new ConnectionState.Unreachable(new ConnectionProblem(ConnectionProblem.Kinds.EngineMissing), 4, DateTimeOffset.UnixEpoch));
        Assert.Contains("isn't installed", shell.ConnectionText);
        Assert.Contains("Reinstall", shell.ConnectionTips);
        shell.RetryCommand.Execute(null);
        Assert.Equal(1, conn.Retries);
    }

    [Fact]
    public void ConnectingBuildsTheWindow()
    {
        var (shell, rpc, _, conn) = Make();
        conn.Connect(Hello);
        Assert.True(shell.IsConnected);
        Assert.Equal("Acme Go · Android", shell.ScopeTitle);
        Assert.Equal(2, shell.ScopeGroups.Count);
        Assert.Equal(["today", "sessions", "header:Planning", "facts", "decisions"], shell.Sidebar.Select(s => s.Id));
        Assert.True(shell.Sidebar[2].IsHeader);
        Assert.Equal(2, shell.PlanNeedsYou);
        Assert.Equal(1, shell.BuildNeedsYou);
        Assert.Equal(3, shell.NeedsYouTotal);
        Assert.Equal("Synced 2 minutes ago", shell.Notices.Text);
        Assert.IsType<TodayViewModel>(shell.Page);
        Assert.Equal("android", rpc.CallsTo("app.structure").Last().Str("scope"));
    }

    [Fact]
    public async Task SwitchingModeTellsTheEngineAndShowsBuild()
    {
        var (shell, rpc, _, conn) = Make();
        conn.Connect(Hello);
        await shell.SwitchModeCommand.ExecuteAsync(Mode.Build);
        Assert.True(shell.IsBuild);
        Assert.Equal("build", rpc.CallsTo("desktop.mode").Single().Str("mode"));
        Assert.Equal(["overview", "factories", "header:Sessions", "scope:android"], shell.Sidebar.Select(s => s.Id));
        Assert.IsType<BuildOverviewViewModel>(shell.Page);
        shell.Navigate("scope:android");
        Assert.IsType<BuildSessionsViewModel>(shell.Page);
    }

    [Fact]
    public async Task ChoosingAProjectSelectsItOnTheEngine()
    {
        var (shell, rpc, _, conn) = Make();
        conn.Connect(Hello);
        await shell.SelectScopeCommand.ExecuteAsync(Hello.Scopes[0]);
        Assert.Equal("acme", rpc.ActionsNamed("project.select").Single().Str("scope"));
        Assert.Equal("acme", shell.Services.Scope);
        Assert.Equal("Acme Go", shell.ScopeTitle);
    }

    [Fact]
    public void EventsReachTheChrome()
    {
        var (shell, rpc, events, conn) = Make();
        conn.Connect(Hello);
        events.Publish(new RemoteEvent("desktop.notice", Wire.Of(("text", "Factory Bugs needs you"))));
        Assert.Equal("Factory Bugs needs you", shell.Notices.Text);
        events.Publish(new RemoteEvent("desktop.needsYou", Wire.Of(("count", 5))));
        Assert.Equal(5, shell.NeedsYouTotal);
        conn.NextHello = Hello with { Scopes = [.. Hello.Scopes, new Scope("web", "Web", "acme", "Acme Go")] };
        var before = rpc.CallsTo("app.structure").Count();
        events.Publish(new RemoteEvent("projects.changed", new JsonObject()));
        Assert.Equal(3, shell.ScopeGroups[0].Scopes.Count);
        Assert.True(rpc.CallsTo("app.structure").Count() > before);
    }

    [Fact]
    public void TheEngineCanShowAScreen()
    {
        var (shell, rpc, events, conn) = Make();
        rpc.On("factory.config.get", Wire.Of(("name", "New")));
        conn.Connect(Hello);
        var fronted = 0;
        shell.BringToFront += () => fronted++;
        events.Publish(new RemoteEvent("desktop.show", Wire.Of(("screen", "factory"), ("id", "f1"))));
        Assert.IsType<FactoriesViewModel>(shell.Page);
        Assert.Equal(Mode.Build, shell.Mode);
        events.Publish(new RemoteEvent("desktop.show", Wire.Of(("screen", "decisions"))));
        Assert.Equal(Mode.Plan, shell.Mode);
        Assert.Equal("decisions", ((EntryListViewModel)shell.Page!).Section);
        Assert.Equal(2, fronted);
    }

    [Fact]
    public void DesktopStateEventsUpdateTheChrome()
    {
        var (shell, rpc, events, conn) = Make();
        rpc.On("settings.set", p => Wire.Of(("key", p.Str("key")), ("value", p["value"]?.DeepClone())));
        conn.Connect(Hello);
        events.Publish(new RemoteEvent("desktop.state", Wire.ParseObject("{\"mode\":\"build\",\"needsYou\":{\"count\":1,\"items\":[{\"id\":\"s1\",\"title\":\"Lead\",\"space\":\"build\",\"needsYou\":true}]},\"factories\":[{\"id\":\"f\",\"questions\":[{\"id\":\"q\",\"text\":\"?\"}]}],\"loadError\":\"No knowledge base at C:\\\\kb\"}")!));
        Assert.Equal(Mode.Build, shell.Mode);
        Assert.Equal("Lead", shell.NeedsYouItems.Single().Title);
        Assert.Equal(1, shell.FactoryQuestions);
        Assert.Equal(NoticeKind.Problem, shell.Notices.Kind);
        Assert.Equal("Choose another folder", shell.Notices.ActionTitle);
        shell.Notices.RunActionCommand.Execute(null);
        Assert.Equal("knowledgeBase.path", rpc.CallsTo("settings.set").Single().Str("key"));
        Assert.Null(shell.LoadError);
        events.Publish(new RemoteEvent("desktop.needsYou", Wire.Of(("count", 0), ("items", new System.Text.Json.Nodes.JsonArray()))));
        Assert.Empty(shell.NeedsYouItems);
    }

    [Fact]
    public async Task ToastClicksNavigateAndScopesUseDesktopScope()
    {
        var (shell, rpc, _, conn) = Make();
        rpc.On("desktop.scope", p => Wire.Of(("scope", p.Str("scope"))));
        rpc.On("session.get", Wire.Of(("count", 0)));
        conn.Connect(Hello);
        var fronted = 0;
        shell.BringToFront += () => fronted++;
        shell.ToastClicked("session:abc:1");
        Assert.Equal("abc:1", Assert.IsType<ChatViewModel>(shell.Page).SessionId);
        shell.ToastClicked("review");
        Assert.IsType<TestViewModel>(shell.Page);
        Assert.Equal(2, fronted);
        await shell.SelectScopeCommand.ExecuteAsync(Hello.Scopes[0]);
        Assert.Equal("acme", rpc.CallsTo("desktop.scope").Single().Str("scope"));
        Assert.Empty(rpc.ActionsNamed("project.select"));
    }

    [Fact]
    public void AToastAboutPullRequestsOpensThem()
    {
        var (shell, _, _, conn) = Make();
        conn.Connect(Hello);
        var fronted = 0;
        shell.BringToFront += () => fronted++;
        shell.ToastClicked("prs");
        Assert.IsType<PullRequestsViewModel>(shell.Page);
        Assert.Equal(1, fronted);
        shell.ToastClicked("factory:shop-factory");
        Assert.IsType<FactoriesViewModel>(shell.Page);
    }

    [Fact]
    public void OpensOnboardingOnTheFirstRun()
    {
        var (shell, _, _, conn) = Make(onboarded: false);
        conn.Connect(Hello);
        Assert.IsType<OnboardingViewModel>(shell.Page);
    }

    [Fact]
    public void AnEngineWithoutStructureGetsTheDefaultSidebar()
    {
        var (shell, rpc, _, conn) = Make();
        rpc.On("app.structure", _ => throw new RemoteException(ErrorCodes.UnknownMethod, "no"));
        conn.Connect(Hello);
        Assert.Contains(shell.Sidebar, s => s.Id == "facts");
        Assert.DoesNotContain(shell.Sidebar, s => s.Id == "research");
    }

    [Fact]
    public void PagesForEverySection()
    {
        var w = new TestWorld();
        w.Services.KbSections = ["customsection"];
        PageViewModel P(string id, Mode m = Mode.Plan) => PageFactory.Create(id, id, m, w.Services, new FakeVoiceDevice());
        Assert.IsType<TodayViewModel>(P("today"));
        Assert.IsType<RemindersViewModel>(P("reminders"));
        Assert.IsType<GoalsViewModel>(P("goals"));
        Assert.IsType<ProjectViewModel>(P("project"));
        Assert.IsType<PlanSessionsViewModel>(P("sessions"));
        Assert.IsType<BuildSessionsViewModel>(P("sessions", Mode.Build));
        Assert.IsType<FactsViewModel>(P("facts"));
        Assert.IsType<FollowupsViewModel>(P("followups"));
        Assert.IsType<MeetingsViewModel>(P("meetings"));
        Assert.IsType<BacklogViewModel>(P("backlog"));
        Assert.IsType<PullRequestsViewModel>(P("pullRequests"));
        Assert.Equal("ideas", Assert.IsType<EntryListViewModel>(P("ideas")).Section);
        Assert.Equal("overview", Assert.IsType<EntryListViewModel>(P("overview")).Section);
        Assert.Equal("customsection", Assert.IsType<EntryListViewModel>(P("customsection")).Section);
        Assert.IsType<BuildOverviewViewModel>(P("overview", Mode.Build));
        Assert.IsType<FactoriesViewModel>(P("factories", Mode.Build));
        Assert.IsType<TestViewModel>(P("testing", Mode.Build));
        Assert.IsType<StrategiesViewModel>(P("strategies", Mode.Build));
        Assert.IsType<Voice.VoiceViewModel>(P("voice"));
        Assert.IsType<Actions.ActionBrowserViewModel>(P("somethingNew.x"));
    }

    [Fact]
    public void IconsMapWithFallbacks()
    {
        Assert.Equal("", IconMap.Glyph("sun.max", "today"));
        Assert.Equal("", IconMap.Glyph(null, "scope:android"));
        Assert.Equal("", IconMap.Glyph("unknown.symbol", "ideas"));
        Assert.Equal("", IconMap.Glyph(null, "mystery"));
    }

    [Fact]
    public void NoticeBarKeepsProblemsAcrossPages()
    {
        var n = new NoticeBarViewModel();
        n.Show("Saved.", NoticeKind.Success);
        n.PageChanged();
        Assert.False(n.IsVisible);
        n.Show("Couldn't save.", NoticeKind.Problem);
        n.PageChanged();
        Assert.True(n.IsVisible);
        var ran = false;
        n.Show("Undo?", NoticeKind.Info, "Undo", () => ran = true);
        n.RunActionCommand.Execute(null);
        Assert.True(ran);
        Assert.False(n.IsVisible);
    }

    [Fact]
    public async Task BackGoesToTheScreenASessionOrNewTasksWasOpenedOverAsItWas()
    {
        var (shell, rpc, _, conn) = Make();
        rpc.Action("factories.status", Wire.ParseObject("""{"factories":[{"id":"f1","name":"Bugs","status":"running","tasks":[],"questions":[]}]}""")!);
        rpc.On("sessions.list", Wire.ParseObject("""{"sessions":[]}""")!);
        rpc.Action("factory.board", Wire.ParseObject("""{"factory":{"id":"f1","name":"Bugs"},"lanes":[{"id":"upNext","title":"Up next","cards":[{"workItem":12,"title":"Crash","kind":"next"}]}]}""")!);
        conn.Connect(Hello);
        await shell.SwitchModeCommand.ExecuteAsync(Mode.Build);
        shell.Navigate("factories");
        var factories = Assert.IsType<FactoriesViewModel>(shell.Page);
        await factories.LoadAsync();
        await factories.OpenBoardCommand.ExecuteAsync(factories.Factories[0]);

        shell.OpenSession("s12");
        Assert.Equal("Back to Software Factories", Assert.IsType<ChatViewModel>(shell.Page).BackTitle);
        rpc.FailingAction("factory.board", "Slow.");
        shell.GoBack();
        var again = Assert.IsType<FactoriesViewModel>(shell.Page);
        Assert.NotSame(factories, again);
        Assert.Equal("factories", shell.SelectedSection);
        Assert.Equal("Crash", again.Lanes.Single().Cards.Single().Card.Title);

        shell.OpenNewTasks("f1");
        Assert.Equal("f1", Assert.IsType<NewTasksViewModel>(shell.Page).Factory);
        Assert.Equal("factories", shell.SelectedSection);
        shell.GoBack();
        Assert.IsType<FactoriesViewModel>(shell.Page);

        shell.Navigate("overview");
        shell.GoBack();
        Assert.Equal("sessions", shell.SelectedSection);
    }
}

public class LayoutTests
{
    [Fact]
    public void ChipsWrapWholeAndNeverOverflow()
    {
        var (rects, width, height) = FlowLayoutMath.Arrange([new(100, 20), new(100, 20), new(100, 20), new(500, 30)], 250, 10, 4);
        Assert.Equal(new ItemRect(0, 0, 100, 20), rects[0]);
        Assert.Equal(new ItemRect(110, 0, 100, 20), rects[1]);
        Assert.Equal(new ItemRect(0, 24, 100, 20), rects[2]);
        Assert.Equal(new ItemRect(0, 48, 250, 30), rects[3]);
        Assert.Equal(250, width);
        Assert.Equal(78, height);
        Assert.All(rects, r => Assert.True(r.X + r.Width <= 250));
    }

    [Fact]
    public void NarrowWidthsStackOnePerRow()
    {
        var (rects, _, _) = FlowLayoutMath.Arrange([new(120, 20), new(120, 20)], 130);
        Assert.Equal(0, rects[1].X);
        Assert.True(rects[1].Y > 0);
        Assert.Equal(0, FlowLayoutMath.Arrange([], 100).Height);
        Assert.Single(FlowLayoutMath.Arrange([new(50, 10), new(50, 10)], double.PositiveInfinity).Rects.Select(r => r.Y).Distinct());
    }

    [Fact]
    public void CardsDecideByTheirOwnWidth()
    {
        Assert.False(AdaptiveCardRule.SideBySide(350));
        Assert.True(AdaptiveCardRule.SideBySide(500));
    }
}
