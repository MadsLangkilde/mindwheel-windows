using System.Text.Json.Nodes;
using MindWheel.Client.Actions;
using MindWheel.Client.Config;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;
using MindWheel.Client.Rpc;
using MindWheel.Client.Structure;
using MindWheel.Client.Voice;

namespace MindWheel.Client.Api;

/// <summary>Typed calls for every method of remote-api.md. Actions go through <see cref="Actions"/>.</summary>
public sealed partial class MindWheelApi(IRpc rpc, ActionRunner actions)
{
    public IRpc Rpc { get; } = rpc;
    public ActionRunner Actions { get; } = actions;

    private Task<JsonObject> Call(string method, JsonObject? p = null, CancellationToken ct = default) => Rpc.CallAsync(method, p, null, ct);

    public async Task<HelloInfo> StateAsync(CancellationToken ct = default) => HelloInfo.Parse(await Call("state", null, ct));

    public async Task<IReadOnlyList<EntrySummary>> EntriesAsync(string? scope, string section, string? query = null, IReadOnlyList<string>? tags = null, int? limit = null, CancellationToken ct = default) =>
        EntrySummary.List(await Call("entries.list", Wire.Of(("scope", scope), ("section", section), ("query", string.IsNullOrWhiteSpace(query) ? null : query),
            ("tags", tags is { Count: > 0 } ? tags : null), ("limit", limit)), ct));

    public async Task<IReadOnlyList<EntrySummary>> SearchAsync(string query, string? scope = null, CancellationToken ct = default) =>
        EntrySummary.List(await Call("entries.search", Wire.Of(("query", query), ("scope", scope)), ct));

    public async Task<EntryDetail> EntryAsync(string id, CancellationToken ct = default) => EntryDetail.Parse(await Call("entry.get", Wire.Of(("id", id)), ct));

    /// <summary>Only keys to change; null or "" removes one.</summary>
    public Task<JsonObject> SaveEntryAsync(string id, JsonObject frontmatter, string? body = null, CancellationToken ct = default) =>
        Call("entry.save", Wire.Of(("id", id), ("frontmatter", frontmatter), ("body", body)), ct);

    public async Task<string> NewEntryAsync(string? scope, string section, string title, string? summary = null, IReadOnlyList<string>? tags = null, JsonObject? fields = null, string? body = null, CancellationToken ct = default) =>
        (await Call("entry.new", Wire.Of(("scope", scope), ("section", section), ("title", title), ("summary", summary), ("tags", tags), ("fields", fields), ("body", body)), ct)).Text("id") ?? "";

    /// <summary>A <paramref name="note"/> on adding has Claude work it into the suggestion first (one id).</summary>
    public Task<JsonObject> InboxAsync(bool approve, IReadOnlyList<string> ids, string? note = null, CancellationToken ct = default) =>
        Call(approve ? "inbox.approve" : "inbox.reject", Wire.Of(("ids", ids), ("note", string.IsNullOrWhiteSpace(note) ? null : note)), ct);

    public async Task<IReadOnlyList<EntrySummary>> ProposedFactsAsync(string? scope, CancellationToken ct = default) =>
        EntrySummary.List(await Call("facts.proposed", Wire.Of(("scope", scope)), ct));

    public async Task<(string Me, IReadOnlyList<WorkItem> Items)> TrackerItemsAsync(string? scope, bool mine, CancellationToken ct = default)
    {
        var r = await Call("tracker.items", Wire.Of(("scope", scope), ("mine", mine)), ct);
        return (r.Str("me") ?? "", r.Objects("items").Select(WorkItem.Parse).ToList());
    }

    public async Task<IReadOnlyList<SessionInfo>> SessionsAsync(string? scope = null, bool archived = false, CancellationToken ct = default) =>
        (await Call("sessions.list", Wire.Of(("scope", scope), ("archived", archived ? true : null)), ct)).Objects("sessions").Select(SessionInfo.Parse).ToList();

    public Task<JsonObject> SessionGetAsync(string id, int since, CancellationToken ct = default) => Call("session.get", Wire.Of(("id", id), ("since", since)), ct);

