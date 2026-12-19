using MindWheel.Client.Config;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Structure;

namespace MindWheel.Client.Tests;

/// <summary>The logic ported from KBCore for the features the Mac gained since 2026-11-24.</summary>
public sealed class ParityTests
{
    private const string Reply = "Which one?\n\n```choices multi\n- Postgres (Recommended)\n- SQLite\n- 3. DuckDB\n```";

    [Fact]
    public void ChoiceBlocksReadAndAnswerChoices()
    {
        var c = ChoiceBlocks.Trailing(Reply)!;
        Assert.True(c.Multi);
        Assert.Equal(["Postgres (Recommended)", "SQLite", "DuckDB"], c.Options);
        Assert.True(ChoiceBlocks.IsRecommended(c.Options[0]));
        Assert.Equal("Postgres", ChoiceBlocks.Label(c.Options[0]));
        Assert.Equal("Postgres, DuckDB", ChoiceBlocks.Answer([c.Options[0], c.Options[2]]));
        Assert.Equal(new HashSet<string> { "Postgres", "DuckDB" }, ChoiceBlocks.Picked("Postgres, DuckDB", Reply));
        Assert.Null(ChoiceBlocks.Picked("Something else", Reply));
        Assert.Equal("Which one?", ChoiceBlocks.WithoutBlocks(Reply));
        Assert.Null(ChoiceBlocks.Trailing("Done.\n\n```swift\nlet x = 1\n```"));
        var s = ChoiceBlocks.Trailing("Pick one\n```strategy\n- tdd\n- none\n```")!;
        Assert.True(s.IsStrategy);
        Assert.Equal("Use the “Test first” strategy (tdd).", ChoiceBlocks.StrategyAnswer("tdd", "Test first"));
        Assert.Equal("No strategy.", ChoiceBlocks.StrategyAnswer("none", null));
    }

    [Fact]
    public void TranscriptFoldsToolsHidesAnswersAndMarksTime()
    {
        var at = new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
        ChatItem I(string role, string text, int minutes, ChatSender? from = null) => new(role, text) { At = at.AddMinutes(minutes), From = from };
        var items = new List<ChatItem>
        {
            I("user", "Set up the database", 0),
            I("tool", "Read\tPackage.swift", 1),
            I("tool", "Bash\tswift build\tswift build", 1),
            I("assistant", Reply, 2),
            I("user", "SQLite", 3),
            I("user", "The overview says hi", 4, new ChatSender("Overview", "overview")),
        };
        var rows = TranscriptRows.Build(items, at.AddHours(1), TimeZoneInfo.Utc);
        Assert.Equal(["message", "steps", "message", "message"], rows.Select(r => r.Kind));
        Assert.Equal("2 steps", rows[1].StepsTitle);
        Assert.Equal("swift build", rows[1].Steps[1].Command);
        Assert.Equal(new HashSet<string> { "SQLite" }, rows[2].Picks);
        Assert.Equal("Which one?", rows[2].Text);
        Assert.False(rows[3].IsUser);
        Assert.NotNull(rows[0].Time);
        Assert.Equal([2], TranscriptRows.Find(rows, "which"));
        Assert.Equal([1], TranscriptRows.Find(rows, "swift build"));

        var waiting = new SessionInfo("s", "S", "plan", "solo", "waiting", false, 0, 0) { Asking = 3 };
        Assert.Equal(3, TranscriptRows.OpenQuestion(items.Take(4).ToList(), waiting)?.Index);
        Assert.Null(TranscriptRows.OpenQuestion(items.Take(4).ToList(), waiting with { QuestionLeftBehind = true }));
        Assert.Null(TranscriptRows.OpenQuestion(items, waiting));
    }

