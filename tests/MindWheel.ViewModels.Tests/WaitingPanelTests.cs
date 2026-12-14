using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Layout;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>"Waiting on you" inside the overview session and leads: its docks, sizes and what it lists.</summary>
public sealed class WaitingPanelTests
{
    private const string Reply = "Which database?\n\n```choices\n- Postgres (Recommended)\n- SQLite\n```";

    private static string SessionGet(string id, string role) => $$"""
        {"session":{"id":"{{id}}","title":"Overview","space":"build","role":"{{role}}","state":"idle","busy":false,"asking":0},"count":1,
         "items":[{"role":"assistant","text":{{System.Text.Json.JsonSerializer.Serialize(Reply)}}}]}
        """;

    private const string Sessions = """
        {"sessions":[{"id":"o","title":"Overview","space":"build","role":"overseer","state":"idle","updated":9},
                     {"id":"l","title":"Lead","space":"build","role":"lead","state":"working","updated":8},
                     {"id":"a","title":"Under the lead","space":"build","role":"solo","lead":"l","state":"waiting","needsYou":true,"updated":3},
                     {"id":"b","title":"On its own","space":"build","role":"solo","state":"waiting","needsYou":true,"updated":5},
                     {"id":"c","title":"Quiet","space":"build","role":"solo","lead":"l","state":"idle","updated":4},
                     {"id":"p","title":"A plan","space":"plan","role":"solo","state":"waiting","needsYou":true,"updated":2},
                     {"id":"m","title":"Merged","space":"build","role":"solo","state":"idle","prOutcome":{"number":7,"state":"merged","asks":true,"text":"PR 7 merged."},"updated":1}]}
        """;

    private static TestWorld World(string host, string role)
    {
        var w = new TestWorld();
        w.Rpc.On("sessions.list", Wire.ParseObject(Sessions)!);
        w.Rpc.On("session.get", Wire.ParseObject(SessionGet(host, role))!);
        w.Rpc.Action("factories.status", Wire.ParseObject("""{"factories":[{"id":"f1","name":"Bugs","status":"running","questions":[{"id":"q","text":"?","options":[]},{"id":"q2","text":"?","options":[]}]}]}""")!);
        return w;
    }

    [Theory]
    [InlineData(950, 100, PanelDock.Trailing)]
    [InlineData(100, 100, PanelDock.Top)]
    [InlineData(100, 700, PanelDock.Bottom)]
    [InlineData(760, 700, PanelDock.Trailing)]
    [InlineData(740, 100, PanelDock.Top)]
    public void ADropPicksTheRightQuarterElseTheHalf(double x, double y, PanelDock dock) =>
        Assert.Equal(dock, PanelDocks.Drop(x, y, 1000, 800));

    [Fact]
    public void SavedPlacesReadBackAndOldOnesFallBackToTheBottom()
    {
        foreach (var d in Enum.GetValues<PanelDock>()) Assert.Equal(d, PanelDocks.Parse(PanelDocks.Name(d)));
        Assert.Equal(PanelDock.Bottom, PanelDocks.Parse("bottomLeading"));
        Assert.Equal(PanelDock.Bottom, PanelDocks.Parse("bottomTrailing"));
        Assert.Equal(PanelDock.Bottom, PanelDocks.Parse(null));
        Assert.Equal(PanelDock.Bottom, PanelDocks.Standard);
        Assert.Equal(["Top", "Bottom, Above the Input", "Right Side"], Enum.GetValues<PanelDock>().Select(PanelDocks.Title));
        Assert.True(PanelDocks.IsWide(PanelDock.Top));
        Assert.False(PanelDocks.IsWide(PanelDock.Trailing));
    }

    [Fact]
    public void SizesKeepTheirLeastAndLeaveTheConversationItsRoom()
    {
        Assert.Equal(150, SplitSize.Clamp(150, 1000, 100, 240));
        Assert.Equal(100, SplitSize.Clamp(40, 1000, 100, 240));
        Assert.Equal(760, SplitSize.Clamp(900, 1000, 100, 240));
        Assert.Equal(100, SplitSize.Clamp(300, 300, 100, 240));
        Assert.Equal(280, DockedPanelMath.Height(DockedPanelMath.StandardHeight, 800));
        Assert.Equal(160, DockedPanelMath.Height(280, 400));
        Assert.Equal(400, DockedPanelMath.Width(DockedPanelMath.StandardWidth, 1200));
        Assert.Equal(360, DockedPanelMath.Width(400, 700));
        Assert.Equal(260, DockedPanelMath.Width(100, 1200));
    }

