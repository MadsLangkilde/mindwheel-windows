using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Build;
using MindWheel.ViewModels.Infrastructure;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>Reviewing a factory's open pull request on its board card, and options to look at wherever a question waits.</summary>
public sealed class FactoryReviewTests
{
    private const string Board = """
        {"factory":{"id":"f1","name":"Shop","status":"running"},"summary":"Running.",
         "lanes":[{"id":"needsYou","title":"Needs you","count":2,"cards":[
           {"workItem":21,"title":"Checkout button","kind":"task","lane":"needsYou","session":"s21",
            "waits":{"kind":"review","text":"Pull request !7 waits for your review.","options":[],
                     "pr":{"number":7,"url":"https://example.invalid/pr/7","title":"Bigger checkout button"}}},
           {"workItem":22,"title":"Colours","kind":"task","lane":"needsYou","session":"s22",
            "waits":{"kind":"session","text":"Which look? See a.png and b.png.","options":["A","B"],"previews":{"id":"p1","titles":["A","B"]}}}],
          "empty":"Nothing"}]}
        """;

    private static async Task<(TestWorld World, FactoriesViewModel Page)> Open(bool feature = true)
    {
        var w = new TestWorld("shop");
        w.Services.Hello = new HelloInfo("MindWheel", 1, "Claude", "shop", [new Scope("shop", "Shop", "shop", "Shop", true)], [], true, [])
        { Features = feature ? [FactoryReview.Feature] : [] };
        w.Rpc.Action("factories.status", Wire.ParseObject("""{"factories":[{"id":"f1","name":"Shop","status":"running","scopes":["shop"],"tasks":[],"questions":[]}]}""")!);
        w.Rpc.On("sessions.list", new JsonObject { ["sessions"] = new JsonArray() });
        w.Rpc.Action("factory.board", Wire.ParseObject(Board)!);
        var vm = new FactoriesViewModel(w.Services);
        await vm.LoadAsync();
        await vm.OpenBoardCommand.ExecuteAsync(vm.Factories[0]);
        return (w, vm);
    }

    private static BoardCardViewModel Card(FactoriesViewModel vm, int item) => vm.Lanes.SelectMany(l => l.Cards).Single(c => c.Card.WorkItem == item);

    [Fact]
    public async Task ApprovingSaysSoAtOnceThenTheAnswerAndReloadsTheBoard()
    {
        var (w, vm) = await Open();
        var card = Card(vm, 21);
        Assert.True(card.ShowsReview);
        Assert.Equal("Pull request !7 waits for your review.", card.WaitText);
        Assert.Equal("Bigger checkout button", card.PrTitle);
        Assert.False(Card(vm, 22).ShowsReview);

        string? atOnce = null;
        bool? busy = null;
        w.Rpc.Action(FactoryReview.Action, _ =>
        {
            atOnce = w.Services.Notices.Text;
            busy = card.CanAnswer;
            return new JsonObject();
        }, "Approved !7; it completes as soon as its checks pass.");
        await card.ApproveCommand.ExecuteAsync(null);

        Assert.Equal("Approving #21…", atOnce);
        Assert.False(busy);
        Assert.True(card.CanAnswer);
        var call = w.Rpc.ActionsNamed(FactoryReview.Action).Single();
        Assert.Equal(("f1", 21, "approve"), (call.Str("factory"), call.Int("work_item"), call.Str("decision")));
        Assert.False(call.ContainsKey("note"));
        Assert.Equal(("Approved !7; it completes as soon as its checks pass.", NoticeKind.Success), (w.Services.Notices.Text, w.Services.Notices.Kind));
        Assert.Equal(2, w.Rpc.ActionsNamed("factory.board").Count());
    }

