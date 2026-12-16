using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>A session's suggestions: a note goes with Add, Dismiss All dismisses every one, a refusal can be dismissed.</summary>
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

        vm.SuggestionNotes.Set("a/inbox/one", "  Only on Android  ");
        await vm.AddSuggestionCommand.ExecuteAsync(vm.Suggestions[0]);
        var add = Assert.Single(w.Rpc.CallsTo("inbox.approve"));
        Assert.Equal("Only on Android", add.Str("note"));
        Assert.Single(vm.Suggestions);

        await vm.DismissAllSuggestionsCommand.ExecuteAsync(null);
        var reject = Assert.Single(w.Rpc.CallsTo("inbox.reject"));
        Assert.Equal("a/inbox/two", reject["ids"]!.AsArray().Single()!.GetValue<string>());
        Assert.Empty(vm.Suggestions);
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