    [Fact]
    public void ButtonsGoOnTheReplyAskingNamesEvenWhenClaudeWroteMoreAfterIt()
    {
        var items = new List<ChatItem>
        {
            new("user", "Plan the Android work"),
            new("assistant", Reply),
            new("tool", "Agent\tAndroid plan"),
            new("status", "Helper “Android plan” reported back."),
            new("assistant", "The helper found the isOnline check; I'm reading it now."),
        };
        var busy = new SessionInfo("s", "S", "build", "lead", "working", true, 0, 0) { Asking = 1 };
        var q = TranscriptRows.OpenQuestion(items, busy)!;
        Assert.Equal(1, q.Index);
        Assert.Same(items[1], q.Reply);
        Assert.True(q.Choices.Multi);
        Assert.Equal(["Postgres (Recommended)", "SQLite", "DuckDB"], q.Choices.Options);
        Assert.True(TranscriptRows.CanAnswer(busy.Busy, q));

        Assert.Null(TranscriptRows.OpenQuestion(items, busy with { Asking = null }));
        Assert.False(TranscriptRows.CanAnswer(true, null));
        Assert.True(TranscriptRows.CanAnswer(false, null));
        Assert.Null(TranscriptRows.OpenQuestion(items, busy with { Asking = 4 }));
        Assert.Null(TranscriptRows.OpenQuestion(items, busy with { Asking = 9 }));
        Assert.Null(TranscriptRows.OpenQuestion([.. items, new ChatItem("user", "SQLite", true)], busy));
        Assert.Null(TranscriptRows.OpenQuestion(items, busy with { Asks = new OverviewAsk("Ship it?", ["Yes", "No"]) }));
    }

    [Fact]
    public void SessionInfoReadsProgress()
    {
        SessionProgress? Read(string progress) => SessionInfo.Parse(Wire.ParseObject($$"""{"id":"s1","state":"working"{{progress}}}""")!).Progress;

        var p = Read(""","progress":{"steps":[" Read the task ","Plan",3,"","Build"],"current":1,"now":" Reading Login.kt ","next":"Build","done":false}""")!;
        Assert.Equal(["Read the task", "Plan", "Build"], p.Steps);
        Assert.Equal(1, p.Current);
        Assert.Equal("Reading Login.kt", p.Now);
        Assert.Equal("Build", p.Next);
        Assert.False(p.Done);
        Assert.Equal("Step 2 of 3", p.Position);
        Assert.Equal("Plan", p.CurrentTitle);

        Assert.Equal(2, Read(""","progress":{"steps":["A","B","C"],"current":9}""")!.Current);
        Assert.Equal(0, Read(""","progress":{"steps":["A","B"],"current":-3}""")!.Current);
        var bare = Read(""","progress":{"steps":["A","B"],"next":"  ","done":true}""")!;
        Assert.Equal(0, bare.Current);
        Assert.Equal("", bare.Now);
        Assert.Null(bare.Next);
        Assert.True(bare.Done);

        Assert.Null(Read(""));
        Assert.Null(Read(""","progress":null"""));
        Assert.Null(Read(""","progress":"Step 2"""));
        Assert.Null(Read(""","progress":{"steps":"A","current":0}"""));
        Assert.Null(Read(""","progress":{"steps":["Only one"],"current":0}"""));
        Assert.Null(Read(""","progress":{"steps":["A",""],"current":0}"""));
    }

    [Fact]
    public void SessionInfoReadsConnectionLostAndCanRetry()
    {
        SessionInfo Read(string extra) => SessionInfo.Parse(Wire.ParseObject($$"""{"id":"s1","state":"idle"{{extra}}}""")!);

        var lost = Read(""","connectionLost":true,"canRetry":true""");
        Assert.True(lost.ConnectionLost);
        Assert.True(lost.CanRetry);
        var retry = Read(""","canRetry":true""");
        Assert.False(retry.ConnectionLost);
        Assert.True(retry.CanRetry);
        var older = Read("");
        Assert.False(older.ConnectionLost);
        Assert.False(older.CanRetry);
        Assert.False(Read(""","connectionLost":"yes","canRetry":null""").ConnectionLost);
    }

