using DynamicNotch.NotchLink.Protocol;

namespace DynamicNotch.NotchLink;

/// <summary>
/// Where a file transfer stands on this PC (Phase 7, protocol.md §8). Outgoing: preparing (hashing, making the preview)
/// → offered (waiting for the phone's accepted) → transferring → done. Incoming: transferring (accepted, bytes arriving)
/// → done. Either can end failed or cancelled.
/// </summary>
public static class TransferStates
{
    public const string Preparing = "preparing", Offered = "offered", Transferring = "transferring";
    public const string Done = "done", Failed = "failed", Cancelled = "cancelled";

    public static bool IsFinal(string state) => state is Done or Failed or Cancelled;
}

/// <summary>What a bubble shows about its file: state, progress, where the file is, and the preview.</summary>
public sealed record TransferInfo(string State, long Bytes, long Size, string? Reason, string? Path, byte[]? Thumb,
    int? Width, int? Height, long? DurationMs)
{
    public double Fraction => State == TransferStates.Done ? 1 : Size > 0 ? Math.Clamp((double)Bytes / Size, 0, 1) : 0;
    public bool IsActive => !TransferStates.IsFinal(State);
}

/// <summary>A transfer changed: (phone, fileId, direction, new info). For the Phone page.</summary>
public sealed record TransferUpdate(string DeviceId, string FileId, bool Outgoing, TransferInfo Info);

/// <summary>One row of the transfers table (ChatStore): a file going to or coming from a phone.</summary>
public sealed class FileTransfer
{
    public string FileId { get; init; } = "";
    /// <summary>The file_offer envelope's id (and ts): resent unchanged, and the receiver's de-duplication key.</summary>
    public string OfferId { get; init; } = "";
    public long OfferTs { get; init; }
    public string DeviceId { get; init; } = "";
    public bool Outgoing { get; init; }
    public string Name { get; init; } = "";
    public long Size { get; set; }
    public string? Mime { get; init; }
    public string? Sha256 { get; set; }
    public byte[]? Thumb { get; set; }
    public int? Width { get; set; }
    public int? Height { get; set; }
    public long? DurationMs { get; set; }
    /// <summary>Outgoing: the source file. Incoming: the partial file, then the saved file once done.</summary>
    public string? Path { get; set; }
    /// <summary>Outgoing: the source's last-write time (UTC ticks) when hashed, so a changed file isn't sent.</summary>
    public long? Stamp { get; set; }
    public long Bytes { get; set; }
    public string State { get; set; } = TransferStates.Preparing;
    public string? Reason { get; set; }
    public long CreatedAt { get; init; }
    public bool OfferDelivered { get; set; }

    public TransferInfo ToInfo() => new(State, Bytes, Size, Reason, Path, Thumb, Width, Height, DurationMs);

    /// <summary>The file_offer to (re)send, with its original id and ts.</summary>
    public Envelope ToOffer() => Envelope.Create(MessageTypes.FileOffer, new FileOfferPayload
    {
        FileId = FileId, Name = Name, Size = Size, Mime = Mime, Sha256 = Sha256,
        Thumb = Thumb is { Length: > 0 } ? Convert.ToBase64String(Thumb) : null, Width = Width, Height = Height, DurationMs = DurationMs,
    }, OfferId, OfferTs);
}
