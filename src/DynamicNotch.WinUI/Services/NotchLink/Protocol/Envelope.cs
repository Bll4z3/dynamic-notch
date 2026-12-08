using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicNotch.NotchLink.Protocol;

/// <summary>
/// The wrapper around every Notch Link WebSocket message (docs/protocol.md §4):
/// <c>{ "v": 1, "type": "...", "id": "&lt;uuid&gt;", "ts": &lt;unix ms&gt;, "payload": { ... } }</c>.
/// The payload stays a raw <see cref="JsonElement"/> until the type is known; read it with <see cref="PayloadAs{T}"/>.
/// </summary>
public sealed class Envelope
{
    [JsonPropertyName("v")] public int V { get; set; }
    [JsonPropertyName("type")] public string Type { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("ts")] public long Ts { get; set; }
    [JsonPropertyName("payload")] public JsonElement Payload { get; set; }

    public T? PayloadAs<T>() =>
        Payload.ValueKind == JsonValueKind.Object ? Payload.Deserialize<T>(ProtocolJson.Options) : default;

    /// <summary>A new envelope from this side, with a fresh id and the current time.</summary>
    public static Envelope Create(string type, object payload) =>
        Create(type, payload, Guid.NewGuid().ToString(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    /// <summary>An envelope with a given id and ts: a queued message resent after a reconnect keeps both (§9).</summary>
    public static Envelope Create(string type, object payload, string id, long ts) => new()
    {
        V = ProtocolInfo.Version,
        Type = type,
        Id = id,
        Ts = ts,
        Payload = JsonSerializer.SerializeToElement(payload, payload.GetType(), ProtocolJson.Options),
    };

    public string ToJson() => JsonSerializer.Serialize(this, ProtocolJson.Options);

    /// <summary>Parses one frame. Returns null (with a reason) if it isn't a well-formed envelope.</summary>
    public static Envelope? TryParse(string json, out string? error)
    {
        error = null;
        Envelope? e;
        try { e = JsonSerializer.Deserialize<Envelope>(json, ProtocolJson.Options); }
        catch (JsonException) { error = "Not valid JSON"; return null; }
        if (e == null) { error = "Empty message"; return null; }
        if (e.V < 1) { error = "Missing or bad \"v\""; return null; }
        if (string.IsNullOrWhiteSpace(e.Type)) { error = "Missing \"type\""; return null; }
        if (string.IsNullOrWhiteSpace(e.Id)) { error = "Missing \"id\""; return null; }
        if (e.Payload.ValueKind != JsonValueKind.Object) { error = "\"payload\" must be an object"; return null; }
        return e;
    }
}

public static class ProtocolInfo
{
    /// <summary>The protocol versions this build speaks (docs/protocol.md §10).</summary>
    public const int Version = 1, MinVersion = 1;
    public const int Port = 52525;
    public const string ServiceType = "_notchlink._tcp";
    public const int MaxFrameBytes = 1024 * 1024;
    public static readonly TimeSpan HandshakeTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(25);
    public static readonly TimeSpan DeadAfter = TimeSpan.FromSeconds(60);
    /// <summary>How long the notch waits for Allow / Deny on a pairing request (§7).</summary>
    public static readonly TimeSpan PairApprovalTimeout = TimeSpan.FromSeconds(60);
}

public static class ProtocolJson
{
    /// <summary>camelCase names, nulls left out, unknown fields ignored (the protocol's rules).</summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = false,
    };
}
