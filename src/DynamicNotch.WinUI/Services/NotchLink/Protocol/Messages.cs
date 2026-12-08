namespace DynamicNotch.NotchLink.Protocol;

// The message types and their payloads, exactly as docs/protocol.md §5 defines them. Change the doc first.

public static class MessageTypes
{
    public const string Hello = "hello", HelloOk = "hello_ok";
    public const string PairRequest = "pair_request", PairResult = "pair_result";
    public const string Message = "message", Ack = "ack", Status = "status";
    public const string Ping = "ping", Pong = "pong", Error = "error";
    public const string FileOffer = "file_offer", FileProgress = "file_progress", Unpair = "unpair";
    public const string Typing = "typing";
}

public static class MessageKinds
{
    public const string Text = "text", Link = "link", File = "file";
}

public static class AckStates
{
    public const string Delivered = "delivered", Read = "read";
}

public static class FileStates
{
    public const string Accepted = "accepted", Transferring = "transferring", Done = "done", Failed = "failed", Cancelled = "cancelled";
}

public static class ErrorCodes
{
    public const string BadRequest = "bad_request", UnknownType = "unknown_type", UnsupportedVersion = "unsupported_version";
    public const string Unauthorized = "unauthorized", HandshakeTimeout = "handshake_timeout";
    public const string FileNotFound = "file_not_found", FileRejected = "file_rejected", Internal = "internal";
}

public static class PairFailReasons
{
    public const string CodeInvalid = "pair_code_invalid", CodeExpired = "pair_code_expired", Denied = "pair_denied";
    public const string Timeout = "pair_timeout", RateLimited = "rate_limited";
}

/// <summary>WebSocket close codes (docs/protocol.md §11).</summary>
public static class CloseCodes
{
    public const int Normal = 1000, GoingAway = 1001;
    public const int Unpaired = 4000, UnsupportedVersion = 4001, BadRequest = 4002, Unauthorized = 4003, Timeout = 4008, Replaced = 4009;
}

public sealed class HelloPayload
{
    public int? MinV { get; set; }
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string? Model { get; set; }
    public string? Platform { get; set; }
    public string? App { get; set; }
    /// <summary>Required from Phase 4 on. Never logged.</summary>
    public string? Token { get; set; }
}

public sealed class HelloOkPayload
{
    public string Re { get; set; } = "";
    public int V { get; set; }
    public string PcId { get; set; } = "";
    public string PcName { get; set; } = "";
    public string? App { get; set; }
    public int HeartbeatSec { get; set; }
}

public sealed class PairRequestPayload
{
    public string Code { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";
    public string? Model { get; set; }
    public string? Platform { get; set; }
    public string? App { get; set; }
}

public sealed class PairResultPayload
{
    public string Re { get; set; } = "";
    public bool Ok { get; set; }
    public string? Token { get; set; }
    public string? PcId { get; set; }
    public string? PcName { get; set; }
    public string? Reason { get; set; }
}

/// <summary>A chat item: <see cref="MessageKinds"/> text (Text), link (Url, Title, Text) or file (FileId, Name, Size, Mime).</summary>
public sealed class ChatMessagePayload
{
    public string Kind { get; set; } = "";
    public string? Text { get; set; }
    public string? Url { get; set; }
    public string? Title { get; set; }
    public string? FileId { get; set; }
    public string? Name { get; set; }
    public long? Size { get; set; }
    public string? Mime { get; set; }
}

public sealed class AckPayload
{
    public string State { get; set; } = "";
    public List<string> Ids { get; set; } = new();
}

public sealed class StatusPayload
{
    public int? Battery { get; set; }
    public bool? Charging { get; set; }
}

public sealed class EmptyPayload { }

public sealed class PongPayload
{
    public string Re { get; set; } = "";
}

public sealed class ErrorPayload
{
    public string? Re { get; set; }
    public string Code { get; set; } = "";
    public string? Message { get; set; }
    public bool Fatal { get; set; }
    /// <summary>Only with unsupported_version: the range this side speaks.</summary>
    public VersionRange? Supported { get; set; }
}

public sealed class VersionRange
{
    public int Min { get; set; }
    public int Max { get; set; }
}

public static class FileFailReasons
{
    public const string HashMismatch = "hash_mismatch", NoSpace = "no_space", IoError = "io_error", Expired = "expired";
}

public sealed class FileOfferPayload
{
    public string FileId { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string? Mime { get; set; }
    public string? Sha256 { get; set; }
    /// <summary>Optional base64 JPEG preview (images and videos): longest side ≤ 256 px, ≤ 32 KiB decoded.</summary>
    public string? Thumb { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long? DurationMs { get; set; }
}

public sealed class FileProgressPayload
{
    public string FileId { get; set; } = "";
    public string State { get; set; } = "";
    public long? Bytes { get; set; }
    public long? Size { get; set; }
    public string? Reason { get; set; }
}

public sealed class UnpairPayload
{
    public string DeviceId { get; set; } = "";
    public string? Reason { get; set; }
}

/// <summary>The user is typing in the chat (true) or stopped (false). Optional, never queued or acked (protocol.md §5).</summary>
public sealed class TypingPayload
{
    public bool Active { get; set; }
}
