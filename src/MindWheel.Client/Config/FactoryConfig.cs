using System.Globalization;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Config;

/// <summary>An option the engine offers in the factory editor (<c>options</c> of <c>factory.config.get</c>).</summary>
public sealed record FactoryOption(string Id, string Title, string Detail = "", bool NeedsValue = false, IReadOnlyList<string>? Requires = null)
{
    public IReadOnlyList<string> RequiredKeys => Requires ?? [];
}

public static class FactoryChoices
{
    public static readonly IReadOnlyList<FactoryOption> Sprint =
        [new("current", "Current sprint"), new("currentAndNext", "Current and next sprint"), new("any", "Any sprint")];

    public static readonly IReadOnlyList<FactoryOption> Questions =
    [
        new("whenUnsure", "Ask when unsure, and at the checkpoints"),
        new("checkpointsOnly", "Ask only at the checkpoints"),
        new("never", "Never ask: decide and note the assumptions"),
    ];

    public static readonly IReadOnlyList<FactoryOption> NewWorkItems =
    [
        new("never", "Don't create work items"),
        new("propose", "Propose them for my approval"),
        new("create", "Create them, assigned to me, and work on them"),
    ];

    public static readonly IReadOnlyList<FactoryOption> Duration =
        [new("untilStopped", "Until I stop it"), new("hours", "For a number of hours"), new("until", "Until a time")];

    public static readonly IReadOnlyList<FactoryOption> Match =
        [new("bug", "Bugs"), new("pbi", "PBIs"), new("tag", "Tagged", NeedsValue: true), new("title", "Title has", NeedsValue: true)];

    public static readonly IReadOnlyList<int> Parallel = [1, 2, 3, 4, 5, 6, 8, 10];

    public static readonly IReadOnlyList<FactoryOption> Checkpoints =
    [
        new("beforeStart", "Before starting a task", "It tells you how it understood the item and waits for your go-ahead."),
        new("planReady", "When the plan is ready, before writing code", "You see the steps it will take and can adjust them."),
        new("missingKnowledge", "When it needs knowledge that isn't in the facts", "A business rule, a decision, how an outside system behaves: it asks instead of guessing."),
        new("designChoice", "When there are several good ways to build something", "It lays out the options with its recommendation first."),
        new("testsFailing", "When tests keep failing", "After a few honest attempts, it tells you what it tried."),
        new("beforePR", "Before opening a pull request", "You see the title and a summary of the changes first.", Requires: ["openPRs"]),
        new("beforeComplete", "Before completing (merging) a pull request", "It waits for your yes before merging.", Requires: ["openPRs", "completePRs"]),
    ];
}

/// <summary>The choices of <c>options</c>, falling back to the built-in ones when an older engine leaves some out.</summary>
public sealed record FactoryOptions(
    IReadOnlyList<FactoryOption> Scopes, IReadOnlyList<FactoryOption> Strategies, IReadOnlyList<FactoryOption> Checkpoints,
    IReadOnlyList<FactoryOption> Sprint, IReadOnlyList<FactoryOption> Questions, IReadOnlyList<FactoryOption> NewWorkItems,
    IReadOnlyList<FactoryOption> Duration, IReadOnlyList<FactoryOption> StrategyMatch, IReadOnlyList<int> MaxParallel,
    FactoryOption? UnsureAsk)
{
    /// <summary>The ways code gets delivered (pull requests, merged pull requests, main, a branch), each setting three rules.</summary>
    public IReadOnlyList<DeliveryWay> Delivery { get; init; } = DeliveryWay.Defaults;

    private static List<FactoryOption> List(JsonObject? o, string key, string idKey = "id") =>
        o.Objects(key).Select(x => x.Text(idKey) is { } id
            ? new FactoryOption(id, x.Str("title") ?? id, x.Str("detail") ?? x.Str("instruction") ?? "", x.Bool("needsValue") == true, x.Strings("requires"))
            : null).OfType<FactoryOption>().ToList();

    private static IReadOnlyList<T> Or<T>(IReadOnlyList<T> list, IReadOnlyList<T> fallback) => list.Count > 0 ? list : fallback;

    public static FactoryOptions Parse(JsonObject? o)
    {
        var unsure = o.Obj("unsureAsk");
        return new FactoryOptions(
            List(o, "scopes"),
            List(o, "strategies", "slug"),
            Or(List(o, "checkpoints"), FactoryChoices.Checkpoints),
            Or(List(o, "sprint"), FactoryChoices.Sprint),
            Or(List(o, "questions"), FactoryChoices.Questions),
            Or(List(o, "newWorkItems"), FactoryChoices.NewWorkItems),
            Or(List(o, "duration"), FactoryChoices.Duration),
            Or(List(o, "strategyMatch"), FactoryChoices.Match),
            Or(o.Arr("maxParallel").Select(Wire.ScalarText).Select(t => int.TryParse(t, out var n) ? n : 0).Where(n => n > 0).ToList(), FactoryChoices.Parallel),
            unsure is null ? null : new FactoryOption(unsure.Text("id") ?? "unsure", unsure.Str("title") ?? "When it's unsure", unsure.Str("instruction") ?? ""))
        {
            Delivery = o.Objects("delivery").Select(d => new DeliveryWay(d.Text("id") ?? "", d.Str("title") ?? "", d.Str("summary") ?? "",
                d.Bool("openPRs") == true, d.Bool("completePRs") == true, d.Bool("mergeToMain") == true)).Where(d => d.Id.Length > 0).ToList() is { Count: > 0 } l ? l : DeliveryWay.Defaults,
        };
    }
}