    [Fact]
    public void SessionInfoReadsAsking()
    {
        Assert.Equal(2, SessionInfo.Parse(Wire.ParseObject("""{"id":"s1","state":"working","busy":true,"asking":2}""")!).Asking);
        Assert.Null(SessionInfo.Parse(Wire.ParseObject("""{"id":"s1","state":"waiting"}""")!).Asking);
    }

    [Fact]
    public void SessionInfoReadsWhatTheMacAdded()
    {
        var s = SessionInfo.Parse(Wire.ParseObject("""
            {"id":"s1","title":"Dark mode","space":"build","state":"waiting","needsYou":true,"questionLeftBehind":true,"queued":2,"keeping":"incognito",
             "asks":{"question":"Ship it?","options":["Yes","No"]},"factory":{"id":"f1","name":"Bugs","workItem":42},
             "prOutcome":{"number":7,"state":"merged","asks":true,"cleanUp":true,"text":"Merged."},"limitStopped":true}
            """)!);
        Assert.False(s.NeedsYou);
        Assert.Equal(2, s.Queued);
        Assert.True(s.Incognito);
        Assert.Equal(["Yes", "No"], s.Asks!.Options);
        Assert.Equal(42, s.Factory!.WorkItem);
        Assert.True(s.PrOutcome!.CleanUp);
        Assert.True(s.LimitStopped);
    }

    [Fact]
    public void PaneLayoutPlacesMovesAndClosesSessions()
    {
        var layout = new PaneLayout();
        var left = new List<string>();
        layout.Left += left.Add;
        layout.Picked("a");
        layout.Open("b", PaneEdge.Trailing);
        Assert.Equal("a", layout.ActiveItem);
        layout.Open("c", PaneEdge.Bottom);
        Assert.Equal([["a", "b"], ["c"]], layout.Saved.Select(r => r.ToList()));
        Assert.Equal("a", layout.ActiveItem);
        layout.Picked("c");
        Assert.Equal("c", layout.ActiveItem);
        Assert.Equal("c", layout.Pulse);
        layout.Picked("a");
        Assert.Equal("a", layout.ActiveItem);
        Assert.Equal("a", layout.Pulse);
        layout.Picked("d");
        Assert.Equal(["a"], left);
        Assert.Equal([["d", "b"], ["c"]], layout.Saved.Select(r => r.ToList()));
        layout.Drop("c", layout.Panes[0].Id, PaneEdge.Leading);
        Assert.Equal([["c", "d", "b"]], layout.Saved.Select(r => r.ToList()));
        layout.Close(layout.Panes[0].Id);
        Assert.Equal(["a", "c"], left);
        layout.Forget("d");
        layout.Forget("b");
        Assert.False(layout.IsSplit);
        Assert.Null(layout.ActiveItem);
        Assert.Equal(PaneEdge.Leading, PaneDrop.At(5, 50, 100, 100));
        Assert.Equal(PaneEdge.Replace, PaneDrop.At(50, 50, 100, 100));
        Assert.Equal(PaneEdge.Bottom, PaneDrop.At(50, 95, 100, 100));
    }

    [Fact]
    public void DroppingASessionOnItsOwnPaneEdgeSplitsIt()
    {
        var layout = new PaneLayout();
        layout.Picked("a");
        layout.Drop("a", layout.Active, PaneEdge.Trailing);
        Assert.Equal([["", "a"]], layout.Saved.Select(r => r.ToList()));
        Assert.Null(layout.ActiveItem);
        layout.Picked("b");
        Assert.Equal([["b", "a"]], layout.Saved.Select(r => r.ToList()));
        layout.Drop("b", layout.Panes[0].Id, PaneEdge.Bottom);
        Assert.Equal([[""], ["b", "a"]], layout.Saved.Select(r => r.ToList()));
        Assert.Null(layout.ActiveItem);
        layout.Drop("b", layout.PaneShowing("b")!.Id, PaneEdge.Replace);
        Assert.Null(layout.ActiveItem);
    }

