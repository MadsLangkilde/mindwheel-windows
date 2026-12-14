using MindWheel.Client.Json;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Tests;

/// <summary>A factory's open pull request waiting for the user's review, and options to look at on a waiting question.</summary>
public class FactoryReviewTests
{
    [Fact]
    public void AReviewWaitCarriesItsPullRequestAndASessionWaitItsPreviews()
    {
        var review = BoardCard.Parse(Wire.ParseObject("""
            {"workItem":21,"title":"Checkout button","kind":"task","lane":"needsYou",
             "waits":{"kind":"review","text":"Pull request !7 waits for your review.","options":["Approve and complete","Ask for changes"],
                      "pr":{"number":7,"url":"https://example.invalid/pr/7","title":"Bigger checkout button"}}}
            """)!);
        Assert.True(review.Waits!.IsReview);
        Assert.Equal(new CardPullRequest(7, "https://example.invalid/pr/7", "Bigger checkout button"), review.Waits.Pr);
        Assert.Null(review.Waits.Previews);

        var session = BoardCard.Parse(Wire.ParseObject("""
            {"workItem":22,"title":"Colours","kind":"task","lane":"needsYou",
             "waits":{"kind":"session","text":"Which look? See [a](a.png) and [b](b.png).","options":["A","B"],"previews":{"id":"p1","titles":["A","B"]}}}
            """)!);
        Assert.False(session.Waits!.IsReview);
        Assert.Null(session.Waits.Pr);
        Assert.Equal("p1", session.Waits.Previews!.Id);
        Assert.Equal("Review options (2)", session.Waits.Previews.ButtonTitle);
        Assert.Equal("Review options", new ChoicePreviews("p2", []).ButtonTitle);
        Assert.Null(ChoicePreviews.Parse(Wire.ParseObject("""{"titles":["A"]}""")));
    }

    [Fact]
    public void TheReviewSendsItsNoteOnlyWithChanges()
    {
        var changes = FactoryReview.Params("f1", 21, FactoryReview.Changes, "  Rename the button  ");
        Assert.Equal(("f1", 21, "changes", "Rename the button"), (changes.Str("factory"), changes.Int("work_item"), changes.Str("decision"), changes.Str("note")));
        Assert.False(FactoryReview.Params("f1", 21, FactoryReview.Approve, "ignored").ContainsKey("note"));
        Assert.Equal("Approving #21…", FactoryReview.Pending(FactoryReview.Approve, 21));
        Assert.Equal("Starting a review of #21…", FactoryReview.Pending(FactoryReview.Claude, 21));
    }

    [Fact]
    public void AnItemsPreviewsNeedNoPreviewsBlockInItsText()
    {
        var item = ChatItem.Parse(Wire.ParseObject("""{"role":"assistant","text":"Which one? [A](/tmp/a.html) or [B](/tmp/b.html)","previews":{"id":"p3","titles":["A","B"]}}""")!);
        Assert.Equal(new[] { "A", "B" }, item.Previews!.Titles);
    }
}