    /// <summary><paramref name="display"/>: what the conversation shows instead of <paramref name="text"/> (a long paste's line).</summary>
    public Task<JsonObject> SessionSendAsync(string id, string text, bool spoken = false, string? display = null, CancellationToken ct = default) =>
        Call("session.send", Wire.Of(("id", id), ("text", text), ("spoken", spoken ? true : null), ("display", display)), ct);

    /// <summary>A page the user opened in the app's browser and shared for a reply's capture block; the words it had.</summary>
    public async Task<int> SessionCaptureAsync(string id, string url, string title, string text, CancellationToken ct = default) =>
        (await Call("session.capture", Wire.Of(("id", id), ("url", url), ("title", title), ("text", text), ("browser", "the MindWheel app's browser")), ct)).Int("words") ?? 0;

    public async Task<string> SessionNewAsync(string space, string? title = null, string? scope = null, string? message = null, CancellationToken ct = default) =>
        await SessionNewAsync(new NewSession(space, title, scope, message), ct);

    public async Task<string> SessionNewAsync(NewSession s, CancellationToken ct = default) =>
        (await Call("session.new", Wire.Of(("space", s.Space), ("title", s.Title), ("scope", s.Scope), ("message", s.Message),
            ("assistant", s.Assistant ? true : null), ("ask", s.Ask ? true : null), ("incognito", s.Incognito ? true : null), ("factory", s.Factory)), ct)).Text("id") ?? "";

    public Task<JsonObject> SessionArchiveAsync(string id, bool archived, CancellationToken ct = default) => Call("session.archive", Wire.Of(("id", id), ("archived", archived)), ct);

    public async Task<AppStructure?> StructureAsync(string? scope, CancellationToken ct = default) =>
        AppStructure.Parse(await Call("app.structure", Wire.Of(("scope", scope)), ct));

    public async Task<string> KbRunAsync(IReadOnlyList<string> args, string? stdin = null, CancellationToken ct = default) =>
        (await Call("kb.run", Wire.Of(("args", args), ("stdin", stdin)), ct)).Str("output") ?? "";

    public async Task<ProjectsConfig> ProjectsConfigAsync(CancellationToken ct = default) => ProjectsConfig.Parse(await Call("projects.config.get", null, ct));

    public Task<JsonObject> SaveProjectAsync(ProjectDraft draft, CancellationToken ct = default) => Call("projects.config.save", draft.ForSave(), ct);

    public async Task<FolderListing> FoldersAsync(string? path, CancellationToken ct = default) => FolderListing.Parse(await Call("folders.list", Wire.Of(("path", path)), ct));

    public async Task<(SessionInfo Session, bool Created)> AssistantAsync(string? scope, bool fresh, CancellationToken ct = default)
    {
        var r = await Call("assistant.open", Wire.Of(("scope", scope), ("new", fresh ? true : null)), ct);
        return (SessionInfo.Parse(r.Obj("session") ?? new JsonObject()), r.Bool("created") == true);
    }

    public async Task<FactoryConfig> FactoryConfigAsync(string? id, CancellationToken ct = default) => FactoryConfig.Parse(await Call("factory.config.get", Wire.Of(("id", id)), ct));

    public async Task<string> SaveFactoryAsync(FactoryDraft draft, CancellationToken ct = default) => (await Call("factory.config.save", draft.ForSave(), ct)).Text("id") ?? "";

    public Task<JsonObject> DeleteFactoryAsync(string id, CancellationToken ct = default) => Call("factory.config.delete", Wire.Of(("id", id)), ct);

    public async Task<VoiceConfig> VoiceConfigAsync(CancellationToken ct = default) => VoiceConfig.Parse(await Call("voice.config", null, ct));

    public async Task<(string Conversation, VoiceEngine? Engine)> VoiceStartAsync(string? scope, bool keyless, CancellationToken ct = default)
    {
        var r = await Call("voice.start", Wire.Of(("scope", scope), ("engine", keyless ? "keyless" : null)), ct);
        return (r.Text("conversation") ?? "", VoiceEngineSelector.ParseEngine(r.Str("engine")));
    }

    public async Task<string?> VoiceSayAsync(string conversation, string text, CancellationToken ct = default) =>
        (await Call("voice.say", Wire.Of(("conversation", conversation), ("text", text)), ct)).Text("turn");