    [Fact]
    public void SessionInfoReadsATrustAsk()
    {
        var s = SessionInfo.Parse(Wire.ParseObject("""
            {"id":"t1","state":"waiting","trustAsk":{"folders":["/Users/me/projects/app","/opt/work"],"why":"To start a background session"}}
            """)!);
        Assert.Equal(["/Users/me/projects/app", "/opt/work"], s.TrustAsk!.Folders);
        Assert.Equal("Trust these folders in Claude Code?", s.TrustAsk.Title);
        Assert.StartsWith("To start a background session. Claude Code can then run sessions there", s.TrustAsk.Caption);
        var one = SessionInfo.Parse(Wire.ParseObject("""{"id":"t2","trustAsk":{"folders":["/opt/work"]}}""")!).TrustAsk!;
        Assert.Equal("Trust this folder in Claude Code?", one.Title);
        Assert.StartsWith("Claude Code can then", one.Caption);
        Assert.Null(SessionInfo.Parse(Wire.ParseObject("""{"id":"t3","trustAsk":{"folders":[]}}""")!).TrustAsk);
        Assert.Null(SessionInfo.Parse(Wire.ParseObject("""{"id":"t4"}""")!).TrustAsk);
        Assert.Equal("~/projects/app", TrustAsk.Tilde("/Users/me/projects/app"));
        Assert.Equal("~", TrustAsk.Tilde("/Users/me"));
        Assert.Equal("/opt/work", TrustAsk.Tilde("/opt/work"));
    }

    [Fact]
    public void SessionInfoReadsABackgroundSession()
    {
        var s = SessionInfo.Parse(Wire.ParseObject("""
            {"id":"bg:1","title":"ios","space":"build","role":"member","lead":"s1","state":"blocked",
             "background":{"id":"a1b2","name":"ios","attach":"claude attach a1b2"}}
            """)!);
        Assert.Equal(new BackgroundRun("a1b2", "ios", "claude attach a1b2"), s.Background);
        Assert.Equal("s1", s.Lead);
        Assert.Equal("claude attach x9", SessionInfo.Parse(Wire.ParseObject("""{"id":"m","background":{"id":"x9"}}""")!).Background!.Attach);
        Assert.Null(SessionInfo.Parse(Wire.ParseObject("""{"id":"m"}""")!).Background);
    }

    [Fact]
    public void BackgroundPromptsSayWhatTheyWaitFor()
    {
        var s = SessionInfo.Parse(Wire.ParseObject("""
            {"id":"bg:1","state":"blocked","background":{"id":"a1b2","name":"ios",
             "prompt":{"title":"Allow Bash?","detail":"./gradlew assembleDebug","options":["Yes","Yes, and don't ask again","No"]}}}
            """)!);
        var p = s.Background!.Prompt!;
        Assert.Equal("Allow Bash?", p.Title);
        Assert.Equal("./gradlew assembleDebug", p.Detail);
        Assert.Equal(["Yes", "Yes, and don't ask again", "No"], p.Options);
        var bare = SessionInfo.Parse(Wire.ParseObject("""{"id":"m","background":{"id":"x","prompt":{"title":"Use the new MCP server?","options":["Use it","Not now"]}}}""")!);
        Assert.Equal("", bare.Background!.Prompt!.Detail);
        Assert.Null(SessionInfo.Parse(Wire.ParseObject("""{"id":"m","background":{"id":"x"}}""")!).Background!.Prompt);
        Assert.Null(SessionInfo.Parse(Wire.ParseObject("""{"id":"m","background":{"id":"x","prompt":{}}}""")!).Background!.Prompt);
    }

