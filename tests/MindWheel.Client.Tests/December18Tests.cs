using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Platform;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Structure;
using MindWheel.Client.Transport;
using MindWheel.Tests.Shared;

namespace MindWheel.Client.Tests;

/// <summary>The Mac's 2026-12-18 round on Windows: questions from plain lists, card states, what a needs-you item carries, updating MindWheel.</summary>
public sealed class December18Tests
{
    // MARK: A plain list it asks to pick from (KBCore's OpenQuestionTests)

    [Fact]
    public void APlainListItAsksToPickFromIsAQuestionWithOptions()
    {
        var numbered = "I found two places it can go.\n\nWhich way should the cache go?\n\n1. Keep it in memory\n2. Write it to disk\n3. Both, memory first";
        var found = ChoiceBlocks.ProseChoices(numbered);
        Assert.NotNull(found);
        Assert.Equal("Which way should the cache go?", found.Value.Question);
        Assert.Equal(["Keep it in memory", "Write it to disk", "Both, memory first"], found.Value.Options);
        Assert.Equal(3, ChoiceBlocks.Choices(numbered)?.Options.Count);

        Assert.Equal(["Memory", "Disk"], ChoiceBlocks.ProseChoices("Pick one of these:\n\n- **Memory**: fast, gone on restart\n- **Disk**: slower, kept")?.Options);

        var closing = "There are three ways:\n\n- A rewrite\n- A patch\n- Leave it\n\nWhich do you want?";
        Assert.Equal("Which do you want?", ChoiceBlocks.ProseChoices(closing)?.Question);
        Assert.Equal(["A rewrite", "A patch", "Leave it"], ChoiceBlocks.ProseChoices(closing)?.Options);
    }

    [Fact]
    public void AListThatOnlyReportsIsNoQuestion()
    {
        Assert.Null(ChoiceBlocks.ProseChoices("Here is what I changed:\n\n- The login\n- The tests"));
        Assert.Null(ChoiceBlocks.ProseChoices("Next steps:\n\n1. Build\n2. Ship"));
        Assert.Null(ChoiceBlocks.ProseChoices("Here is what I changed:\n\n- The login\n- The tests\n\nAnything else?"));
        Assert.Null(ChoiceBlocks.ProseChoices("Which one?\n\n- Only one"));
        Assert.Null(ChoiceBlocks.ProseChoices("Done?\n\n- [x] Build\n- [ ] Ship"));
        // A choices block keeps its own options.
        Assert.Equal(["A (Recommended)", "B"], ChoiceBlocks.Choices("**Which?**\n\n```choices\nA (Recommended)\nB\n```")?.Options);
    }

    [Fact]
    public void TheQuestionItWaitsOnCanBeAPlainList()
    {
        var reply = "Which should I take?\n\n1. The quick fix\n2. The rewrite";
        var items = new List<ChatItem> { new("user", "Fix login"), new("assistant", reply) };
        var session = SessionInfo.Parse(Wire.ParseObject("""{"id":"s1","title":"Login","state":"waiting","asking":1}""")!);
        var q = TranscriptRows.OpenQuestion(items, session);
        Assert.NotNull(q);
        Assert.Equal(["The quick fix", "The rewrite"], q.Choices.Options);
    }

    // MARK: Board cards

    [Fact]
    public void CardsSayWhatTheirSessionDoes()
    {
        var working = BoardCard.Parse(Wire.ParseObject("""{"workItem":7,"title":"Login","kind":"task","lane":"working","active":true,"busy":true,"state":"working","stateText":"Working: Reading Login.kt"}""")!);
        Assert.True(working.IsWorking);
        Assert.Equal("Working: Reading Login.kt", working.StateText);
        var idle = BoardCard.Parse(Wire.ParseObject("""{"workItem":8,"title":"Logout","kind":"task","lane":"working","active":true,"busy":false,"state":"idle","stateText":"Idle: nothing runs and nothing waits for you"}""")!);
        Assert.False(idle.IsWorking);
        // Older engines: busy alone says it.
        Assert.True(BoardCard.Parse(Wire.ParseObject("""{"workItem":9,"title":"Old","kind":"task","lane":"working","busy":true}""")!).IsWorking);
    }

