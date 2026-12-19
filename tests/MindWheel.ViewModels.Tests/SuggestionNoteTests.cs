using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>A session's suggestions: a note goes with Add, Dismiss All dismisses every one, the card's note opens only when asked, a refusal can be dismissed.</summary>
public sealed class SuggestionNoteTests
{
    private static JsonObject Get() => Wire.ParseObject("""
        {"session":{"id":"s1","title":"Review","space":"build","state":"blocked","busy":false,"denials":["Bash(gh pr comment 12)"]},"count":0,"items":[],
         "suggestions":[{"id":"a/inbox/one","section":"facts","title":"One","summary":"","reason":""},
                        {"id":"a/inbox/two","section":"facts","title":"Two","summary":"","reason":""}]}
        """)!;

    [Fact]
    public async Task ANoteGoesWithAddAndDismissAllTakesEveryOne()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Get()).On("inbox.approve", new JsonObject { ["done"] = true }).On("inbox.reject", new JsonObject { ["done"] = true });
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        Assert.Equal(2, vm.Suggestions.Count);

        var one = vm.Suggestions[0];
        one.StartNoteCommand.Execute(null);
        one.Note = "  Only on Android  ";
        Assert.Equal("Add with Note", one.AddTitle);
        await one.AddCommand.ExecuteAsync(null);
        var add = Assert.Single(w.Rpc.CallsTo("inbox.approve"));
        Assert.Equal("Only on Android", add.Str("note"));
        Assert.Single(vm.Suggestions);

        await vm.DismissAllSuggestionsCommand.ExecuteAsync(null);
        var reject = Assert.Single(w.Rpc.CallsTo("inbox.reject"));
        Assert.Equal("a/inbox/two", reject["ids"]!.AsArray().Single()!.GetValue<string>());
        Assert.Empty(vm.Suggestions);
    }

    /// <summary>The card: one line of detail with the rest in its tooltip; the note only after "Add with a Note…", gone with No Note.</summary>
    [Fact]
    public async Task ACardShowsOneLineAndOpensItsNoteOnlyWhenAsked()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Wire.ParseObject("""
            {"session":{"id":"s1","title":"Review","space":"build","state":"idle","busy":false},"count":0,"items":[],
             "suggestions":[{"id":"a/inbox/one","section":"decisions","title":"One","summary":"Keep the cache","reason":"It came up twice"},
                            {"id":"a/inbox/two","section":"","title":"Two","summary":"","reason":"Asked for"}]}
            """)!).On("inbox.approve", new JsonObject { ["done"] = true });
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        var one = vm.Suggestions[0];
        Assert.Equal("Decisions", one.SectionTitle);
        Assert.Equal("Keep the cache", one.Detail);
        Assert.Equal("Keep the cache\n\nIt came up twice", one.More);
        Assert.Equal("Asked for", vm.Suggestions[1].Detail);
        Assert.False(vm.Suggestions[1].HasSection);

        Assert.False(one.IsNoting);
        one.Note = "ignored while closed";
        Assert.Equal("Add", one.AddTitle);
        one.StartNoteCommand.Execute(null);
        Assert.True(one.IsNoting);
        Assert.Equal("Add with Note", one.AddTitle);
        one.NoNoteCommand.Execute(null);
        Assert.False(one.IsNoting);
        Assert.Equal("", one.Note);

        one.StartNoteCommand.Execute(null);
        one.Note = "Mind the phones";
        await vm.LoadAsync();
        Assert.Same(one, vm.Suggestions[0]);
        Assert.Equal("Mind the phones", one.Note);

        one.OpenCommand.Execute(null);
        Assert.Contains("entry:a/inbox/one", w.Navigator.Log);

        await vm.Suggestions[1].AddCommand.ExecuteAsync(null);
        Assert.True(string.IsNullOrEmpty(Assert.Single(w.Rpc.CallsTo("inbox.approve")).Str("note")));
        Assert.Equal(["a/inbox/one"], vm.Suggestions.Select(c => c.Id));
    }

    [Fact]
    public async Task ARefusalCanBeDismissed()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Get());
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        await vm.DismissDenialsCommand.ExecuteAsync(null);
        Assert.Contains(w.Rpc.ActionCalls, c => c.Name == "session.dismiss_denials" && c.Params.Str("id") == "s1");
    }
}
