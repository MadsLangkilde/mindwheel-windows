using System.Text.Json.Nodes;
using MindWheel.Client.Json;

namespace MindWheel.Client.Protocol;

/// <summary>One JSON text frame of the protocol (remote-api.md, Messages). Requests travel both ways on a desktop.</summary>
public abstract record RemoteMessage
{
    public sealed record Request(string Id, string Method, JsonObject Params) : RemoteMessage;
    public sealed record Response(string Id, JsonNode? Result) : RemoteMessage;
    public sealed record Failure(string Id, string Code, string Message) : RemoteMessage;
    public sealed record Event(string Name, JsonObject Data) : RemoteMessage;

    public string Encode() => this switch
    {
        Request r => new JsonObject { ["id"] = r.Id, ["method"] = r.Method, ["params"] = r.Params.Clone() }.ToJsonString(),
        Response r => new JsonObject { ["id"] = r.Id, ["result"] = r.Result?.DeepClone() ?? new JsonObject() }.ToJsonString(),
        Failure f => new JsonObject { ["id"] = f.Id, ["error"] = new JsonObject { ["code"] = f.Code, ["message"] = f.Message } }.ToJsonString(),
        Event e => new JsonObject { ["event"] = e.Name, ["data"] = e.Data.Clone() }.ToJsonString(),
        _ => throw new InvalidOperationException(),
    };

    /// <summary>Null for anything that isn't one of the four shapes.</summary>
    public static RemoteMessage? Decode(string text)
    {
        var o = Wire.ParseObject(text);
        if (o is null) return null;
        if (o.Str("event") is { } name) return new Event(name, o.Obj("data") ?? new JsonObject());
        var id = o.Text("id");
        if (id is null) return null;
        if (o.Str("method") is { } method) return new Request(id, method, o.Obj("params") ?? new JsonObject());
        if (o.Obj("error") is { } e) return new Failure(id, e.Str("code") ?? "error", e.Str("message") ?? "");
        o.TryGetPropertyValue("result", out var result);
        return new Response(id, result?.DeepClone());
    }
}

public static class ErrorCodes
{
    public const string Unauthorized = "unauthorized";
    public const string BadCode = "bad_code";
    public const string BadParams = "bad_params";
    public const string NotFound = "not_found";
    public const string UnknownMethod = "unknown_method";
    public const string Failed = "failed";
    /// <summary>engine-host.md: a platform service the shell can't give right now.</summary>
    public const string Unavailable = "unavailable";
    /// <summary>A usage limit is reached: keep the text and send it later.</summary>
    public const string Limited = "limited";
    public const string Forbidden = "forbidden";
    /// <summary><c>folders.clone</c>: the server wants a sign-in.</summary>
    public const string SignIn = "sign_in";
    /// <summary>Local only: no answer in time.</summary>
    public const string Timeout = "timeout";
    /// <summary>Local only: no connection.</summary>
    public const string Offline = "offline";
}

public sealed class RemoteException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
    public bool IsUnknownMethod => Code == ErrorCodes.UnknownMethod;
    public bool IsUnauthorized => Code == ErrorCodes.Unauthorized;
    public bool IsOffline => Code is ErrorCodes.Offline or ErrorCodes.Timeout;
    public bool IsLimited => Code == ErrorCodes.Limited;
}

public static class Messages
{
    public const string Offline = "Can't reach MindWheel's engine right now.";

    /// <summary>A sentence for the user about what went wrong.</summary>
    public static string UserMessage(this Exception e) => e switch
    {
        RemoteException { IsUnknownMethod: true } => "MindWheel's engine doesn't know this yet. Update MindWheel.",
        RemoteException { Code: ErrorCodes.Offline } r => string.IsNullOrWhiteSpace(r.Message) ? Offline : r.Message,
        RemoteException { Code: ErrorCodes.Timeout } => "MindWheel's engine didn't answer in time. Try again.",
        RemoteException { Code: ErrorCodes.Unavailable } r => string.IsNullOrWhiteSpace(r.Message) ? "This isn't available on Windows yet." : r.Message,
        RemoteException r => string.IsNullOrWhiteSpace(r.Message) ? $"MindWheel's engine said no ({r.Code})." : r.Message,
        OperationCanceledException => "Cancelled.",
        _ => string.IsNullOrWhiteSpace(e.Message) ? "Something went wrong." : e.Message,
    };
}
