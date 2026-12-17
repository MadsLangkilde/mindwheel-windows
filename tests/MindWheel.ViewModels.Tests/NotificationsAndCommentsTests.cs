using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;
using MindWheel.ViewModels.Settings;

namespace MindWheel.ViewModels.Tests;

internal sealed class FakeDesktop : IDesktopIntegration
{
    public List<string> Log { get; } = [];
    public void Apply(bool keepWorkingInBackground, bool startAtLogin, bool toasts) => Log.Add($"apply:{toasts}");
    public void NotificationRulesChanged(bool onlyInBackground) => Log.Add($"rules:{onlyInBackground}");
    public void ExpectTestNotification() => Log.Add("test");
}

/// <summary>Settings → Notifications (<c>notifications.rules</c>), the toast gate, and "Comments (n)" in a session's header.</summary>
public sealed class NotificationsAndCommentsTests
{
    // notifications.rules

    private const string Rules = """
        {"kinds":[
            {"id":"needsYou","title":"A session asks you something","detail":"It waits for your answer before it goes on.","on":true,"defaultOn":true},
            {"id":"prComments","title":"New comments on your pull request","detail":"Others commented.","on":true,"defaultOn":true},
            {"id":"sessionDone","title":"A session finished","detail":"It ended its turn without a question for you.","on":false,"defaultOn":false}],
         "onlyInBackground":true,"perSessionMinutes":10,"minuteChoices":[0,5,10,15,30,60],
         "quietHours":false,"quietFrom":"22:00","quietTo":"07:00","mutedScopes":["old"],
         "projects":[{"scope":"shop","title":"Shop"},{"scope":"app","title":"App"}],"available":true}
        """;

    /// <summary>An engine that keeps the rules and applies <c>set</c> the way the real one does (fields left out keep their value).</summary>
    private static TestWorld RulesWorld(out JsonObject state, out FakeDesktop desktop)
    {
        var w = new TestWorld();
        desktop = new FakeDesktop();
        w.Services.Desktop = desktop;
        var s = Wire.ParseObject(Rules)!;
        state = s;
        w.Rpc.Action("notifications.rules", p =>
        {
            if (p.Obj("set") is { } set)
            {
                foreach (var (key, value) in set)
                {
                    if (key == "kinds")
                    {
                        foreach (var (id, on) in value!.AsObject())
                            foreach (var k in s.Objects("kinds").Where(k => k.Str("id") == id)) k["on"] = on!.DeepClone();
                    }
                    else s[key] = value?.DeepClone();
                }
            }
            return s.Clone();
        }, "The rules for notifications.");
        return w;
    }

    private static JsonObject LastSet(TestWorld w) => w.Rpc.ActionsNamed("notifications.rules").Last().Obj("set")!;

    [Fact]
    public void RulesAreReadWithTheirDefaults()
    {
        var r = NotificationRules.Parse(Wire.ParseObject(Rules)!);
        Assert.True(r.IsKnown);
        Assert.Equal(["needsYou", "prComments", "sessionDone"], r.Kinds.Select(k => k.Id));
        Assert.False(r.Kinds[2].On);
        Assert.Equal(TimeSpan.FromHours(22), r.QuietFrom);
        Assert.Equal(TimeSpan.FromHours(7), r.QuietTo);
        Assert.Equal(["old"], r.MutedScopes);

        var empty = NotificationRules.Parse(new JsonObject());
        Assert.False(empty.IsKnown);
        Assert.True(empty.OnlyInBackground);
        Assert.Equal(10, empty.PerSessionMinutes);
        Assert.Equal(NotificationRules.StandardMinutes, empty.MinuteChoices);
    }

    [Theory]
    [InlineData("22:00", 22, 0)]
    [InlineData("7:05", 7, 5)]
    [InlineData(" 23:59 ", 23, 59)]
    public void ClockTimesAreRead(string text, int h, int m) => Assert.Equal(new TimeSpan(h, m, 0), NotificationRules.Clock(text));