    [Fact]
    public void WhereTheCodeIsShowsOnlyOnceItIsKnownAndInWorkingOnlyOnceItLeft()
    {
        Landing Of(string state) => Landing.Parse(Wire.ParseObject($$"""{"state":"{{state}}","title":"{{state}}"}""")!);
        Assert.False(Of("unknown").IsKnown);
        Assert.False(Of("unknown").ShowsOnCard("review"));
        Assert.False(Of("local").ShowsOnCard("working"));
        Assert.False(Of("pushed").ShowsOnCard("working"));
        Assert.True(Of("pullRequest").ShowsOnCard("working"));
        Assert.True(Of("main").ShowsOnCard("working"));
        Assert.True(Of("local").ShowsOnCard("review"));
    }

    [Fact]
    public void AWaitCarriesWhatItNeedsToBeAnswered()
    {
        var w = CardWait.Parse(Wire.ParseObject("""
            {"kind":"session","text":"Which?","options":["A","B"],"multi":true,
             "trackerAsk":{"workItem":7,"title":"Login","event":"merged","current":"Active","question":"Move #7 to Done?"}}
            """)!);
        Assert.True(w.Multi);
        Assert.Equal(7, w.TrackerAsk?.WorkItem);
        Assert.Equal(["Bash(npm test)"], CardWait.Parse(Wire.ParseObject("""{"kind":"blocked","text":"Refused","options":[],"denials":["Bash(npm test)"]}""")!).Denials);
    }

    // MARK: What a session waits for

    [Fact]
    public void ASessionSaysWhatItAsksAndWhatWaitsForAReply()
    {
        var s = SessionInfo.Parse(Wire.ParseObject("""
            {"id":"s1","title":"Cache","state":"waiting","needsYou":true,"denials":["Bash(rm -rf build)"],
             "question":{"text":"Which way?\n\n1. Memory\n2. Disk","options":["Memory","Disk"],"ask":"Which way?","previews":{"id":"p1","titles":["A"]}}}
            """)!);
        Assert.Equal(["Memory", "Disk"], s.Question?.Options);
        Assert.Equal("Which way?", s.Question?.Line);
        Assert.False(s.Question?.Multi);
        Assert.Equal("p1", s.Question?.Previews?.Id);
        Assert.Equal(["Bash(rm -rf build)"], s.Denials);

        var replying = SessionInfo.Parse(Wire.ParseObject("""{"id":"s2","title":"Docs","state":"idle","needsYou":false,"waitsForReply":"Shall I also update the README?"}""")!);
        Assert.False(replying.NeedsYou);
        Assert.Equal(SessionGroups.WaitingForReply, SessionGroups.StateTitle(replying));
        // Waiting with nothing to answer isn't "Needs you".
        var nothing = SessionInfo.Parse(Wire.ParseObject("""{"id":"s3","title":"Quiet","state":"waiting","needsYou":false}""")!);
        Assert.Equal("Idle", SessionGroups.StateTitle(nothing));
        Assert.Equal("Needs you", SessionGroups.StateTitle(s));
    }

    // MARK: The folder card's name and place (KBCore's ForeignFoldersTests)

    [Theory]
    [InlineData("~/work/other", "other", "~/work")]
    [InlineData("~/projects/clients/acme/app", "app", "…/acme")]
    [InlineData("~/repo", "repo", "~")]
    [InlineData("/srv/repo/", "repo", "/srv")]
    [InlineData("/repo", "repo", "/")]
    [InlineData(@"C:\Users\me\src\app", "app", @"…\src")]
    public void AFolderIsItsNameInItsShortenedParent(string path, string name, string parent)
    {
        Assert.Equal((name, parent), FolderName.Short(path));
    }

    // MARK: Updating MindWheel

    [Fact]
    public void TheFeedCarriesTheChecksum()
    {
        var feed = ReleaseFeed.Parse("""{"releases":[{"version":"1.0","platforms":{"windows":{"url":"https://example.com/a.exe","sha256":" ABCDEF0123456789abcdef0123456789ABCDEF0123456789abcdef0123456789 ","size":1200}}}]}""");
        var d = feed.Releases[0].Platforms["windows"];
        Assert.Equal("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", d.Sha256);
        Assert.Equal(1200, d.Size);
        Assert.Null(ReleaseFeed.Sha256("not a checksum"));
    }