    [Fact]
    public void TheRightSideFallsBackToTheBottomBelow600Wide()
    {
        Assert.Equal(PanelDock.Bottom, DockedPanelMath.Shown(PanelDock.Trailing, 599));
        Assert.Equal(PanelDock.Trailing, DockedPanelMath.Shown(PanelDock.Trailing, 600));
        Assert.Equal(PanelDock.Top, DockedPanelMath.Shown(PanelDock.Top, 300));
    }

    [Fact]
    public void ItsPlaceRunsTheWholeWidthAtTopAndBottomAndTheWholeHeightAtTheSide()
    {
        var top = DockedPanelMath.Arrange(PanelDock.Top, 800, 600, 80, 200, 400);
        Assert.Equal(new ItemRect(0, 0, 800, 200), top.Panel);
        Assert.Equal(new ItemRect(0, 200, 800, 6), top.Handle);
        Assert.Equal(new ItemRect(0, 206, 800, 308), top.Transcript);
        Assert.Equal(new ItemRect(0, 520, 800, 80), top.Input);

        var bottom = DockedPanelMath.Arrange(PanelDock.Bottom, 800, 600, 80, 200, 400);
        Assert.Equal(new ItemRect(0, 0, 800, 308), bottom.Transcript);
        Assert.Equal(new ItemRect(0, 308, 800, 6), bottom.Handle);
        Assert.Equal(new ItemRect(0, 314, 800, 200), bottom.Panel);
        Assert.Equal(new ItemRect(0, 520, 800, 80), bottom.Input);

        var side = DockedPanelMath.Arrange(PanelDock.Trailing, 1000, 600, 80, 200, 400);
        Assert.Equal(new ItemRect(0, 0, 594, 514), side.Transcript);
        Assert.Equal(new ItemRect(0, 520, 594, 80), side.Input);
        Assert.Equal(new ItemRect(594, 0, 6, 600), side.Handle);
        Assert.Equal(new ItemRect(600, 0, 400, 600), side.Panel);

        var none = DockedPanelMath.Arrange(null, 800, 600, 80, 200, 400);
        Assert.Equal(new ItemRect(0, 0, 800, 514), none.Transcript);
        Assert.Equal(0, none.Panel.Height);
    }

    [Fact]
    public async Task TheOverviewListsEveryBuildSessionThatNeedsYouAndALeadItsOwn()
    {
        var w = World("o", "overseer");
        var all = await w.Services.Api.SessionsAsync(null);
        var overview = all.Single(s => s.Id == "o");
        var lead = all.Single(s => s.Id == "l");
        Assert.Equal(["b", "a"], WaitingPanelViewModel.WaitingFor(overview, all).Select(s => s.Id));
        Assert.Equal(["a"], WaitingPanelViewModel.WaitingFor(lead, all).Select(s => s.Id));
        Assert.True(WaitingPanelViewModel.Shows("overseer", "build"));
        Assert.True(WaitingPanelViewModel.Shows("lead", "build"));
        Assert.False(WaitingPanelViewModel.Shows("solo", "build"));
        Assert.False(WaitingPanelViewModel.Shows("overseer", "plan"));

        var panel = new WaitingPanelViewModel(w.Services, overview);
        await panel.LoadAsync();
        Assert.Equal("Waiting on you", panel.Heading);
        Assert.Equal(2, panel.Cards.Count);
        Assert.Equal("Bugs has 2 questions for you", panel.Factories.Single().Text);
        Assert.Equal("1 session in Plan needs you", panel.PlanText);
        Assert.Equal(5, panel.Total);
        Assert.Equal("1 done", panel.DoneText);
        Assert.True(panel.IsShown);
        panel.OpenPlanCommand.Execute(null);
        Assert.Equal("session:p", w.Navigator.Log.Last());

        var under = new WaitingPanelViewModel(w.Services, lead);
        await under.LoadAsync();
        Assert.Equal("Sessions under this lead wait on you", under.Heading);
        Assert.Equal("a", under.Cards.Single().Session.Id);
        Assert.Empty(under.Factories);
        Assert.Empty(under.Done);
        Assert.False(under.HasPlan);
    }

