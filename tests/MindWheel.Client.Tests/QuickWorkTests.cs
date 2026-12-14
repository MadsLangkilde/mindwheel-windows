using MindWheel.Client.Json;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Tests;

public class QuickWorkTests
{
    [Fact]
    public void EachNonEmptyLineIsATaskWithListMarksDropped()
    {
        Assert.Equal(["Fix the login timeout", "Add a logout button", "Dark mode", "Crash on start", "Ship it", "Tidy up"],
            QuickTitles.Parse("- Fix the login timeout\r\n\n  * Add a logout button\n• Dark mode\n1. Crash on start\n2) Ship it\n- [ ] Tidy up\n   \n"));
        Assert.Empty(QuickTitles.Parse("  \n\n"));
        Assert.Empty(QuickTitles.Parse(null));
        Assert.Equal(["2026 plan"], QuickTitles.Parse("2026 plan"));
    }

    [Fact]
    public void TheRequestSendsADescriptionOnlyForOneTaskAndStartOnlyWithAFactory()
    {
        var one = new QuickWorkRequest("android", ["Crash"], "bug") { Description = "  On start  ", Factory = "f1", Start = true }.ToParams();
        Assert.Equal(("android", "bug", "On start", "f1", true), (one.Str("scope"), one.Str("kind"), one.Str("description"), one.Str("factory"), one.Bool("start")));
        Assert.Equal(["Crash"], one.Strings("titles"));

        var two = new QuickWorkRequest("android", ["A", "B"]) { Description = "ignored", Start = true }.ToParams();
        Assert.Equal("pbi", two.Str("kind"));
        Assert.False(two.ContainsKey("description"));
        Assert.False(two.ContainsKey("factory"));
        Assert.False(two.ContainsKey("start"));
    }

    [Fact]
    public void TheResultSaysWhatHappened()
    {
        var r = QuickWorkResult.Parse(Wire.ParseObject("""
            {"created":[{"id":101,"title":"A"},{"title":"B"}],"failed":[{"title":"C","error":"No tracker."}],"queuedIn":"Bugs","started":true,
             "text":"Created 2 tasks (#101), queued in Bugs, and started it. Couldn't create “C”: No tracker."}
            """)!);
        Assert.Equal([101, null], r.Created.Select(c => c.Id));
        Assert.Equal(("C", "No tracker."), (r.Failed[0].Title, r.Failed[0].Error));
        Assert.Equal(("Bugs", true), (r.QueuedIn, r.Started));
        Assert.StartsWith("Created 2 tasks", r.Text);
        Assert.Equal("Created 1 task.", QuickWorkResult.Parse(Wire.ParseObject("""{"created":[{"id":7,"title":"A"}]}""")!).Text);
    }

    [Fact]
    public void QueueingSendsWorkItemsAsStrings()
    {
        var p = FactoryQueue.Params("f1", [12, 30], remove: true);
        Assert.Equal(["12", "30"], p.Strings("work_items"));
        Assert.True(p["work_items"]![0]!.GetValueKind() == System.Text.Json.JsonValueKind.String);
        Assert.Equal(("f1", true), (p.Str("factory"), p.Bool("remove")));
        Assert.False(FactoryQueue.Params("f1", [12]).ContainsKey("remove"));
    }

    [Fact]
    public void UpNextCardsSayWhetherTheUserQueuedThem()
    {
        var queued = BoardCard.Parse(Wire.ParseObject("""{"workItem":12,"title":"Crash","kind":"next","lane":"upNext","queued":true}""")!);
        var next = BoardCard.Parse(Wire.ParseObject("""{"workItem":13,"title":"Login","kind":"next","lane":"upNext"}""")!);
        var task = BoardCard.Parse(Wire.ParseObject("""{"workItem":14,"title":"Done","kind":"task","lane":"done","queued":true}""")!);
        Assert.Equal((true, false), (queued.IsQueued, queued.CanQueueFirst));
        Assert.Equal((false, true), (next.IsQueued, next.CanQueueFirst));
        Assert.Equal((false, false), (task.IsQueued, task.CanQueueFirst));
    }
}