/// <summary>One way a factory delivers code: <c>options.delivery[]</c>.</summary>
public sealed record DeliveryWay(string Id, string Title, string Summary, bool OpenPRs, bool CompletePRs, bool MergeToMain)
{
    public static readonly IReadOnlyList<DeliveryWay> Defaults =
    [
        new("pullRequests", "Pull requests for you to merge", "Each item gets a pull request; you review and merge it.", true, false, false),
        new("completePRs", "Pull requests it merges", "Each item gets a pull request that it completes when the checks pass.", true, true, false),
        new("mergeToMain", "Straight into main", "Each finished item is merged into the default branch and pushed.", false, false, true),
        new("branch", "A branch for each item", "Each item's work is pushed to a branch of its own; nothing is merged.", false, false, false),
    ];

    public bool Matches(FactoryDraft d) => d.OpenPRs == OpenPRs && (!OpenPRs || d.CompletePRs == CompletePRs) && (OpenPRs || d.MergeToMain == MergeToMain);
}

/// <summary>What <c>factory.config.get</c> answers.</summary>
public sealed record FactoryConfig(FactoryDraft Draft, string? Status, bool Running, IReadOnlyList<string> Problems, FactoryOptions Options)
{
    public static FactoryConfig Parse(JsonObject r)
    {
        var f = r.Obj("factory");
        var id = f.Text("id");
        return new FactoryConfig(
            new FactoryDraft(string.IsNullOrWhiteSpace(id) ? null : id, f.Str("name") ?? r.Str("name") ?? "", r.Obj("rules")?.Clone() ?? new JsonObject()),
            f.Str("status"), f.Bool("running") == true, Config.Problems.Parse(r), FactoryOptions.Parse(r.Obj("options")));
    }
}

public static class Problems
{
    /// <summary><c>problems[]</c>: strings or <c>{message}</c>.</summary>
    public static IReadOnlyList<string> Parse(JsonObject? r, string key = "problems") =>
        r.Arr(key).Select(n => n is JsonObject o ? o.Str("message") ?? o.Str("text") ?? o.Str("title") : Wire.ScalarText(n))
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
}

/// <summary>
/// A factory being edited: its id (null until saved), name and <c>rules</c>. Every edit returns a new draft and changes
/// only its own key, so rules this shell doesn't know go back to the engine as they came.
/// </summary>
public sealed record FactoryDraft(string? Id, string Name, JsonObject Rules)
{
    private static readonly Dictionary<string, bool> BoolDefaults = new()
    {
        ["assignedToMe"] = true, ["unassigned"] = false, ["pbis"] = true, ["bugs"] = true,
        ["resumeStarted"] = false, ["openPRs"] = true, ["completePRs"] = false,
    };

    private FactoryDraft Rule(string key, JsonNode? value) => this with { Rules = Rules.With(key, value) };

    public FactoryDraft WithName(string name) => this with { Name = name };
    public bool Bool(string key) => Rules.Bool(key) ?? (BoolDefaults.TryGetValue(key, out var d) && d);
    public FactoryDraft SetBool(string key, bool on) => Rule(key, JsonValue.Create(on));
    public string Choice(string key, string fallback) => Rules.Str(key) ?? fallback;
    public FactoryDraft SetChoice(string key, string value) => Rule(key, JsonValue.Create(value));

    public IReadOnlyList<string> Scopes => Rules.Strings("scopes");
    public FactoryDraft WithScopes(IEnumerable<string> scopes) => Rule("scopes", new JsonArray(scopes.Distinct().Select(s => (JsonNode)JsonValue.Create(s)).ToArray()));
    public FactoryDraft ToggleScope(string id) => WithScopes(Scopes.Contains(id) ? Scopes.Where(s => s != id) : Scopes.Append(id));

