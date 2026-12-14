using System.Globalization;
using System.Text.Json.Nodes;
using MindWheel.Client.Json;
using MindWheel.Client.Rpc;

namespace MindWheel.Client.Actions;

public enum ActionStatus { Done, NeedsConfirmation, Failed, Cancelled }

/// <summary>The answer of <c>action.run</c>, <c>action.confirm</c> and <c>action.cancel</c>.</summary>
public sealed record ActionOutcome(ActionStatus Status, string Speech, JsonObject Data, string? Token = null, JsonNode? RawData = null)
{
    public bool Ok => Status == ActionStatus.Done;

    public static ActionOutcome Parse(JsonObject o)
    {
        var status = o.Str("status") switch
        {
            "done" => ActionStatus.Done,
            "needs_confirmation" => ActionStatus.NeedsConfirmation,
            "cancelled" => ActionStatus.Cancelled,
            _ => ActionStatus.Failed,
        };
        o.TryGetPropertyValue("data", out var raw);
        return new ActionOutcome(status, o.Str("speech") ?? "", o.Obj("data")?.Clone() ?? new JsonObject(), o.Str("token"), raw?.DeepClone());
    }
}

/// <summary>
/// Runs an action through the engine's action layer. When it asks for confirmation, <c>ask</c> gets the question (a
/// dialog, or the voice screen) and the yes or no becomes <c>action.confirm</c> or <c>action.cancel</c>.
/// </summary>
public sealed class ActionRunner(IRpc rpc, Func<string, Task<bool>> ask)
{
    public async Task<ActionOutcome> RunAsync(string name, JsonObject? @params = null, bool voice = false, CancellationToken ct = default)
    {
        var p = Wire.Of(("name", name), ("params", @params ?? new JsonObject()), ("voice", voice ? true : null));
        var first = ActionOutcome.Parse(await rpc.CallAsync("action.run", p, null, ct).ConfigureAwait(false));
        if (first.Status != ActionStatus.NeedsConfirmation) return first;
        if (first.Token is null) return first with { Status = ActionStatus.Failed };
        if (await ask(first.Speech).ConfigureAwait(false))
            return ActionOutcome.Parse(await rpc.CallAsync("action.confirm", Wire.Of(("token", first.Token)), null, ct).ConfigureAwait(false));
        try
        {
            await rpc.CallAsync("action.cancel", Wire.Of(("token", first.Token)), null, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The token expires by itself after two minutes.
        }
        return new ActionOutcome(ActionStatus.Cancelled, "Cancelled.", new JsonObject());
    }
}

public enum ParamType { String, Integer, Number, Boolean, Strings }

/// <summary>One parameter of an action, from the JSON schema in <c>actions.list</c>.</summary>
public sealed record ActionParamSpec(string Name, ParamType Type, string About, bool Required, IReadOnlyList<string> Choices)
{
    public string Label => Wire.Humanize(Name);

    public static ActionParamSpec Parse(string name, JsonObject? schema, bool required)
    {
        var type = schema.Str("type") switch
        {
            "integer" => ParamType.Integer,
            "number" => ParamType.Number,
            "boolean" => ParamType.Boolean,
            "array" => ParamType.Strings,
            _ => ParamType.String,
        };
        var choices = schema.Arr("enum").Select(Wire.ScalarText).OfType<string>().ToList();
        return new ActionParamSpec(name, type, schema.Str("description") ?? "", required, choices);
    }
}

/// <summary>One action of <c>actions.list</c>.</summary>
public sealed record ActionInfo(string Name, string About, string Risk, string Area, IReadOnlyList<ActionParamSpec> Params)
{
    public string Title => Wire.Humanize(Name.Replace('.', ' '));
    public bool IsRisky => Risk is "destructive" or "external";

    public bool Matches(string query)
    {
        var q = query.Trim();
        if (q.Length == 0) return true;
        return new[] { Name, Title, About, Area }.Any(s => s.Contains(q, StringComparison.OrdinalIgnoreCase));
    }