    [Fact]
    public async Task ItsPlaceAndSizesAreRememberedPerRole()
    {
        var w = World("o", "overseer");
        var all = await w.Services.Api.SessionsAsync(null);
        var overview = all.Single(s => s.Id == "o");
        var panel = new WaitingPanelViewModel(w.Services, overview);
        Assert.Equal(PanelDock.Bottom, panel.Dock);
        Assert.Equal(280, panel.Height);
        Assert.Equal(400, panel.Width);

        panel.Drop(950, 100, 1000, 800);
        panel.Height = 333;
        panel.Width = 444;
        Assert.Equal("trailing", w.Services.Layout.Get("layout.waitingPanel.overseer"));

        var again = new WaitingPanelViewModel(w.Services, overview);
        Assert.Equal(PanelDock.Trailing, again.Dock);
        Assert.Equal(333, again.Height);
        Assert.Equal(444, again.Width);

        var lead = new WaitingPanelViewModel(w.Services, all.Single(s => s.Id == "l"));
        Assert.Equal(PanelDock.Bottom, lead.Dock);
        Assert.Equal(280, lead.Height);

        again.MoveCommand.Execute("top");
        Assert.True(again.AtTop);
        again.MoveToDefaultCommand.Execute(null);
        Assert.Equal(PanelDock.Bottom, again.Dock);
        Assert.Equal("bottom", w.Services.Layout.Get("layout.waitingPanel.overseer"));

        w.Services.Layout.Set("layout.waitingPanel.lead", "bottomLeading");
        Assert.Equal(PanelDock.Bottom, new WaitingPanelViewModel(w.Services, all.Single(s => s.Id == "l")).Dock);
    }

    [Fact]
    public async Task ChoicesSitSideBySideAtTopAndBottomAndStackOnTheSide()
    {
        var w = World("o", "overseer");
        var panel = new WaitingPanelViewModel(w.Services, (await w.Services.Api.SessionsAsync(null)).Single(s => s.Id == "o"));
        await panel.LoadAsync();
        var card = panel.Cards.First();
        Assert.Equal(["Postgres", "SQLite"], card.Choices.Select(c => c.Label));
        Assert.True(card.ChoicesInRow);
        panel.ShownDock = DockedPanelMath.Shown(PanelDock.Trailing, 1200);
        Assert.True(card.ChoicesStacked);
        panel.ShownDock = DockedPanelMath.Shown(PanelDock.Trailing, 500);
        Assert.True(card.ChoicesInRow);
    }

    [Fact]
    public async Task TheOverviewSessionAndLeadsCarryThePanelOtherSessionsDoNot()
    {
        var w = World("o", "overseer");
        var chat = new ChatViewModel(w.Services, "o", "Overview", "build");
        await chat.LoadAsync();
        Assert.NotNull(chat.Waiting);
        await chat.Waiting!.LoadAsync();
        Assert.True(chat.ShowsWaiting);

        var solo = World("b", "solo");
        var other = new ChatViewModel(solo.Services, "b", "On its own", "build");
        await other.LoadAsync();
        Assert.Null(other.Waiting);
        Assert.False(other.ShowsWaiting);
    }

    [Fact]
    public void TheLayoutFileKeepsWhatWasSet()
    {
        var dir = Path.Combine(Path.GetTempPath(), "mindwheel-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(dir, "layout.json");
            var store = new FileLayoutStore(path);
            store.Set("layout.waitingPanel.lead", "top");
            store.SetNumber("layout.waitingPanel.lead.height", 312.5);
            var again = new FileLayoutStore(path);
            Assert.Equal("top", again.Get("layout.waitingPanel.lead"));
            Assert.Equal(312.5, again.Number("layout.waitingPanel.lead.height", 0));
            Assert.Equal(7, again.Number("missing", 7));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
