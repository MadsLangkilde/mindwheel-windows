using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.ViewModels.Sessions;

namespace MindWheel.ViewModels.Tests;

/// <summary>A session's <c>progress</c>: the quiet line under the chat's header and its list of steps.</summary>
public sealed class SessionProgressTests
{
    private static readonly string[] Six = ["Read the task", "Plan the change", "Write the code", "Write the tests", "Run the tests", "Open a pull request"];

    private static SessionProgress Progress(int current, string now = "Reading Login.kt", string? next = "Add the button", bool done = false) =>
        new(Six, current, now, next, done);

    private static Func<JsonObject, JsonObject> Get(bool busy, string progress, string role = "solo") => p => Wire.ParseObject($$"""
        {"session":{"id":"s1","title":"Login","space":"build","role":"{{role}}","state":"{{(busy ? "working" : "idle")}}","busy":{{(busy ? "true" : "false")}}{{progress}}},
         "count":2,"items":{{((p.Int("since") ?? 0) >= 2 ? "[]" : """[{"role":"user","text":"Add a login button"},{"role":"assistant","text":"On it."}]""")}}}
        """)!;

    private const string OnStepTwo = ""","progress":{"steps":["Read the task","Plan the change","Write the code"],"current":1,"now":"Reading Login.kt","next":"Write the code","done":false}""";

    [Fact]
    public void HeadlineSaysTheStepAndDoneSaysHowMany()
    {
        Assert.Equal("Step 2 of 6 · Plan the change", SessionProgressViewModel.HeadlineOf(Progress(1)));
        Assert.Equal("Step 6 of 6 · Open a pull request", SessionProgressViewModel.HeadlineOf(Progress(5)));
        Assert.Equal("Done · 6 steps", SessionProgressViewModel.HeadlineOf(Progress(5, done: true)));
    }

    [Fact]
    public void DetailSaysNowWhileWorkingLastWhileNotAndNothingWhenDone()
    {
        Assert.Equal("Now: Reading Login.kt · Next: Add the button", SessionProgressViewModel.DetailOf(Progress(1), working: true));
        Assert.Equal("Last: Reading Login.kt · Next: Add the button", SessionProgressViewModel.DetailOf(Progress(1), working: false));
        Assert.Equal("Now: Reading Login.kt", SessionProgressViewModel.DetailOf(Progress(1, next: null), working: true));
        Assert.Equal("Next: Add the button", SessionProgressViewModel.DetailOf(Progress(1, now: ""), working: true));
        Assert.Equal("", SessionProgressViewModel.DetailOf(Progress(1, done: true), working: true));
    }

    [Fact]
    public void StepsBeforeAreDoneTheCurrentOneIsWideAndLaterOnesGrey()
    {
        var vm = new SessionProgressViewModel();
        vm.Update(Progress(2), working: true);
        Assert.True(vm.IsShown);
        Assert.Equal(Six, vm.Steps.Select(s => s.Title));
        Assert.Equal([ProgressStepState.Done, ProgressStepState.Done, ProgressStepState.Current, ProgressStepState.Later, ProgressStepState.Later, ProgressStepState.Later],
            vm.Steps.Select(s => s.State));
        Assert.Equal([6.0, 6, 14, 6, 6, 6], vm.Steps.Select(s => s.DotWidth));
        Assert.Equal([true, true, true, false, false, false], vm.Steps.Select(s => s.IsAccent));
        Assert.True(vm.Steps[0].DotOpacity < vm.Steps[2].DotOpacity);
        Assert.Equal(vm.Steps[0].Glyph, vm.Steps[1].Glyph);
        Assert.Equal(3, vm.Steps.Select(s => s.Glyph).Distinct().Count());

        vm.Update(Progress(5, done: true), working: false);
        Assert.All(vm.Steps, s => Assert.Equal(ProgressStepState.Done, s.State));
        Assert.All(vm.Steps, s => Assert.Equal(6, s.DotWidth));
        Assert.Equal("Done · 6 steps", vm.Headline);
        Assert.False(vm.HasDetail);
    }

    [Fact]
    public void ItChangesInPlace()
    {
        var vm = new SessionProgressViewModel();
        vm.Update(Progress(1), working: true);
        var first = vm.Steps.ToList();
        var resets = 0;
        vm.Steps.CollectionChanged += (_, _) => resets++;
        var changed = new List<string?>();
        first[2].PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        vm.Update(Progress(2, now: "Writing LoginButton.kt"), working: true);
        Assert.Equal(0, resets);
        Assert.Equal(first, vm.Steps);
        Assert.Contains(nameof(ProgressStepViewModel.DotWidth), changed);
        Assert.Equal("Step 3 of 6 · Write the code", vm.Headline);
        Assert.Equal("Now: Writing LoginButton.kt · Next: Add the button", vm.Detail);

        vm.Update(new SessionProgress([.. Six, "Answer the review"], 2, "x", null, false), working: true);
        Assert.Equal(1, resets);
        Assert.Equal(first, vm.Steps.Take(6));
        Assert.Equal("Answer the review", vm.Steps[6].Title);
    }

    [Fact]
    public void AClickShowsEveryStepAndAnotherHidesThem()
    {
        var vm = new SessionProgressViewModel();
        vm.Update(Progress(1), working: true);
        Assert.False(vm.IsExpanded);
        Assert.Equal("Show every step", vm.ToggleTip);
        vm.ToggleCommand.Execute(null);
        Assert.True(vm.IsExpanded);
        Assert.Equal("Hide the steps", vm.ToggleTip);
        vm.ToggleCommand.Execute(null);
        Assert.False(vm.IsExpanded);
        vm.ToggleCommand.Execute(null);

        vm.Update(null, working: false);
        Assert.False(vm.IsShown);
        Assert.False(vm.IsExpanded);
        Assert.Empty(vm.Steps);
    }

    [Fact]
    public async Task TheChatShowsItsSessionsProgressAndFollowsBusy()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Get(busy: true, OnStepTwo));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        Assert.True(vm.Progress.IsShown);
        Assert.Equal("Step 2 of 3 · Plan the change", vm.Progress.Headline);
        Assert.Equal("Now: Reading Login.kt · Next: Write the code", vm.Progress.Detail);
        Assert.Equal(2, vm.Items.Count);

        w.Rpc.On("session.get", Get(busy: false, OnStepTwo));
        w.Event("session.changed", Wire.Of(("id", "s1"), ("busy", false), ("state", "idle")));
        Assert.Equal("Last: Reading Login.kt · Next: Write the code", vm.Progress.Detail);
        Assert.Equal(2, vm.Items.Count);

        w.Rpc.On("session.get", Get(busy: false, ""));
        w.Event("session.changed", Wire.Of(("id", "s1")));
        Assert.False(vm.Progress.IsShown);
    }

    [Fact]
    public async Task TheOverviewSessionShowsNone()
    {
        var w = new TestWorld();
        w.Rpc.On("session.get", Get(busy: true, OnStepTwo, role: "overseer"));
        var vm = new ChatViewModel(w.Services, "s1", space: "build");
        await vm.LoadAsync();
        Assert.NotNull(vm.Session?.Progress);
        Assert.False(vm.Progress.IsShown);
    }
}