    [Fact]
    public void DayRangeClicksMakeAPeriod()
    {
        var one = DayRange.Tapping("2026-12-07", null);
        Assert.True(one.IsDay);
        Assert.Equal("Click another day for a period.", DayRange.Hint(one));
        var period = DayRange.Tapping("2026-12-03", one);
        Assert.Equal(("2026-12-03", "2026-12-07"), (period.From, period.To));
        Assert.True(period.Contains("2026-12-05T10:00"));
        Assert.Equal("Click a day to start again.", DayRange.Hint(period));
        Assert.True(DayRange.Tapping("2026-12-09", period).IsDay);
        var today = new DateOnly(2026, 12, 9);
        Assert.Equal("Thu 3 Dec – Mon 7 Dec", period.Title(today));
        Assert.Equal(("2026-12-07", "2026-12-13"), (DayRange.ThisWeek(today).From, DayRange.ThisWeek(today).To));
    }

    [Fact]
    public void ReleaseFeedOffersOnlyNewerWindowsReleases()
    {
        var feed = ReleaseFeed.Parse("""
            {"page":"https://software.guldfisklabs.com/mindwheel/","releases":[
              {"version":"0.9.9","platforms":{"windows":{"url":"https://x/0.9.9.msix"}}},
              {"version":"0.10","notes":["Panes"],"platforms":{"windows":{"url":"https://x/0.10.msix"},"macos":{"url":"https://x/m.dmg"}}},
              {"version":"1.0","platforms":{"macos":{"url":"https://x/1.dmg"}}},
              {"title":"no version"},
              {"version":"0.10.0","platforms":{"windows":{"url":"javascript:alert(1)"}}}]}
            """);
        var newer = feed.Newer("windows", AppVersion.Parse("0.9.9")!);
        Assert.Equal(["0.10"], newer.Select(r => r.Version));
        Assert.Equal("https://x/0.10.msix", newer[0].Platforms["windows"].Url);
        Assert.Empty(feed.Newer("windows", AppVersion.Parse("0.10.0")!));
        Assert.True(AppVersion.Parse("0.10")!.CompareTo(AppVersion.Parse("0.9.9")) > 0);
        Assert.Null(AppVersion.Parse("1.x"));
        Assert.Equal("MindWheel/0.10", ReleaseFeed.UserAgent("0.10"));
    }

    [Fact]
    public void ScopeMenuGroupsProjectsAndCombinedScopes()
    {
        Scope[] scopes =
        [
            new("go", "Acme Go", "go", "Acme Go", true), new("go-android", "Android", "go", "Acme Go"), new("go-ios", "iOS", "go", "Acme Go"),
            new("go-apps", "Apps", "go", "Acme Go"),
        ];
        var config = ProjectsConfig.Parse(Wire.ParseObject("""
            {"projects":[{"id":"go","title":"Acme Go","scopes":[{"id":"go","title":"Acme Go","wide":true},{"id":"go-android","title":"Android"},
              {"id":"go-ios","title":"iOS"},{"id":"go-apps","title":"Apps","includes":["go-android","go-ios"]}]}]}
            """)!);
        var menu = ScopeMenu.Build(scopes, config, "go-ios");
        Assert.Equal(["Acme Go", "All", "Android", "iOS", "Apps (Android, iOS)", "", "New Project…", "New Scope…", "Acme Go Settings…", "Edit Projects and Scopes…"],
            menu.Select(m => m.Title));
        Assert.Equal("go-apps", menu[4].Scope);
    }

    [Fact]
    public void DiagramsAreGatheredAndShownOnAPage()
    {
        var body = "Intro\n\n```mermaid\nsequenceDiagram\n  A->>B: hi\n```\n\n```mermaid\n%% c\nflowchart LR\n  a --> b\n```";
        var d = ArchitectureDiagram.Gather([("e1", "Login", body)]);
        Assert.Equal(["Sequence", "Flowchart"], d.Select(x => x.Kind));
        Assert.Equal("entry:e1#1", d[1].Id);
        var page = DiagramViewer.Page("graph TD\n a-->b<c", "dark");
        Assert.Contains("a--&gt;b&lt;c", page);
        Assert.Contains("var forced = 'dark'", page);
        Assert.Contains("mermaid@11.4.1", page);
        Assert.True(ArtifactLink.IsArtifact("https://claude.ai/public/artifacts/abc"));
        Assert.False(ArtifactLink.IsArtifact("http://claude.ai/artifacts/abc"));
    }