    [Theory]
    [InlineData("24:00")]
    [InlineData("12:60")]
    [InlineData("noon")]
    [InlineData("-1:00")]
    [InlineData("")]
    public void OtherTextIsNoTime(string text) => Assert.Null(NotificationRules.Clock(text));

    [Fact]
    public void TimesAreWrittenAsTheEngineTakesThem()
    {
        Assert.Equal("07:00", NotificationRules.Clock(TimeSpan.FromHours(7)));
        Assert.Equal("23:30", NotificationRules.Clock(new TimeSpan(23, 30, 0)));
    }

    [Fact]
    public void TheLimitPickerNamesItsChoicesAndKeepsAnUnusualOne()
    {
        Assert.Equal("No limit", NotificationRules.MinutesTitle(0));
        Assert.Equal("Every 5 minutes", NotificationRules.MinutesTitle(5));
        Assert.Equal("Every hour", NotificationRules.MinutesTitle(60));
        Assert.Equal([0, 5, 7, 10], NotificationRules.ChoicesIncluding([0, 5, 10], 7));
        Assert.Equal([0, 5, 10], NotificationRules.ChoicesIncluding([0, 5, 10], 5));
    }

    [Fact]
    public async Task TheSectionShowsKindsLimitQuietHoursAndProjects()
    {
        var w = RulesWorld(out _, out var desktop);
        var vm = new NotificationSettingsViewModel(w.Services);
        await vm.LoadAsync();

        Assert.True(vm.IsAvailable);
        Assert.False(vm.CantNotify);
        Assert.Equal(["A session asks you something", "New comments on your pull request", "A session finished"], vm.Kinds.Select(k => k.Title));
        Assert.Equal([true, true, false], vm.Kinds.Select(k => k.IsOn));
        Assert.Equal("It waits for your answer before it goes on.", vm.Kinds[0].Detail);
        Assert.True(vm.OnlyInBackground);
        Assert.Equal("10", vm.PerSessionMinutes);
        Assert.Equal(["No limit", "Every 5 minutes", "Every 10 minutes", "Every 15 minutes", "Every 30 minutes", "Every hour"], vm.MinuteChoices.Select(c => c.Title));
        Assert.False(vm.QuietHours);
        Assert.Equal(["Shop", "App", "old"], vm.Projects.Select(p => p.Title));
        Assert.Equal([false, false, true], vm.Projects.Select(p => p.IsMuted));
        Assert.False(vm.HasNoProjects);
        // Loading changes nothing on the engine.
        Assert.All(w.Rpc.ActionsNamed("notifications.rules"), p => Assert.Null(p["set"]));
        Assert.Equal(["rules:True"], desktop.Log);
    }

    [Fact]
    public async Task EachChangeSendsOnlyThatField()
    {
        var w = RulesWorld(out var state, out var desktop);
        var vm = new NotificationSettingsViewModel(w.Services);
        await vm.LoadAsync();

        vm.Kinds[2].IsOn = true;
        Assert.True(LastSet(w).Obj("kinds")!.Bool("sessionDone"));
        Assert.Single(LastSet(w));
        Assert.True(state.Objects("kinds")[2].Bool("on"));

        vm.OnlyInBackground = false;
        Assert.False(LastSet(w).Bool("onlyInBackground"));
        Assert.Equal("rules:False", desktop.Log.Last());

        vm.PerSessionMinutes = "5";
        Assert.Equal(5, LastSet(w).Int("perSessionMinutes"));

        vm.QuietHours = true;
        Assert.True(LastSet(w).Bool("quietHours"));
        vm.QuietFrom = new TimeSpan(23, 30, 0);
        Assert.Equal("23:30", LastSet(w).Str("quietFrom"));
        vm.QuietTo = new TimeSpan(6, 45, 0);
        Assert.Equal("06:45", LastSet(w).Str("quietTo"));

        vm.Projects[0].IsMuted = true;
        Assert.Equal(["shop", "old"], LastSet(w)["mutedScopes"]!.AsArray().Select(n => n!.GetValue<string>()));
        vm.Projects[2].IsMuted = false;
        Assert.Equal(["shop"], LastSet(w)["mutedScopes"]!.AsArray().Select(n => n!.GetValue<string>()));

        // What the engine answers is what shows: nothing more is sent back.
        var sent = w.Rpc.ActionsNamed("notifications.rules").Count();
        await vm.LoadAsync();
        Assert.Equal(sent + 1, w.Rpc.ActionsNamed("notifications.rules").Count());
        Assert.True(vm.QuietHours);
        Assert.Equal(new TimeSpan(23, 30, 0), vm.QuietFrom);
        Assert.Equal("5", vm.PerSessionMinutes);
    }