    [Fact]
    public async Task ACheckSaysWhetherItCanInstallTheNewestItself()
    {
        var releases = new FakeReleases("0.4.0");
        var host = new FakeUpdateHost();
        var check = await releases.Updater("0.3.0", host).CheckAsync();
        Assert.Equal("0.4.0", check.Latest?.Version);
        Assert.True(check.CanInstall);
        var json = check.ToJson();
        Assert.Equal("0.3.0", json.Str("running"));
        Assert.Equal(["Cards pulse while they work"], json.Obj("latest").Strings("notes"));
        Assert.False(json.ContainsKey("reason"));

        Assert.False((await releases.Updater("0.4.0", host).CheckAsync()).Available);
        var dev = await releases.Updater(null, host).CheckAsync();
        Assert.False(dev.CanInstall);
        Assert.Equal(AppUpdater.DevelopmentBuild, dev.Reason);
        host.Cannot = "Its folder can't be written to.";
        Assert.Equal("Its folder can't be written to.", (await releases.Updater("0.3.0", host).CheckAsync()).Reason);
    }

    [Fact]
    public async Task AReleaseWithoutAChecksumIsNotInstalledByItself()
    {
        var updater = new AppUpdater("0.3.0", new FakeUpdateHost(),
            (_, _, _) => Task.FromResult("""{"releases":[{"version":"0.4.0","platforms":{"windows":{"url":"https://example.com/a.exe"}}}]}"""),
            (_, _, _, _) => Task.CompletedTask);
        var check = await updater.CheckAsync();
        Assert.False(check.CanInstall);
        Assert.Contains("no download for Windows that MindWheel can check", check.Reason);
    }

    [Fact]
    public async Task AnUnreachableFeedSaysSo()
    {
        var updater = new AppUpdater("0.3.0", new FakeUpdateHost(), (_, _, _) => throw new HttpRequestException("down"), (_, _, _, _) => Task.CompletedTask);
        var e = await Assert.ThrowsAsync<UpdateCheckException>(() => updater.CheckAsync());
        Assert.Contains("couldn't reach", e.Message);
    }

    [Fact]
    public async Task AnUpdateDownloadsChecksInstallsAndRestarts()
    {
        var releases = new FakeReleases("0.4.0");
        var host = new FakeUpdateHost();
        var updater = releases.Updater("0.3.0", host);
        var steps = new List<UpdateProgress>();
        updater.Progress += steps.Add;
        await updater.RunAsync("0.4.0", null);

        Assert.Equal(["downloading", "downloading", "downloading", "verifying", "installing", "restarting"], steps.Select(s => s.PhaseName));
        Assert.Equal(0.5, steps[1].Fraction);
        var (file, arguments) = Assert.Single(host.Started);
        Assert.Equal("MindWheel-Setup-0.4.0-x64.exe", Path.GetFileName(file));
        Assert.Equal(releases.Bytes, File.ReadAllBytes(file));
        Assert.Equal(AppUpdater.InstallerArguments, arguments);
        Assert.Contains("/VERYSILENT", arguments);
        Assert.Contains("/UPDATE=1", arguments);
        Assert.Equal(1, host.Quits);
        Assert.True(updater.IsRunning);
        Assert.False(updater.Install("0.4.0"));
    }

    [Fact]
    public async Task ADownloadThatDoesntMatchItsChecksumIsNotInstalled()
    {
        var releases = new FakeReleases("0.4.0") { ShaInFeed = new string('0', 64) };
        var host = new FakeUpdateHost();
        var updater = releases.Updater("0.3.0", host);
        var steps = new List<UpdateProgress>();
        updater.Progress += steps.Add;
        await updater.RunAsync("0.4.0", null);
        Assert.Equal(UpdatePhase.Failed, steps[^1].Phase);
        Assert.Contains("didn't match its checksum", steps[^1].Message);
        Assert.Empty(host.Started);
        Assert.Equal(0, host.Quits);
        Assert.False(updater.IsRunning);
        Assert.Empty(Directory.GetFiles(host.UpdatesFolder));
    }