    public bool AssignedToMe => Bool("assignedToMe");
    public bool Unassigned => Bool("unassigned");
    public bool Pbis => Bool("pbis");
    public bool Bugs => Bool("bugs");
    public bool ResumeStarted => Bool("resumeStarted");
    public bool OpenPRs => Bool("openPRs");
    public bool CompletePRs => Bool("completePRs");
    public bool MergeToMain => Bool("mergeToMain");
    /// <summary>Off by default: an item whose work is merged moves to Done by itself. On: the factory asks first.</summary>
    public bool AskBeforeDone => Bool("askBeforeDone");

    /// <summary>Picks a way of delivering: sets openPRs, completePRs and mergeToMain as it has them.</summary>
    public FactoryDraft WithDelivery(DeliveryWay way) => SetBool("openPRs", way.OpenPRs).SetBool("completePRs", way.CompletePRs).SetBool("mergeToMain", way.MergeToMain);
    public string Sprint => Choice("sprint", "current");
    public string NewWorkItems => Choice("newWorkItems", "propose");
    public string Questions => Choice("questions", "whenUnsure");
    public string Duration => Choice("duration", "untilStopped");
    public string DefaultStrategy => Choice("defaultStrategy", "");

    public int MaxParallel => Rules.Int("maxParallel") ?? 3;
    public FactoryDraft WithMaxParallel(int n) => Rule("maxParallel", JsonValue.Create(Math.Max(1, n)));
    public double Hours => Rules.Double("hours") ?? 4.0;
    public FactoryDraft WithHours(double h) => Rule("hours", JsonValue.Create(h));

    /// <summary>When it stops for duration "until": ISO 8601 text (seconds since 2001, Swift's default, is read too).</summary>
    public DateTimeOffset? Until => FactoryDates.Read(Rules["until"]);
    public FactoryDraft WithUntil(DateTimeOffset t) => Rule("until", FactoryDates.Write(t, Rules["until"]));

    public IReadOnlySet<string> Checkpoints => Rules["checkpoints"] is JsonArray a
        ? a.Select(Wire.ScalarText).OfType<string>().ToHashSet()
        : new HashSet<string> { "missingKnowledge", "beforePR" };

    public FactoryDraft WithCheckpoint(string id, bool on)
    {
        var next = new SortedSet<string>(Checkpoints, StringComparer.Ordinal);
        if (on) next.Add(id); else next.Remove(id);
        return Rule("checkpoints", new JsonArray(next.Select(s => (JsonNode)JsonValue.Create(s)).ToArray()));
    }

    /// <summary>A checkpoint whose <c>requires</c> keys aren't all on doesn't apply: grey it out.</summary>
    public bool CheckpointFits(FactoryOption checkpoint) => checkpoint.Id switch
    {
        "newWorkItems" => false,
        _ when checkpoint.RequiredKeys.Count > 0 => checkpoint.RequiredKeys.All(Bool),
        "beforePR" => OpenPRs,
        "beforeComplete" => OpenPRs && CompletePRs,
        _ => true,
    };

    public IReadOnlyList<FactoryOption> AskableCheckpoints(IReadOnlyList<FactoryOption> fromEngine) =>
        (fromEngine.Count > 0 ? fromEngine : FactoryChoices.Checkpoints).Where(CheckpointFits).ToList();

    public bool HasActiveAsk(IReadOnlyList<FactoryOption> fromEngine) =>
        Questions == "whenUnsure" || AskableCheckpoints(fromEngine).Any(c => Checkpoints.Contains(c.Id)) || CustomAsks.Any(a => a.On && !string.IsNullOrWhiteSpace(a.Title));

    public IReadOnlyDictionary<string, string> AskTexts =>
        Rules.Obj("askTexts") is { } o ? o.Select(kv => kv.Key).ToDictionary(k => k, k => o.Text(k) ?? "") : new Dictionary<string, string>();

    public FactoryDraft WithAskText(string id, string text)
    {
        var t = text.Trim();
        var current = Rules.Obj("askTexts") ?? new JsonObject();
        return Rule("askTexts", current.With(id, t.Length == 0 ? null : JsonValue.Create(t)));
    }

    public sealed record StrategyRule(JsonObject Raw)
    {
        public string Id => Raw.Text("id") ?? "";
        public string Match => Raw.Str("match") ?? "bug";
        public string Value => Raw.Str("value") ?? "";
        public string Strategy => Raw.Str("strategy") ?? "";
        public bool NeedsValue => Match is "tag" or "title";

        public StrategyRule With(string? match = null, string? value = null, string? strategy = null)
        {
            var o = Raw;
            if (match is not null) o = o.With("match", JsonValue.Create(match));
            if (value is not null) o = o.With("value", JsonValue.Create(value));
            if (strategy is not null) o = o.With("strategy", JsonValue.Create(strategy));
            return new StrategyRule(o);
        }