    [Fact]
    public void SpikesAreInvestigatedAndTestBuildsLabelled()
    {
        Assert.True(WorkStart.Investigates("Spike", "Find out why"));
        Assert.True(WorkStart.Investigates("pbi", "[Spike] Caching"));
        Assert.True(WorkStart.Investigates("pbi", "Caching", ["research"]));
        Assert.False(WorkStart.Investigates("pbi", "Spiked drinks menu"));
        var d = Delivery.Parse(Wire.ParseObject("""
            {"id":"b1","kind":"apk","platform":"android","title":"App","state":"failed","number":12,"created":1765283000,"versionName":"1.4.0","versionCode":"52",
             "diagnosis":{"title":"Java is missing","detail":"…","fixes":["repair"]},"fix":{"session":"s","state":"building","next":"b2"}}
            """)!);
        Assert.StartsWith("Build 12 · ", d.Label(DateTimeOffset.FromUnixTimeSeconds(1765283000)));
        Assert.Equal("Version 1.4.0 · code 52", d.VersionLabel);
        Assert.True(d.WentWrong);
        Assert.Equal("Fix Testing", Diagnosis.FixTitle(d.Diagnosis!.Fixes[0]));
        Assert.Equal("b2", d.Fix!.Next);
    }

    [Fact]
    public void UsageReadsLimitsAndWindows()
    {
        var u = Usage.Parse(Wire.ParseObject("""
            {"brain":"Claude","limited":true,"limit":{"title":"5-hour limit","text":"Claude's 5-hour limit is reached.","resetsAt":1765290000},"checked":1765283000,
             "windows":[{"title":"5 hours","percent":100,"resetsAt":1765290000},{"title":"Week","percent":41}]}
            """)!);
        Assert.True(u.Limited);
        Assert.Equal(2, u.Windows.Count);
        Assert.Equal("Claude's 5-hour limit is reached.", u.Banner);
        Assert.Null((u with { Limited = false }).Banner);
    }
}

public sealed class ArchiveAskAndDismissedTests
{
    [Fact]
    public void ADismissedQuestionKeepsItsWordsAndListsItsOptions()
    {
        var text = "Which style for the buttons?\n\n```choices\nRounded (Recommended)\nSquare\n```";
        var out_ = DismissedQuestion.Condensed(text);
        Assert.StartsWith("Which style for the buttons?", out_);
        Assert.Contains("• Rounded", out_);
        Assert.Contains("• Square", out_);
        Assert.DoesNotContain("```", out_);
        Assert.DoesNotContain("(Recommended)", out_);

        var mixed = DismissedQuestion.Condensed("## Plan\n\n> careful\n\n```swift\nlet x = 1\n```\n\n| a | b |\n|---|---|\n\n---\n\n- one\n- two");
        Assert.Equal("Plan\ncareful\n- one\n- two", mixed);
    }

    [Fact]
    public void ADismissedReplyIsCondensedWithoutOptionsAndAnswersNothing()
    {
        var items = new[]
        {
            new ChatItem("assistant", "Which?\n\n```choices\n- A\n- B\n```") { Dismissed = true },
            new ChatItem("user", "A"),
        };
        var rows = TranscriptRows.Build(items, DateTimeOffset.Now);
        Assert.Equal(2, rows.Count);
        Assert.True(rows[0].Dismissed);
        Assert.Equal("Which?\n• A\n• B", rows[0].Text);
        Assert.Empty(rows[0].Options);
        Assert.Equal("A", rows[1].Text);
        var parsed = ChatItem.Parse(Wire.ParseObject("""{"role":"assistant","text":"x","dismissed":true}""")!);
        Assert.True(parsed.Dismissed);
    }

