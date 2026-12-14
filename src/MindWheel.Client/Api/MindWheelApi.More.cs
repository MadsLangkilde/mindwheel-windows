using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Protocol;

namespace MindWheel.Client.Api;

/// <summary><c>test.fix</c>: the session asked to fix a build.</summary>
public sealed record FixOutcome(string Session, string Title, bool Continued, string Speech);

/// <summary><c>test.log</c>: what the build printed, its first error, and whether it still builds.</summary>
public sealed record BuildLog(string Log, string? FirstError, bool Live);

public sealed partial class MindWheelApi
{
    // Testing

    public async Task<BuildLog> TestLogAsync(string delivery, CancellationToken ct = default)
    {
        var r = await Call("test.log", Wire.Of(("delivery", delivery)), ct);
        return new BuildLog(r.Str("log") ?? "", r.Str("firstError"), r.Bool("live") == true);
    }

    public async Task<TestSources> TestSourcesAsync(string? scope, CancellationToken ct = default) =>
        TestSources.Parse(await Call("test.sources", Wire.Of(("scope", scope)), ct));

    public Task<JsonObject> TestRemoveAsync(string delivery, CancellationToken ct = default) => Call("test.remove", Wire.Of(("delivery", delivery)), ct);

    public async Task<FixOutcome> TestFixAsync(string delivery, string? text = null, bool fresh = false, CancellationToken ct = default)
    {
        var r = await Call("test.fix", Wire.Of(("delivery", delivery), ("text", string.IsNullOrWhiteSpace(text) ? null : text), ("new", fresh ? true : null)), ct);
        return new FixOutcome(r.Text("session") ?? "", r.Str("title") ?? "", r.Bool("continued") == true, r.Str("speech") ?? "");
    }

    // Skills, plugins and tools

    public async Task<IReadOnlyList<SkillInfo>> SkillsAsync(string? session = null, string? scope = null, CancellationToken ct = default) =>
        (await Call("skills.list", Wire.Of(("session", session), ("scope", scope)), ct)).Objects("skills").Select(SkillInfo.Parse).ToList();

    public async Task<string> SkillContentAsync(string name, string location, string? scope, CancellationToken ct = default) =>
        (await Call("skill.get", Wire.Of(("name", name), ("location", location), ("scope", scope)), ct)).Str("content") ?? "";

    public Task<JsonObject> SkillSaveAsync(string name, string location, string? scope, string content, CancellationToken ct = default) =>
        Call("skill.save", Wire.Of(("name", name), ("location", location), ("scope", scope), ("content", content)), ct);

    public async Task<(string Name, string Content)> SkillDraftAsync(string description, string? name, string location, string? scope, string? content, CancellationToken ct = default)
    {
        var r = await Call("skill.draft", Wire.Of(("description", description), ("name", name), ("location", location), ("scope", scope), ("content", content)), ct);
        return (r.Str("name") ?? name ?? "", r.Str("content") ?? "");
    }

    public Task<JsonObject> SkillDeleteAsync(string name, string location, string? scope, CancellationToken ct = default) =>
        Call("skill.delete", Wire.Of(("name", name), ("location", location), ("scope", scope)), ct);

    public async Task<(IReadOnlyList<PluginInfo> Installed, IReadOnlyList<PluginInfo> Available)> PluginsAsync(bool available, string? query, CancellationToken ct = default)
    {
        var r = await Call("plugins.list", Wire.Of(("available", available ? true : null), ("query", string.IsNullOrWhiteSpace(query) ? null : query)), ct);
        return (r.Objects("plugins").Select(PluginInfo.Parse).ToList(), r.Objects("available").Select(PluginInfo.Parse).ToList());
    }

    public Task<JsonObject> PluginSetAsync(string id, bool enabled, CancellationToken ct = default) => Call("plugin.set", Wire.Of(("id", id), ("enabled", enabled)), ct);
    public Task<JsonObject> PluginInstallAsync(string id, bool install, CancellationToken ct = default) => Call(install ? "plugin.install" : "plugin.uninstall", Wire.Of(("id", id)), ct);

    public async Task<(IReadOnlyList<McpServer> Servers, string? ConnectorsUrl)> McpAsync(CancellationToken ct = default)
    {
        var r = await Call("mcp.list", null, ct);
        return (r.Objects("servers").Select(McpServer.Parse).ToList(), r.Str("connectorsURL"));
    }

    public Task<JsonObject> McpAddAsync(string name, string url, string? transport, CancellationToken ct = default) =>
        Call("mcp.add", Wire.Of(("name", name), ("url", url), ("transport", transport)), ct);

    public Task<JsonObject> McpRemoveAsync(string name, CancellationToken ct = default) => Call("mcp.remove", Wire.Of(("name", name)), ct);

    // Sharing

    public async Task<EntrySharing?> EntryShareAsync(string id, bool shared, CancellationToken ct = default) =>
        EntrySharing.Parse((await Call("entry.share", Wire.Of(("id", id), ("shared", shared)), ct)).Obj("sharing"));