    [Fact]
    public async Task AskingForChangesTakesALineOfTextAndSendsIt()
    {
        var (w, vm) = await Open();
        var card = Card(vm, 21);
        card.ToggleChangesCommand.Execute(null);
        Assert.True(card.AsksChanges);
        Assert.False(card.CanSendChanges);
        await card.SendChangesCommand.ExecuteAsync(null);
        Assert.Empty(w.Rpc.ActionsNamed(FactoryReview.Action));

        card.Note = "Make the label shorter";
        Assert.True(card.CanSendChanges);
        await card.SendChangesCommand.ExecuteAsync(null);
        var call = w.Rpc.ActionsNamed(FactoryReview.Action).Single();
        Assert.Equal(("changes", "Make the label shorter"), (call.Str("decision"), call.Str("note")));
        Assert.Equal("", card.Note);
        Assert.False(card.AsksChanges);
    }

    [Fact]
    public async Task ReviewWithClaudeOpensItsSessionAndOpenGoesToThePullRequest()
    {
        var (w, vm) = await Open();
        var card = Card(vm, 21);
        w.Rpc.Action(FactoryReview.Action, Wire.Of(("session", "r7")), "Started reviewing pull request 7.");
        await card.ClaudeCommand.ExecuteAsync(null);
        Assert.Equal("claude", w.Rpc.ActionsNamed(FactoryReview.Action).Single().Str("decision"));
        Assert.Contains("session:r7", w.Navigator.Log);

        card.OpenPrCommand.Execute(null);
        Assert.Equal("url:https://example.invalid/pr/7", w.Navigator.Log.Last());
        Assert.True(card.CanOpenPr);

        await card.OthersCommand.ExecuteAsync(null);
        Assert.Equal("others", w.Rpc.ActionsNamed(FactoryReview.Action).Last().Str("decision"));
    }

    [Fact]
    public async Task AFailedReviewIsAProblemAndTheBoardStays()
    {
        var (w, vm) = await Open();
        w.Rpc.FailingAction(FactoryReview.Action, "#21 has no open pull request.");
        await Card(vm, 21).ApproveCommand.ExecuteAsync(null);
        Assert.Equal(("#21 has no open pull request.", NoticeKind.Problem), (w.Services.Notices.Text, w.Services.Notices.Kind));
        Assert.Single(w.Rpc.ActionsNamed("factory.board"));
    }

    [Fact]
    public async Task AnEngineWithoutReviewsShowsNoReviewButtons()
    {
        var (_, vm) = await Open(feature: false);
        Assert.False(Card(vm, 21).ShowsReview);
        Assert.Null(Card(vm, 21).PrTitle);
    }

    [Fact]
    public async Task ASessionWaitWithPreviewsOffersThemOnTheCard()
    {
        var (w, vm) = await Open();
        var card = Card(vm, 22);
        Assert.True(card.HasPreviews);
        Assert.Equal("Review options (2)", card.PreviewsTitle);
        Assert.False(Card(vm, 21).HasPreviews);
        card.OpenPreviewsCommand.Execute(null);
        Assert.Equal("preview:p1/index.html", w.Navigator.Log.Last());
    }

    [Fact]
    public async Task AWaitingSessionsCardOffersItsPreviewsWithoutAPreviewsBlock()
    {
        var w = new TestWorld("shop");
        var session = SessionInfo.Parse(Wire.ParseObject("""{"id":"s5","title":"Landing page","space":"build","state":"waiting","needsYou":true}""")!);
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"s5","title":"Landing page","space":"build","state":"waiting","needsYou":true},"count":1,
             "items":[{"role":"assistant","text":"Which hero? [Wide](/tmp/wide.png) or [Tall](/tmp/tall.png)","previews":{"id":"p9","titles":["Wide","Tall"]}}]}
            """)!);
        var card = new NeedsYouCardViewModel(w.Services, session, () => Task.CompletedTask);
        Assert.False(card.HasPreviews);
        await card.LoadAsync();
        Assert.True(card.HasPreviews);
        Assert.Equal("Review options (2)", card.PreviewsTitle);
        card.OpenPreviewsCommand.Execute(null);
        Assert.Equal("preview:p9/index.html", w.Navigator.Log.Last());
    }
}