    [Fact]
    public void ASessionThatAsksToBeArchivedSaysSo()
    {
        var s = SessionInfo.Parse(Wire.ParseObject("""{"id":"s1","title":"T","state":"waiting","asksArchive":true}""")!);
        Assert.True(s.AsksArchive);
        Assert.False(SessionInfo.Parse(Wire.ParseObject("""{"id":"s2","title":"T","state":"idle"}""")!).AsksArchive);
    }

    [Fact]
    public void WebAddressesInAMessageAreLinks()
    {
        var pieces = TextLinks.Split("See https://example.com/a?b=1, or www.example.org.");
        Assert.Equal(["See ", "https://example.com/a?b=1", ", or ", "www.example.org", "."], pieces.Select(p => p.Text));
        Assert.Equal(new Uri("https://example.com/a?b=1"), pieces[1].Link);
        Assert.Equal(new Uri("https://www.example.org"), pieces[3].Link);
        Assert.Null(pieces[0].Link);
        Assert.False(TextLinks.HasLinks("No address here."));
        Assert.Equal("(https://example.com)", string.Concat(TextLinks.Split("(https://example.com)").Select(p => p.Text)));
        Assert.Equal(new Uri("https://example.com"), TextLinks.Split("(https://example.com)")[1].Link);
    }

    [Fact]
    public void LongPastesAreKnownByTheirLinesOrLength()
    {
        var nine = string.Join("\r\n", Enumerable.Range(1, 9).Select(n => $"line {n}"));
        Assert.True(PastedText.IsLong(nine));
        Assert.True(PastedText.IsLong(new string('x', 800)));
        Assert.False(PastedText.IsLong("one\ntwo\nthree"));
        Assert.Equal(0, PastedText.LineCount("\n\n"));
        Assert.Equal("Pasted text · 1 line", new PastedText("\nonly\n").Label);
        Assert.Equal("Pasted text · 9 lines", new PastedText("\n" + nine + "\n").Label);
    }

    // MARK: Pasted text in a message (KBCore's PastedTextTests)

    private static string Lines(int n, string word = "line") => string.Join("\n", Enumerable.Range(1, n).Select(i => $"{word} {i}"));

    [Fact]
    public void ATokenStandsForAPasteAndIsSentAsAnExactBlockInItsPlace()
    {
        var paste = new PastedText(Lines(3) + "\n");
        Assert.Equal("[Pasted text #1 · 3 lines]", paste.Token(1));
        Assert.Equal("[Pasted text #2 · 1 line]", new PastedText("only").Token(2));
        Assert.Equal("<pasted-text lines=\"3\">\nline 1\nline 2\nline 3\n</pasted-text>", paste.Block);
        Assert.Equal("Why does this fail:\n<pasted-text lines=\"3\">\nline 1\nline 2\nline 3\n</pasted-text>\nand what now?",
            PastedText.Message("Why does this fail: [Pasted text #1 · 3 lines] and what now?", [paste]));
        Assert.Equal("Before\n<pasted-text lines=\"3\">\nline 1\nline 2\nline 3\n</pasted-text>\nAfter",
            PastedText.Message("Before\n[Pasted text #1 · 3 lines]\nAfter", [paste]));
        Assert.Equal(paste.Block, PastedText.Message("[Pasted text #1 · 3 lines]", [paste]));
    }