    public async Task<SharingDefaults> SharingDefaultsAsync(string? scope, CancellationToken ct = default) => SharingDefaults.Parse(await Call("sharing.defaults", Wire.Of(("scope", scope)), ct));

    public async Task<int> SharingSetDefaultAsync(string? scope, string section, string visibility, bool applyExisting, CancellationToken ct = default) =>
        (await Call("sharing.setDefault", Wire.Of(("scope", scope), ("section", section), ("visibility", visibility), ("applyExisting", applyExisting ? true : null)), ct)).Int("changed") ?? 0;

    // Meeting notes

    public async Task<MeetingNotesPage> MeetingNotesAsync(string? scope, string? kind, string? from, string? to, string? query, int? limit = null, CancellationToken ct = default) =>
        MeetingNotesPage.Parse(await Call("meetings.notes", Wire.Of(("scope", scope), ("kind", kind), ("from", from), ("to", to),
            ("query", string.IsNullOrWhiteSpace(query) ? null : query), ("limit", limit)), ct));

    public async Task<MeetingNote?> MeetingNotesSaveAsync(string id, string? summary, string? notes, CancellationToken ct = default) =>
        (await Call("meeting.notes.save", Wire.Of(("id", id), ("summary", summary), ("notes", notes)), ct)).Obj("note") is { } n ? MeetingNote.Parse(n) : null;

    // Instances and folders

    public async Task<InstancesInfo> InstancesAsync(CancellationToken ct = default) => InstancesInfo.Parse(await Call("instances.list", null, ct));

    public async Task<(string Id, bool Switching)> InstanceCreateAsync(string name, string path, bool open, CancellationToken ct = default)
    {
        var r = await Call("instance.create", Wire.Of(("name", name), ("path", path), ("open", open ? true : null)), ct);
        return (r.Text("id") ?? "", r.Bool("switching") == true);
    }

    public async Task<bool> InstanceSwitchAsync(string id, CancellationToken ct = default) =>
        (await Call("instance.switch", Wire.Of(("id", id)), ct)).Bool("switching") == true;

    public async Task<FolderEntry> FolderCreateAsync(string parent, string name, CancellationToken ct = default) =>
        FolderEntry.Parse((await Call("folders.create", Wire.Of(("parent", parent), ("name", name)), ct)).Obj("folder") ?? new JsonObject());

    public async Task<FolderEntry> FolderCloneAsync(string url, string parent, string? name, string? username, string? token, CancellationToken ct = default) =>
        FolderEntry.Parse((await Rpc.CallAsync("folders.clone", Wire.Of(("url", url), ("parent", parent), ("name", name), ("username", username), ("token", token)),
            TimeSpan.FromMinutes(15), ct)).Obj("folder") ?? new JsonObject());

    // Factories

    public async Task<IReadOnlyList<Factory>> FactoriesAsync(string? scope, CancellationToken ct = default) =>
        (await DataAsync("factories.status", Wire.Of(("scope", scope)), ct)).Objects("factories").Select(Factory.Parse).ToList();

    public async Task<FactoryBoard> FactoryBoardAsync(string factory, bool refresh, CancellationToken ct = default) =>
        FactoryBoard.Parse(await DataAsync("factory.board", Wire.Of(("factory", factory), ("refresh", refresh ? true : null)), ct));

    /// <summary>Tasks straight into the tracker without a session (<c>work.create</c>, engines with <c>quickWork</c>).</summary>
    public async Task<QuickWorkResult> WorkCreateAsync(QuickWorkRequest request, CancellationToken ct = default) =>
        QuickWorkResult.Parse(await Rpc.CallAsync("work.create", request.ToParams(), TimeSpan.FromMinutes(3), ct));

    // Network (the owner's side)

    public Task<JsonObject> NetworkAsync(CancellationToken ct = default) => Call("network.get", null, ct);
    public Task<JsonObject> NetworkSaveAsync(JsonObject changes, CancellationToken ct = default) => Call("network.save", changes, ct);
    public Task<JsonObject> NetworkDecideAsync(string request, string decision, CancellationToken ct = default) => Call("network.decide", Wire.Of(("request", request), ("decision", decision)), ct);
    public Task<JsonObject> NetworkPersonAsync(string id, string? status, bool forget, CancellationToken ct = default) =>
        Call("network.person", Wire.Of(("id", id), ("status", status), ("forget", forget ? true : null)), ct);
    public Task<JsonObject> NetworkInviteAsync(string? note, JsonObject? factories, CancellationToken ct = default) =>
        Call("network.invite", Wire.Of(("note", note), ("factories", factories)), ct);
    public Task<JsonObject> NetworkInviteRevokeAsync(string code, CancellationToken ct = default) => Call("network.invite.revoke", Wire.Of(("code", code)), ct);
    public Task<JsonObject> FactorySharingAsync(string id, CancellationToken ct = default) => Call("factory.sharing.get", Wire.Of(("id", id)), ct);
    public Task<JsonObject> FactorySharingSaveAsync(string id, JsonObject sharing, CancellationToken ct = default) => Call("factory.sharing.save", Wire.Of(("id", id), ("sharing", sharing)), ct);
}