    [Fact]
    public async Task ARefusedSignatureIsNotOfferedAgain()
    {
        var releases = new FakeReleases("0.4.0");
        var host = new FakeUpdateHost { Signature = "The new version is signed by someone else than this one, so it wasn't installed." };
        var updater = releases.Updater("0.3.0", host);
        UpdateProgress? last = null;
        updater.Progress += p => last = p;
        await updater.RunAsync("0.4.0", null);
        Assert.Equal(UpdatePhase.Failed, last?.Phase);
        Assert.Empty(host.Started);
        var again = await updater.CheckAsync();
        Assert.False(again.CanInstall);
        Assert.Equal(host.Signature, again.Reason);
    }

    [Fact]
    public async Task AVersionThatIsntTheNewestFails()
    {
        var releases = new FakeReleases("0.4.0");
        var updater = releases.Updater("0.3.0", new FakeUpdateHost());
        UpdateProgress? last = null;
        updater.Progress += p => last = p;
        await updater.RunAsync("0.3.5", null);
        Assert.Equal(UpdatePhase.Failed, last?.Phase);
        Assert.Contains("0.4.0 is the newest version now", last?.Message);
    }

    [Fact]
    public void ProgressRoundTripsAsJson()
    {
        var p = new UpdateProgress("0.4.0", UpdatePhase.Downloading, 1.4, "Downloading MindWheel 0.4.0…");
        var json = p.ToJson();
        Assert.Equal("downloading", json.Str("phase"));
        Assert.Equal(1.0, json.Double("fraction"));
        Assert.Equal(UpdatePhase.Downloading, UpdateProgress.Parse(json)?.Phase);
        Assert.Null(UpdateProgress.Parse(Wire.Of(("version", "1"), ("phase", "sideways"))));
        Assert.Equal("MindWheel-Setup-0.5.0.exe", AppUpdater.FileName(new Uri("https://example.com/download?id=3"), "0.5.0"));
    }

    [Fact]
    public async Task TheWindowAnswersTheEnginesUpdateRequestsAndSendsEachStep()
    {
        var engine = new FakeEngine();
        var (client, server) = InMemorySocket.Pair();
        engine.Attach(server);
        var rpc = new RpcChannel();
        _ = rpc.RunAsync(client, CancellationToken.None);
        var releases = new FakeReleases("0.4.0");
        var host = new FakeUpdateHost();
        _ = new PlatformServiceDispatcher(new RecordingServices(), rpc, updater: releases.Updater("0.3.0", host));
        Assert.Contains("platform.update.check", PlatformServiceDispatcher.Methods);

        var check = (JsonObject)Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.update.check", new JsonObject())).Result!;
        Assert.Equal("0.4.0", check.Obj("latest").Str("version"));
        Assert.True(check.Bool("canInstall"));

        Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.update.install", new JsonObject()));
        var started = (JsonObject)Assert.IsType<RemoteMessage.Response>(await engine.CallShellAsync("platform.update.install", Wire.Of(("version", "0.4.0")))).Result!;
        Assert.True(started.Bool("started"));
        await engine.WaitForAsync(() => engine.Events.FirstOrDefault(e => e.Name == "platform.update.progress" && e.Data.Str("phase") == "restarting"));
        Assert.Contains(engine.Events, e => e.Name == "platform.update.progress" && e.Data.Str("phase") == "verifying");
        Assert.Equal(1, host.Quits);
    }

    [Fact]
    public async Task WithoutAnUpdaterTheWindowSaysItCant()
    {
        var engine = new FakeEngine();
        var (client, server) = InMemorySocket.Pair();
        engine.Attach(server);
        var rpc = new RpcChannel();
        _ = rpc.RunAsync(client, CancellationToken.None);
        _ = new PlatformServiceDispatcher(new RecordingServices(), rpc);
        var failure = Assert.IsType<RemoteMessage.Failure>(await engine.CallShellAsync("platform.update.check", new JsonObject()));
        Assert.Equal(ErrorCodes.Unavailable, failure.Code);
    }
}