    public static ActionInfo? Parse(JsonObject o)
    {
        var name = o.Str("name");
        if (string.IsNullOrWhiteSpace(name)) return null;
        var input = o.Obj("input");
        var required = input.Strings("required").ToHashSet();
        var props = input.Obj("properties");
        var ps = props is null
            ? []
            : props.Select(kv => ActionParamSpec.Parse(kv.Key, kv.Value as JsonObject, required.Contains(kv.Key)))
                .OrderBy(p => !p.Required).ThenBy(p => p.Name == "scope").ToList();
        return new ActionInfo(name, o.Str("about") ?? "", o.Str("risk") ?? "read", o.Str("area") ?? "General", ps);
    }
}

/// <summary>The action catalog from <c>actions.list</c>, grouped by area in the engine's order. Never hard-coded.</summary>
public sealed class ActionCatalog
{
    public ActionCatalog(IReadOnlyList<string> areas, IReadOnlyList<ActionInfo> actions, bool confirmsRisky = true)
    {
        Areas = areas;
        Actions = actions;
        ConfirmsRisky = confirmsRisky;
    }

    public IReadOnlyList<string> Areas { get; }
    public IReadOnlyList<ActionInfo> Actions { get; }
    public bool ConfirmsRisky { get; }

    public static ActionCatalog Parse(JsonObject r) =>
        new(r.Strings("areas"), r.Objects("actions").Select(ActionInfo.Parse).OfType<ActionInfo>().ToList(), r.Bool("confirmsRisky") ?? true);

    public static async Task<ActionCatalog> LoadAsync(IRpc rpc, CancellationToken ct = default) =>
        Parse(await rpc.CallAsync("actions.list", null, null, ct).ConfigureAwait(false));

    public ActionInfo? Find(string name) => Actions.FirstOrDefault(a => a.Name == name);

    public IReadOnlyList<(string Area, IReadOnlyList<ActionInfo> Actions)> Grouped(string query = "")
    {
        var order = Areas.ToList();
        return Actions.Where(a => a.Matches(query))
            .GroupBy(a => a.Area)
            .OrderBy(g => order.IndexOf(g.Key) is var i && i < 0 ? int.MaxValue : i)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, (IReadOnlyList<ActionInfo>)g.OrderBy(a => a.Name, StringComparer.Ordinal).ToList()))
            .ToList();
    }
}

/// <summary>
/// A form for an action's parameters: values are kept as the text the user typed (booleans as "true"/"false", lists
/// one item per line or comma) and turned into typed JSON only when it runs.
/// </summary>
public static class ActionForm
{
    public static Dictionary<string, string> Initial(IEnumerable<ActionParamSpec> ps, IReadOnlyDictionary<string, string>? defaults = null) =>
        ps.ToDictionary(p => p.Name, p => defaults is not null && defaults.TryGetValue(p.Name, out var d) ? d : p.Type == ParamType.Boolean && p.Required ? "false" : "");

    public static Dictionary<string, string> Problems(IEnumerable<ActionParamSpec> ps, IReadOnlyDictionary<string, string> values)
    {
        var problems = new Dictionary<string, string>();
        foreach (var p in ps)
        {
            var v = values.TryGetValue(p.Name, out var raw) ? raw.Trim() : "";
            if (v.Length == 0)
            {
                if (p.Required && p.Type != ParamType.Boolean) problems[p.Name] = "Needed";
                continue;
            }
            switch (p.Type)
            {
                case ParamType.Integer when !long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out _):
                    problems[p.Name] = "A whole number";
                    break;
                case ParamType.Number when !TryNumber(v, out _):
                    problems[p.Name] = "A number";
                    break;
                case ParamType.String when p.Choices.Count > 0 && !p.Choices.Contains(v):
                    problems[p.Name] = "One of " + string.Join(", ", p.Choices);
                    break;
            }
        }
        return problems;
    }

    public static JsonObject ToParams(IEnumerable<ActionParamSpec> ps, IReadOnlyDictionary<string, string> values)
    {
        var o = new JsonObject();
        foreach (var p in ps)
        {
            var v = values.TryGetValue(p.Name, out var raw) ? raw.Trim() : "";
            if (v.Length == 0) continue;
            switch (p.Type)
            {
                case ParamType.String:
                    o[p.Name] = v;
                    break;
                case ParamType.Integer when long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l):
                    o[p.Name] = l;
                    break;
                case ParamType.Number when TryNumber(v, out var d):
                    o[p.Name] = d;
                    break;
                case ParamType.Boolean:
                    o[p.Name] = v == "true";
                    break;
                case ParamType.Strings:
                    o[p.Name] = new JsonArray(SplitList(v).Select(s => (JsonNode)JsonValue.Create(s)).ToArray());
                    break;
            }
        }
        return o;
    }

    public static IReadOnlyList<string> SplitList(string v) =>
        v.Split(['\n', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static bool TryNumber(string v, out double d) =>
        double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
}