    [Fact]
    public async Task AnEmptiedPickerKeepsItsValue()
    {
        var w = RulesWorld(out _, out _);
        var vm = new NotificationSettingsViewModel(w.Services);
        await vm.LoadAsync();
        var before = w.Rpc.ActionsNamed("notifications.rules").Count();
        vm.PerSessionMinutes = null!;
        Assert.Equal("10", vm.PerSessionMinutes);
        Assert.Equal(before, w.Rpc.ActionsNamed("notifications.rules").Count());
    }

    [Fact]
    public async Task ATestNotificationGoesPastTheRules()
    {
        var w = RulesWorld(out _, out var desktop);
        var vm = new NotificationSettingsViewModel(w.Services);
        await vm.LoadAsync();
        w.Rpc.Action("notifications.rules", Wire.ParseObject(Rules)!, "Sent a test notification.");
        await vm.SendTestCommand.ExecuteAsync(null);
        Assert.True(w.Rpc.ActionsNamed("notifications.rules").Last().Bool("test"));
        Assert.Equal("test", desktop.Log.Last());
        Assert.Equal("Sent a test notification.", w.Services.Notices.Text);
        Assert.Equal(NoticeKind.Success, w.Services.Notices.Kind);
    }

    [Fact]
    public async Task WithToastsOffTheTestSaysSoInsteadOfSending()
    {
        var w = RulesWorld(out _, out var desktop);
        var vm = new NotificationSettingsViewModel(w.Services, () => false);
        await vm.LoadAsync();
        var before = w.Rpc.ActionsNamed("notifications.rules").Count();
        await vm.SendTestCommand.ExecuteAsync(null);
        Assert.Equal(before, w.Rpc.ActionsNamed("notifications.rules").Count());
        Assert.DoesNotContain("test", desktop.Log);
        Assert.Equal(NoticeKind.Problem, w.Services.Notices.Kind);
        Assert.Contains("This PC", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AComputerThatCantNotifySaysSo()
    {
        var w = new TestWorld();
        var rules = Wire.ParseObject(Rules)!;
        rules["available"] = false;
        w.Rpc.Action("notifications.rules", rules, "Notifications aren't available here.");
        var vm = new NotificationSettingsViewModel(w.Services);
        await vm.LoadAsync();
        Assert.True(vm.IsAvailable);
        Assert.True(vm.CantNotify);
        await vm.SendTestCommand.ExecuteAsync(null);
        Assert.Equal(NoticeKind.Problem, w.Services.Notices.Kind);
        Assert.Equal("Notifications aren't available here.", w.Services.Notices.Text);
    }

    [Fact]
    public async Task AnEngineWithoutTheRulesHidesTheSection()
    {
        var failing = new TestWorld();
        failing.Rpc.FailingAction("notifications.rules", "No such action.");
        var a = new NotificationSettingsViewModel(failing.Services);
        await a.LoadAsync();
        Assert.False(a.IsAvailable);

        // Answers without kinds (as the fake engine does for any action): hidden too.
        var b = new NotificationSettingsViewModel(new TestWorld().Services);
        await b.LoadAsync();
        Assert.False(b.IsAvailable);
        Assert.Empty(b.Kinds);

        var settings = new SettingsViewModel(failing.Services);
        await settings.LoadAsync();
        Assert.False(settings.Notifications.IsAvailable);
    }

    [Fact]
    public async Task SettingsLoadsTheSection()
    {
        var w = RulesWorld(out _, out _);
        var settings = new SettingsViewModel(w.Services);
        await settings.LoadAsync();
        Assert.True(settings.Notifications.IsAvailable);
        Assert.Equal(3, settings.Notifications.Kinds.Count);
    }

    // The toast gate

    [Fact]
    public void ToastsWaitWhileTheWindowIsInFront()
    {
        var gate = new ToastGate();
        Assert.True(gate.Allows());
        gate.WindowInFront = true;
        Assert.False(gate.Allows());
        gate.OnlyInBackground = false;
        Assert.True(gate.Allows());
        gate.ToastsOn = false;
        Assert.False(gate.Allows());
    }

    [Fact]
    public void ATestShowsOnceEvenInFrontButNeverWithToastsOff()
    {
        var now = DateTimeOffset.Parse("2026-12-17T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var gate = new ToastGate(() => now) { WindowInFront = true };
        gate.ExpectTest();
        Assert.True(gate.Allows());
        Assert.False(gate.Allows());

        gate.ExpectTest();
        now += ToastGate.TestWindow + TimeSpan.FromSeconds(1);
        Assert.False(gate.Allows());

        gate.ExpectTest();
        gate.ToastsOn = false;
        Assert.False(gate.Allows());
    }

    // "Comments (n)" in the session header

    private const string PrUrl = "https://dev.azure.com/acme/shop/_git/web/pullrequest/4211";

    private static JsonObject SessionGet(string extra, string space = "build", string role = "solo") => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Apple Pay","space":"{{space}}","role":"{{role}}","state":"idle","busy":false{{extra}}},"count":0,"items":[]}
        """)!;

    private static JsonObject PrList(int openThreads, bool draft = false, string url = PrUrl) => Wire.ParseObject($$"""
        {"prs":[
            {"id":4100,"title":"Other","url":"https://dev.azure.com/acme/shop/_git/web/pullrequest/4100","open_threads":5,"blockers":[]},
            {"id":4211,"title":"Apple Pay in checkout","url":"{{url}}","draft":{{(draft ? "true" : "false")}},"open_threads":{{openThreads}},"threads_total":3,
             "others_comments":[{"author":"Dana","date":"2026-12-17T09:00:00Z","thread":11}],"blockers":[]}]}
        """)!;

    private static readonly JsonObject PrGet = Wire.ParseObject("""
        {"id":4211,"title":"Apple Pay in checkout","url":"https://dev.azure.com/acme/shop/_git/web/pullrequest/4211","open_threads":2,"threads":[
            {"id":11,"status":"active","file":"/src/Checkout.kt","line":42,"comments":[{"id":"1","author":"Dana","content":"Use the coral accent.","date":"2026-12-17T09:00:00Z"}]},
            {"id":12,"status":"pending","file":"","comments":[{"id":"2","author":"Lee","content":"Tests?","date":"2026-12-16T10:00:00Z"}]},
            {"id":13,"status":"fixed","file":"/src/Pay.kt","line":7,"comments":[{"id":"3","author":"Dana","content":"Typo.","date":"2026-12-15T10:00:00Z"}]}]}
        """)!;

    private static async Task<(TestWorld World, ChatViewModel Chat)> CommentsWorld(int openThreads = 2, bool draft = false, string extra = $$""","prURL":"{{PrUrl}}" """)
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", SessionGet(extra));
        w.Rpc.Action("prs.list", PrList(openThreads, draft));
        w.Rpc.Action("pr.get", PrGet);
        var chat = new ChatViewModel(w.Services, "s1", space: "build");
        await chat.LoadAsync();
        return (w, chat);
    }

    [Fact]
    public void OthersCommentsAndThreadPlacesAreRead()
    {
        var pr = PullRequest.Parse(PrList(2).Objects("prs")[1]);
        var mark = Assert.Single(pr.OthersComments);
        Assert.Equal(("Dana", 11), (mark.Author, mark.Thread));
        Assert.Empty(PullRequest.Parse(PrList(2).Objects("prs")[0]).OthersComments);

        var full = PullRequest.Parse(PrGet);
        Assert.Equal(["Checkout.kt:42", "General comment", "Pay.kt:7"], full.Threads.Select(t => t.Place));
        Assert.Equal([true, true, false], full.Threads.Select(t => t.IsOpen));
        Assert.Equal("Resolved", full.Threads[2].StatusTitle);
        Assert.Equal(["withMe", "simpleOnly", "all"], PrCommentsMode.Modes.Select(m => m.Id));
    }

    [Fact]
    public async Task TheHeaderShowsCommentsWhileThePullRequestHasOpenThreadsDraftsIncluded()
    {
        var (w, chat) = await CommentsWorld(openThreads: 2, draft: true);
        Assert.True(chat.HasComments);
        Assert.Equal("Comments (2)", chat.Comments!.ButtonTitle);
        Assert.Contains("!4211", chat.Comments.ButtonTooltip);
        Assert.False(chat.ShowsComments);
        Assert.Empty(w.Rpc.ActionsNamed("pr.get"));
    }

    [Fact]
    public async Task NoOpenThreadsNoButton()
    {
        var (_, chat) = await CommentsWorld(openThreads: 0);
        Assert.NotNull(chat.Comments);
        Assert.False(chat.HasComments);
    }

    [Fact]
    public async Task OnlyABuildSessionsOwnPullRequestCounts()
    {
        // A helper under a lead, a Plan session, or a session without a pull request: no button and no prs.list.
        var link = $$""","prURL":"{{PrUrl}}" """;
        foreach (var (extra, space, role) in new[] { (link, "build", "member"), (link, "plan", "solo"), ("", "build", "solo") })
        {
            var w = new TestWorld();
            w.Rpc.On("session.get", SessionGet(extra, space, role));
            w.Rpc.Action("prs.list", PrList(2));
            var chat = new ChatViewModel(w.Services, "s1", space: "build");
            await chat.LoadAsync();
            Assert.Null(chat.Comments);
            Assert.False(chat.HasComments);
            Assert.Empty(w.Rpc.ActionsNamed("prs.list"));
        }

        // A review session's link is someone else's pull request: not in the user's list.
        var (_, review) = await CommentsWorld(extra: ""","prURL":"https://dev.azure.com/acme/shop/_git/web/pullrequest/999" """);
        Assert.False(review.HasComments);
    }

    [Fact]
    public async Task ThePullRequestIsAlsoFoundFromWhereItsCodeLanded()
    {
        var (_, chat) = await CommentsWorld(extra: ""","landing":{"state":"inPR","title":"In !4211","detail":"","main":"main","inMain":false,"pr":{"number":4211}}""");
        Assert.True(chat.HasComments);
        Assert.Equal(4211, chat.Comments!.Pr!.Id);
    }

    [Fact]
    public async Task AClickShowsTheCommentsAboveTheConversation()
    {
        var (w, chat) = await CommentsWorld();
        var c = chat.Comments!;
        await c.ToggleCommand.ExecuteAsync(null);
        Assert.True(chat.ShowsComments);
        Assert.Equal(4211, Assert.Single(w.Rpc.ActionsNamed("pr.get")).Int("id"));
        Assert.Equal("Comments on !4211", c.Heading);
        Assert.Equal("Apple Pay in checkout", c.PrTitle);
        Assert.Equal([11, 12], c.OpenThreads.Select(t => t.Id));
        Assert.Equal("2 open", c.OpenLine);
        Assert.True(c.HasResolved);
        Assert.Equal("Resolved · 1", c.ResolvedTitle);
        Assert.False(c.ShowsResolvedList);
        c.ToggleResolvedCommand.Execute(null);
        Assert.True(c.ShowsResolvedList);

        await c.ToggleCommand.ExecuteAsync(null);
        Assert.False(chat.ShowsComments);
        await c.ShowCommand.ExecuteAsync(null);
        Assert.True(chat.ShowsComments);
        c.CloseCommand.Execute(null);
        Assert.False(chat.ShowsComments);
    }

    [Fact]
    public async Task TheArrowHandsTheCommentsToClaude()
    {
        var (w, chat) = await CommentsWorld();
        w.Rpc.Action("pr.comments.handle", new JsonObject(), "A session is working through the comments.");
        await chat.Comments!.ShowCommand.ExecuteAsync(null);
        await chat.Comments.HandleCommand.ExecuteAsync("simpleOnly");
        var p = Assert.Single(w.Rpc.ActionsNamed("pr.comments.handle"));
        Assert.Equal((4211, "simpleOnly"), (p.Int("id"), p.Str("mode")));
        Assert.False(chat.ShowsComments);
        Assert.Equal("A session is working through the comments.", w.Services.Notices.Text);

        await chat.Comments.HandleCommand.ExecuteAsync("everything");
        Assert.Single(w.Rpc.ActionsNamed("pr.comments.handle"));
    }

    [Fact]
    public async Task RepliesAndResolvingGoToTheThreadAndCountAgain()
    {
        var (w, chat) = await CommentsWorld();
        var c = chat.Comments!;
        await c.ShowCommand.ExecuteAsync(null);
        w.Dialogs.PromptAnswer = "  Done, thanks.  ";
        await c.ReplyCommand.ExecuteAsync(c.OpenThreads[0]);
        var reply = Assert.Single(w.Rpc.ActionsNamed("pr.reply"));
        Assert.Equal((4211, 11, "Done, thanks."), (reply.Int("id"), reply.Int("thread"), reply.Str("text")));

        w.Rpc.Action("prs.list", PrList(1));
        await c.ResolveCommand.ExecuteAsync(c.OpenThreads[1]);
        var status = w.Rpc.ActionsNamed("pr.thread").Last();
        Assert.Equal((12, "fixed"), (status.Int("thread"), status.Str("status")));
        Assert.Equal("Comments (1)", c.ButtonTitle);

        await c.ReopenCommand.ExecuteAsync(c.ResolvedThreads[0]);
        Assert.Equal("active", w.Rpc.ActionsNamed("pr.thread").Last().Str("status"));

        w.Rpc.Action("prs.list", PrList(0));
        await c.WontFixCommand.ExecuteAsync(c.OpenThreads[0]);
        Assert.Equal("wontFix", w.Rpc.ActionsNamed("pr.thread").Last().Str("status"));
        Assert.False(chat.HasComments);
    }

    [Fact]
    public async Task AnEmptyReplyIsNotSent()
    {
        var (w, chat) = await CommentsWorld();
        await chat.Comments!.ShowCommand.ExecuteAsync(null);
        w.Dialogs.PromptAnswer = "   ";
        await chat.Comments.ReplyCommand.ExecuteAsync(chat.Comments.OpenThreads[0]);
        Assert.Empty(w.Rpc.ActionsNamed("pr.reply"));
    }

    [Fact]
    public async Task OpenInBrowserOpensThePullRequest()
    {
        var (w, chat) = await CommentsWorld();
        Assert.True(chat.Comments!.HasUrl);
        chat.Comments.OpenInBrowserCommand.Execute(null);
        Assert.Equal(["url:" + PrUrl], w.Navigator.Log);
    }
}