    [Fact]
    public void AMessageRoundTripsThroughItsSegments()
    {
        var paste = new PastedText(Lines(9));
        var sent = PastedText.Message("Look at this:\n[Pasted text #1 · 9 lines]\nWhat do you think?", [paste]);
        var parts = PastedText.Segments(sent);
        Assert.Equal(3, parts.Count);
        Assert.Equal(new PasteSegment("Look at this:", false, 0), parts[0]);
        Assert.True(parts[1].IsPaste);
        Assert.Equal(Lines(9), parts[1].Text);
        Assert.Equal(9, parts[1].Lines);
        Assert.Equal("Pasted text · 9 lines", parts[1].Label);
        Assert.Equal("line 1", parts[1].FirstLine);
        Assert.Equal("What do you think?", parts[2].Text);

        var (draft, pastes) = PastedText.Tokenize(sent);
        Assert.Equal("Look at this:\n[Pasted text #1 · 9 lines]\nWhat do you think?", draft);
        Assert.Equal(sent, PastedText.Message(draft, pastes));
        Assert.Equal("[Pasted text #3 · 9 lines]", PastedText.Tokenize(paste.Block, firstNumber: 3).Draft);
        Assert.Equal([new PasteSegment("Just words", false, 0)], PastedText.Segments("Just words"));
        Assert.False(PastedText.HasBlocks("Just words"));
    }

    [Fact]
    public void SeveralPastesGoEachInItsPlace()
    {
        var one = new PastedText(Lines(8, "a"));
        var two = new PastedText(Lines(10, "b"));
        var sent = PastedText.Message("[Pasted text #2 · 10 lines] then [Pasted text #1 · 8 lines]", [one, two]);
        Assert.Equal(two.Block + "\nthen\n" + one.Block, sent);
        var parts = PastedText.Segments(sent);
        Assert.Equal([true, false, true], parts.Select(p => p.IsPaste));
        Assert.Equal([10, 0, 8], parts.Select(p => p.Lines));
        Assert.Equal("b 1", parts[0].FirstLine);
    }

    [Fact]
    public void AClosingTagInAPasteIsEscapedAndShownAsItWas()
    {
        var paste = new PastedText("<pasted-text lines=\"1\">\nx\n</pasted-text>\nmore");
        Assert.Contains("<\\/pasted-text>", paste.Block);
        var parts = PastedText.Segments(PastedText.Message("[Pasted text #1 · 4 lines]", [paste]));
        var only = Assert.Single(parts);
        Assert.Equal(paste.Text, only.Text);
    }

    [Fact]
    public void ADeletedTokenLeavesItsPasteOut()
    {
        var one = new PastedText(Lines(8));
        var two = new PastedText(Lines(9));
        Assert.Equal("Only this:\n" + two.Block, PastedText.Message("Only this: [Pasted text #2 · 9 lines]", [one, two]));
        Assert.Equal("Nothing pasted", PastedText.Message("Nothing pasted", [one]));
        Assert.Equal("[Pasted text #1 · 8 line", PastedText.Message("[Pasted text #1 · 8 line", [one]));
    }

    [Fact]
    public void BackspaceAndDeleteTakeATokenWhole()
    {
        const string text = "See [Pasted text #1 · 9 lines] now";
        Assert.Equal((4, 26), PastedText.TokenAt(text, 30, backward: true));
        Assert.Equal((4, 26), PastedText.TokenAt(text, 4, backward: false));
        Assert.Null(PastedText.TokenAt(text, 4, backward: true));
        Assert.Null(PastedText.TokenAt(text, 30, backward: false));
        Assert.Null(PastedText.TokenAt(text, 2, backward: true));
    }

    [Fact]
    public void CaptureBlocksGiveLinksAndLeaveTheReply()
    {
        const string reply = "I can't open that page.\n\n```capture\nhttps://dev.azure.com/x/wiki\n  https://example.com/b  \nnot a link\n```";
        Assert.Equal(["https://dev.azure.com/x/wiki", "https://example.com/b"], ChoiceBlocks.Captures(reply));
        Assert.Equal("I can't open that page.", ChoiceBlocks.WithoutBlocks(reply));
        Assert.Empty(ChoiceBlocks.Captures("```swift\nhttps://x.y\n```"));
        var rows = TranscriptRows.Build([new ChatItem("assistant", reply)], DateTimeOffset.UtcNow);
        Assert.Equal(2, rows.Single().Captures.Count);
    }
}