        public static StrategyRule New(string match = "bug") => new(Wire.Of(("id", NewId()), ("match", match), ("value", ""), ("strategy", "")));
    }

    public IReadOnlyList<StrategyRule> StrategyRules => Rules.Objects("strategyRules").Select(o => new StrategyRule(o.Clone())).ToList();
    public FactoryDraft WithStrategyRules(IEnumerable<StrategyRule> list) => Rule("strategyRules", new JsonArray(list.Select(r => (JsonNode)r.Raw.Clone()).ToArray()));

    public sealed record CustomAsk(JsonObject Raw)
    {
        public string Id => Raw.Text("id") ?? "";
        public string Title => Raw.Str("title") ?? "";
        public string Instruction => Raw.Str("instruction") ?? "";
        public bool On => Raw.Bool("on") ?? true;

        public CustomAsk With(string? title = null, string? instruction = null, bool? on = null)
        {
            var o = Raw;
            if (title is not null) o = o.With("title", JsonValue.Create(title));
            if (instruction is not null) o = o.With("instruction", JsonValue.Create(instruction));
            if (on is not null) o = o.With("on", JsonValue.Create(on.Value));
            return new CustomAsk(o);
        }

        public static CustomAsk New(string title) => new(Wire.Of(("id", NewId()), ("title", title), ("instruction", ""), ("on", true)));
    }

    /// <summary>Older engines stored custom asks as plain titles; they come back as objects.</summary>
    public IReadOnlyList<CustomAsk> CustomAsks => Rules.Arr("customCheckpoints").Select(n => n switch
    {
        JsonObject o => new CustomAsk(o.Clone()),
        _ when Wire.ScalarText(n) is { } t => CustomAsk.New(t),
        _ => null,
    }).OfType<CustomAsk>().ToList();

    public FactoryDraft WithCustomAsks(IEnumerable<CustomAsk> list) => Rule("customCheckpoints", new JsonArray(list.Select(a => (JsonNode)a.Raw.Clone()).ToArray()));

    public FactoryDraft Duplicate(string newName) => new(null, newName, Rules.Clone());

    /// <summary>The <c>factory.config.save</c> params.</summary>
    public JsonObject ForSave() => Wire.Of(("id", Id ?? ""), ("name", Name.Trim()), ("rules", Rules));

    /// <summary>What the shell can see before asking the engine, which checks the same and more on save.</summary>
    public IReadOnlyList<string> LocalProblems(IReadOnlyList<FactoryOption>? checkpointOptions = null)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(Name)) list.Add("Give the factory a name.");
        if (Scopes.Count == 0) list.Add("Choose at least one project.");
        if (Questions != "never" && !HasActiveAsk(checkpointOptions ?? [])) list.Add("Tick at least one moment to ask, or turn asking off.");
        if (!Pbis && !Bugs) list.Add("Pick PBIs, bugs or both.");
        if (!AssignedToMe && !Unassigned) list.Add("Pick items assigned to you, unassigned ones or both.");
        if (Duration == "hours" && Hours <= 0) list.Add("The number of hours must be more than 0.");
        var rules = StrategyRules;
        for (var i = 0; i < rules.Count; i++)
            if (rules[i].NeedsValue && string.IsNullOrWhiteSpace(rules[i].Value)) list.Add($"Rule {i + 1} needs a value.");
        var asks = CustomAsks;
        for (var i = 0; i < asks.Count; i++)
            if (string.IsNullOrWhiteSpace(asks[i].Title)) list.Add($"Your ask {i + 1} needs a title.");
        return list;
    }

    public static string NewId() => Guid.NewGuid().ToString().ToUpperInvariant();
}

public static class FactoryDates
{
    /// <summary>Seconds between 1970 and 2001-01-01, Swift's reference date.</summary>
    public const long ReferenceOffset = 978_307_200L;

    public static DateTimeOffset? Read(JsonNode? v)
    {
        if (v is not JsonValue p) return null;
        if (p.GetValueKind() == System.Text.Json.JsonValueKind.String)
            return DateTimeOffset.TryParse(p.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : null;
        if (!double.TryParse(Wire.ScalarText(p), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        var seconds = n < 1.5e9 ? n + ReferenceOffset : n;
        return DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));
    }

    /// <summary>ISO 8601, or seconds the way an older engine sent the old value.</summary>
    public static JsonNode Write(DateTimeOffset t, JsonNode? like)
    {
        if (like is JsonValue p && p.GetValueKind() == System.Text.Json.JsonValueKind.Number &&
            double.TryParse(Wire.ScalarText(p), NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
        {
            double unix = t.ToUnixTimeSeconds();
            return JsonValue.Create(n >= 1.5e9 ? unix : unix - ReferenceOffset);
        }
        return JsonValue.Create(t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
    }
}
