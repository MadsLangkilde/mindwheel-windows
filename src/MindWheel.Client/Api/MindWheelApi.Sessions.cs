using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Api;

/// <summary><c>session.new</c>'s choices: an assistant or Ask MindWheel question, incognito, a session about a factory.</summary>
public sealed record NewSession(string Space, string? Title = null, string? Scope = null, string? Message = null)
{
    public bool Assistant { get; init; }
    public bool Ask { get; init; }
    public bool Incognito { get; init; }
    public string? Factory { get; init; }
}

/// <summary><c>session.restore</c>: back (with the session), or gone with a message to show.</summary>
public sealed record RestoreOutcome(bool Restored, SessionInfo? Session, bool Gone, string? Message);

public sealed partial class MindWheelApi
{
    /// <summary>The user dismisses what the session asks; false when nothing waited.</summary>
    /// <summary>Takes back the user's last message while it can be: its text, to put back in the message box.</summary>
    public async Task<(bool Taken, string Text)> CancelMessageAsync(string id, CancellationToken ct = default)
    {
        var r = await Call("session.cancelMessage", Wire.Of(("id", id)), ct);
        return (r.Bool("taken") == true, r.Str("text") ?? "");
    }

    /// <summary>The answer to a session that asks to be archived: archive it, or keep it open.</summary>
    public async Task<(bool Answered, bool Archived)> ArchiveAnswerAsync(string id, bool archive, CancellationToken ct = default)
    {
        var r = await Call("session.archiveAnswer", Wire.Of(("id", id), ("archive", archive)), ct);
        return (r.Bool("answered") == true, r.Bool("archived") == true);
    }

    /// <summary>The answer to a session that asks to have folders trusted in Claude Code.</summary>
    public async Task<bool> TrustAnswerAsync(string id, bool trust, CancellationToken ct = default) =>
        (await Call("session.trust", Wire.Of(("id", id), ("trust", trust)), ct)).Bool("trusted") == true;

    public async Task<bool> DismissQuestionAsync(string id, CancellationToken ct = default) =>
        (await Call("session.dismissQuestion", Wire.Of(("id", id)), ct)).Bool("dismissed") == true;

    public Task<JsonObject> SessionKeepingAsync(string id, string keeping, CancellationToken ct = default) =>
        Call("session.keeping", Wire.Of(("id", id), ("keeping", keeping)), ct);

    public async Task<RestoreOutcome> SessionRestoreAsync(string id, CancellationToken ct = default)
    {
        var r = await Call("session.restore", Wire.Of(("id", id)), ct);
        return new RestoreOutcome(r.Bool("restored") == true, r.Obj("session") is { } s ? SessionInfo.Parse(s) : null, r.Bool("gone") == true, r.Str("message"));
    }

    public Task<JsonObject> SessionStopAsync(string id, CancellationToken ct = default) => Call("session.stop", Wire.Of(("id", id)), ct);

    /// <summary>Picks an option (by index) of what a background session waits for in Claude Code.</summary>
    public async Task<bool> BackgroundAnswerAsync(string id, int option, CancellationToken ct = default) =>
        (await Call("session.backgroundAnswer", Wire.Of(("id", id), ("option", option)), ct)).Bool("answered") == true;

    /// <summary>A merged or closed pull request's offer: archive, cleanUp or keep. What the engine did, in a sentence or two.</summary>
    public async Task<(string Text, bool Archived)> PrAnswerAsync(string id, string answer, CancellationToken ct = default)
    {
        var r = await Call("session.prAnswer", Wire.Of(("id", id), ("answer", answer)), ct);
        return (r.Str("text") ?? "", r.Bool("archived") == true);
    }

    public async Task<Usage> UsageAsync(CancellationToken ct = default) => Usage.Parse(await Call("usage.get", null, ct));

    /// <summary>Every fact waiting for the user's yes, in every scope, newest first.</summary>
    public async Task<IReadOnlyList<PendingFact>> FactsPendingAsync(CancellationToken ct = default) =>
        (await Call("facts.pending", null, ct)).Objects("entries").Select(PendingFact.Parse).ToList();

    public async Task<string> FactsDecideAsync(string id, bool approve, CancellationToken ct = default) =>
        (await Call("facts.decide", Wire.Of(("id", id), ("decision", approve ? "approve" : "decline")), ct)).Str("message") ?? "";

    public async Task<bool> RestartAsync(bool force = false, CancellationToken ct = default)
    {
        var r = await Call("app.restart", Wire.Of(("force", force ? true : null)), ct);
        if (r.Bool("restarting") == true) return true;
        throw new RemoteException("unsaved", r.Str("reason") ?? "MindWheel can't restart now.");
    }
}