    public Task<JsonObject> VoiceInterruptAsync(string conversation, CancellationToken ct = default) => Call("voice.interrupt", Wire.Of(("conversation", conversation)), ct);
    public Task<JsonObject> VoiceEndAsync(string conversation, CancellationToken ct = default) => Call("voice.end", Wire.Of(("conversation", conversation)), ct);

    public async Task<TestStatus> TestStatusAsync(string? scope, CancellationToken ct = default) => TestStatus.Parse(await Call("test.status", Wire.Of(("scope", scope)), ct));

    public async Task<IReadOnlyList<ReviewCard>> ReviewCardsAsync(string? scope, CancellationToken ct = default) =>
        (await Call("review.list", Wire.Of(("scope", scope)), ct)).Objects("cards").Select(ReviewCard.Parse).ToList();

    public async Task<string> ReviewRespondAsync(string card, string action, string? text = null, CancellationToken ct = default) =>
        (await Call("review.respond", Wire.Of(("card", card), ("action", action), ("text", text)), ct)).Str("speech") ?? "";

    /// <summary>Sends a delivery to the phones again (a desktop's "Send to phone"); the platform it went to, if any.</summary>
    public async Task<string?> SendToPhoneAsync(string delivery, CancellationToken ct = default) =>
        (await Call("test.send", Wire.Of(("delivery", delivery)), ct)).Str("platform");

    /// <summary><c>test.download</c>: name, size, SHA-256 and chunk count; the file follows as <c>file</c> binary frames.</summary>
    public Task<JsonObject> DownloadAsync(string delivery, CancellationToken ct = default) => Call("test.download", Wire.Of(("delivery", delivery)), ct);

    public Task<JsonObject> InstalledAsync(string delivery, bool ok, string? message = null, CancellationToken ct = default) =>
        Call("test.installed", Wire.Of(("delivery", delivery), ("ok", ok), ("message", message)), ct);

    public async Task<(string Mime, byte[] Bytes)> PreviewAsync(string delivery, string path, CancellationToken ct = default)
    {
        var r = await Call("preview.get", Wire.Of(("delivery", delivery), ("path", path)), ct);
        return (r.Str("mime") ?? "application/octet-stream", Convert.FromBase64String(r.Str("base64") ?? ""));
    }

    public async Task<string> MeetingStartAsync(string? scope, string? title, CancellationToken ct = default) =>
        (await Call("meeting.start", Wire.Of(("scope", scope), ("title", title)), ct)).Text("meeting") ?? "";

    public Task<JsonObject> MeetingLineAsync(string meeting, string text, string speaker, string? language = null, CancellationToken ct = default) =>
        Call("meeting.line", Wire.Of(("meeting", meeting), ("text", text), ("speaker", speaker), ("language", language)), ct);

    public Task<JsonObject> MeetingNoteAsync(string meeting, string text, CancellationToken ct = default) => Call("meeting.note", Wire.Of(("meeting", meeting), ("text", text)), ct);
    public Task<JsonObject> MeetingStopAsync(string meeting, CancellationToken ct = default) => Call("meeting.stop", Wire.Of(("meeting", meeting)), ct);
    public async Task<MeetingInfo> MeetingAsync(string meeting, CancellationToken ct = default) => MeetingInfo.Parse(await Call("meeting.get", Wire.Of(("meeting", meeting)), ct));

    /// <summary>Runs an action and fails loudly unless it is done; the result's <c>data</c>.</summary>
    public async Task<ActionOutcome> RunAsync(string name, JsonObject? p = null, CancellationToken ct = default) =>
        await Actions.RunAsync(name, p, false, ct);

    public async Task<JsonObject> DataAsync(string name, JsonObject? p = null, CancellationToken ct = default)
    {
        var outcome = await Actions.RunAsync(name, p, false, ct);
        return outcome.Status switch
        {
            ActionStatus.Done => outcome.Data,
            ActionStatus.Cancelled => throw new OperationCanceledException(outcome.Speech),
            _ => throw new RemoteException(ErrorCodes.Failed, string.IsNullOrWhiteSpace(outcome.Speech) ? $"{name} failed." : outcome.Speech),
        };
    }
}
