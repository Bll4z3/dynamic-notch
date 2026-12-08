using System.Buffers;
using System.Security.Cryptography;
using DynamicNotch.NotchLink.Protocol;
using DynamicNotch.Services;
using Microsoft.AspNetCore.Http;

namespace DynamicNotch.NotchLink;

/// <summary>What <see cref="FileTransfers"/> needs from the running server: reach a phone, and deliver a queued message.</summary>
internal interface ITransferLink
{
    Task<bool> SendToAsync(string deviceId, Envelope e);
    Task<bool> DeliverAsync(ChatMessage m);
}

/// <summary>
/// Notch Link file transfer on the PC (docs/protocol.md §8). Files go both ways, but the phone always makes the HTTP
/// requests: it downloads what the PC offers (GET with Range) and uploads what it offers (PUT ?offset=N). The PC
/// keeps every transfer in the transfers table (ChatStore), so they survive restarts; partial uploads sit in
/// Downloads\Notch Link\.partial and move next to it, under their own name, once the SHA-256 matches. Files are
/// streamed through small buffers, never loaded whole. Thread-safe: sessions, HTTP requests and the UI call in from
/// any thread. Events are raised on worker threads.
/// </summary>
public sealed class FileTransfers : IDisposable
{
    public const string OffsetHeader = "Notchlink-Offset";
    public static readonly TimeSpan Expiry = TimeSpan.FromHours(24);
    private const int BufferSize = 256 * 1024;
    private const long SpaceMargin = 64L * 1024 * 1024; // keep this much free on the disk after a file
    private const int WireProgressMs = 500, UiProgressMs = 100, PersistMs = 2000;

    private readonly ChatStore _chat;
    private readonly string? _folderOverride;
    private readonly object _gate = new();
    private readonly Dictionary<string, Live> _live = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Timer _sweep;
    private volatile bool _disposed;

    /// <summary>Set by the server while it runs; null while Notch Link is off (transfers then wait).</summary>
    internal ITransferLink? Link { get; set; }

    /// <summary>A transfer moved on (state or progress; progress at most ~10 times a second). Worker thread.</summary>
    public event Action<TransferUpdate>? Changed;
    /// <summary>A file from a phone was saved (its <see cref="FileTransfer.Path"/> is the final file). Worker thread.</summary>
    public event Action<FileTransfer>? Received;
    /// <summary>Outgoing messages moved to a new state outside an ack (a prepared file: pending_file → queued). Worker thread.</summary>
    public event Action<string, IReadOnlyList<string>, string>? MessageStateChanged;

    /// <param name="downloadsFolder">Where received files go (default: Downloads\Notch Link).</param>
    public FileTransfers(ChatStore chat, string? downloadsFolder = null)
    {
        _chat = chat;
        _folderOverride = downloadsFolder;
        _sweep = new Timer(_ => Sweep(), null, TimeSpan.FromSeconds(5), TimeSpan.FromHours(1));
    }

    /// <summary>Downloads\Notch Link (made on first use).</summary>
    public string Folder => _folderOverride ?? Path.Combine(
        DownloadWatcherService.KnownDownloadsFolder() ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        "Notch Link");

    private string PartialFolder
    {
        get
        {
            var dir = Path.Combine(Folder, ".partial");
            if (!Directory.Exists(dir))
            {
                var info = Directory.CreateDirectory(dir);
                try { info.Attributes |= FileAttributes.Hidden; } catch { }
            }
            return dir;
        }
    }

    // ── Sending (PC → phone) ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Stores a file to send (message pending_file + transfer preparing) and starts preparing it in the background:
    /// SHA-256, preview, then it's queued and offered. Null if the file is gone.
    /// </summary>
    public ChatMessage? Queue(string deviceId, string path, string mime)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return null;
        var m = ChatMessage.ComposeFile(deviceId, fi.FullName, fi.Length, string.IsNullOrWhiteSpace(mime) ? "application/octet-stream" : mime);
        var t = new FileTransfer
        {
            FileId = m.FileId!, OfferId = Guid.NewGuid().ToString(), OfferTs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            DeviceId = deviceId, Outgoing = true, Name = m.FileName!, Size = fi.Length, Mime = m.Mime, Path = fi.FullName,
            State = TransferStates.Preparing, CreatedAt = Now(),
        };
        var stored = _chat.InsertOutgoingFile(m, t);
        NotchLinkLog.Info($"Queued \"{t.Name}\" ({t.Size} bytes) for {deviceId}");
        _ = Task.Run(() => PrepareAsync(stored, t));
        return stored;
    }

    /// <summary>Hashes the file and makes its preview, then queues the message and offers the file if the phone is connected.</summary>
    private async Task PrepareAsync(ChatMessage m, FileTransfer t)
    {
        try
        {
            var fi = new FileInfo(t.Path!);
            if (!fi.Exists) { Fail(t, FileFailReasons.IoError, "the file is gone"); return; }
            if (fi.Length != t.Size)
            {
                t.Size = fi.Length;
                _chat.SetOutgoingFileSize(t.DeviceId, m.Id, t.Size);
            }
            long stamp = fi.LastWriteTimeUtc.Ticks;
            string hash = await HashFileAsync(t.Path!, _shutdown.Token);
            if (new FileInfo(t.Path!).LastWriteTimeUtc.Ticks != stamp) { Fail(t, FileFailReasons.IoError, "the file changed while it was read"); return; }
            var preview = await FilePreviews.CreateAsync(t.Path!, t.Mime);
            var current = _chat.GetTransfer(t.DeviceId, true, t.FileId);
            if (current == null || current.State != TransferStates.Preparing) return; // cancelled meanwhile
            t.Sha256 = hash;
            t.Stamp = stamp;
            if (preview != null) { t.Thumb = preview.Jpeg; t.Width = preview.Width; t.Height = preview.Height; t.DurationMs = preview.DurationMs; }
            t.State = TransferStates.Offered;
            _chat.UpdateTransfer(t);
            _chat.SetOutgoingState(t.DeviceId, m.Id, ChatStates.Queued);
            m.State = ChatStates.Queued;
            Raise(t);
            MessageStateChanged?.Invoke(t.DeviceId, new[] { m.Id }, ChatStates.Queued);
            NotchLinkLog.Info($"Prepared \"{t.Name}\": sha256 {hash[..12]}…, preview {(preview == null ? "none" : $"{preview.Jpeg.Length} bytes")}");
            if (Link is { } link) await link.DeliverAsync(m);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            NotchLinkLog.Error($"Preparing \"{t.Name}\"", ex);
            Fail(t, FileFailReasons.IoError, ex.Message);
        }
    }

    /// <summary>The offer to send just before a file message (null if it's already been delivered or there's no transfer).</summary>
    internal Envelope? OfferFor(ChatMessage m)
    {
        if (m.Kind != MessageKinds.File || m.FileId == null) return null;
        var t = _chat.GetTransfer(m.DeviceId, true, m.FileId);
        if (t == null || t.OfferDelivered || t.Sha256 == null || TransferStates.IsFinal(t.State)) return null;
        return t.ToOffer();
    }

    /// <summary>Delivered acks from the phone: offers among them don't need resending.</summary>
    internal void OnAcked(string deviceId, IReadOnlyList<string> ids)
    {
        try { _chat.MarkOffersDelivered(deviceId, ids); }
        catch (Exception ex) { NotchLinkLog.Error("Storing offer acks", ex); }
    }

    /// <summary>
    /// After an app restart: files whose prepare was interrupted (and Phase 5's never-sent drops) are prepared now, and
    /// transfers past 24 h expire.
    /// </summary>
    public void ResumePending()
    {
        try
        {
            foreach (var m in _chat.PendingFiles())
            {
                if (m.FileId == null) continue;
                var t = _chat.GetTransfer(m.DeviceId, true, m.FileId);
                if (t == null)
                {
                    // A Phase 5 drop: it never had a transfer.
                    var fi = m.FilePath != null ? new FileInfo(m.FilePath) : null;
                    t = new FileTransfer
                    {
                        FileId = m.FileId, OfferId = Guid.NewGuid().ToString(), OfferTs = m.Ts, DeviceId = m.DeviceId, Outgoing = true,
                        Name = m.FileName ?? "file", Size = fi is { Exists: true } ? fi.Length : m.FileSize ?? 0, Mime = m.Mime,
                        Path = m.FilePath, State = TransferStates.Preparing, CreatedAt = Now(),
                    };
                    _chat.InsertTransfer(t);
                    if (fi is not { Exists: true }) { Fail(t, FileFailReasons.IoError, "the file is gone"); continue; }
                }
                if (t.State != TransferStates.Preparing) continue;
                var msg = m;
                var tr = t;
                _ = Task.Run(() => PrepareAsync(msg, tr));
            }
        }
        catch (Exception ex) { NotchLinkLog.Error("Resuming pending files", ex); }
        Sweep();
    }

    // ── Receiving (phone → PC) ────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A file_offer from a phone: stored, acked delivered and accepted (with the bytes already here), or refused when the
    /// disk is too full. A resend is acked again and answered with where the transfer stands.
    /// </summary>
    internal async Task OnOfferAsync(string deviceId, Envelope e, FileOfferPayload f, Func<Envelope, Task<bool>> reply)
    {
        if (!IsSafeId(f.FileId) || f.Size < 0 || string.IsNullOrWhiteSpace(f.Name))
        {
            await reply(Error(ErrorCodes.BadRequest, "file_offer needs a fileId (UUID), a name and a size", e.Id));
            return;
        }
        var existing = _chat.FindIncomingOffer(deviceId, e.Id) ?? _chat.GetTransfer(deviceId, false, f.FileId);
        if (existing != null)
        {
            await reply(Ack(e.Id));
            await AnswerStateAsync(existing, reply);
            return;
        }

        var t = new FileTransfer
        {
            FileId = f.FileId, OfferId = e.Id, OfferTs = e.Ts > 0 ? e.Ts : Now(), DeviceId = deviceId, Outgoing = false,
            Name = SafeName(f.Name), Size = f.Size, Mime = f.Mime, Sha256 = f.Sha256?.ToLowerInvariant(), Thumb = FilePreviews.FromBase64(f.Thumb),
            Width = f.Width is > 0 and < 100_000 ? f.Width : null, Height = f.Height is > 0 and < 100_000 ? f.Height : null,
            DurationMs = f.DurationMs is > 0 ? f.DurationMs : null, State = TransferStates.Transferring, CreatedAt = Now(),
        };
        string? why = null;
        try
        {
            t.Path = Path.Combine(PartialFolder, f.FileId + ".partial");
            if (!HasSpaceFor(t.Size)) why = FileFailReasons.NoSpace;
        }
        catch (Exception ex) { NotchLinkLog.Error("Making the Notch Link downloads folder", ex); why = FileFailReasons.IoError; }
        if (why != null) { t.State = TransferStates.Failed; t.Reason = why; }
        try { _chat.InsertTransfer(t); }
        catch (Exception ex)
        {
            NotchLinkLog.Error($"Storing file offer {e.Id}", ex);
            await reply(Error(ErrorCodes.Internal, "Couldn't store the offer", e.Id)); // no ack: the phone offers again later
            return;
        }
        await reply(Ack(e.Id));
        Raise(t);
        if (why != null)
        {
            NotchLinkLog.Warn($"Refused \"{t.Name}\" ({t.Size} bytes) from {deviceId}: {why}");
            await reply(Error(ErrorCodes.FileRejected, why == FileFailReasons.NoSpace ? "Not enough free space on the PC" : "Can't save files on the PC", e.Id));
            await reply(Progress(t, FileStates.Failed, t.Bytes, why));
            return;
        }
        NotchLinkLog.Info($"Accepting \"{t.Name}\" ({t.Size} bytes) from {deviceId}");
        await reply(Progress(t, FileStates.Accepted, 0));
        if (t.Size == 0) await FinishIncomingAsync(t, LiveFor(t));
    }

    /// <summary>Tells the phone where a transfer it offered stands (after a resend or a reconnect).</summary>
    private async Task AnswerStateAsync(FileTransfer t, Func<Envelope, Task<bool>> reply)
    {
        switch (t.State)
        {
            case TransferStates.Transferring: await reply(Progress(t, FileStates.Accepted, PartialLength(t))); break;
            case TransferStates.Done: await reply(Progress(t, FileStates.Done, t.Size)); break;
            case TransferStates.Failed: await reply(Progress(t, FileStates.Failed, t.Bytes, t.Reason ?? FileFailReasons.IoError)); break;
            case TransferStates.Cancelled: await reply(Progress(t, FileStates.Cancelled, t.Bytes)); break;
        }
    }

    /// <summary>
    /// Right after hello_ok: the receiver re-sends accepted for every unfinished transfer from that phone (protocol.md
    /// §8), so an accepted lost in a drop can't leave a transfer stuck.
    /// </summary>
    internal async Task OnConnectedAsync(string deviceId, Func<Envelope, Task<bool>> send)
    {
        foreach (var t in _chat.ActiveTransfers().Where(x => x.DeviceId == deviceId && !x.Outgoing && x.State == TransferStates.Transferring))
            if (!await send(Progress(t, FileStates.Accepted, PartialLength(t)))) return;
    }

    // ── Progress from the phone ───────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// file_progress from a phone. For a file the PC sends, the phone is the receiver: accepted / transferring / done /
    /// failed / cancelled. For a file the phone sends, it can only give up: failed / cancelled.
    /// </summary>
    internal async Task OnProgressAsync(string deviceId, FileProgressPayload p, Func<Envelope, Task<bool>> reply)
    {
        if (string.IsNullOrEmpty(p.FileId)) return;
        var outgoing = _chat.GetTransfer(deviceId, true, p.FileId);
        var t = p.State is FileStates.Failed or FileStates.Cancelled ? outgoing ?? _chat.GetTransfer(deviceId, false, p.FileId) : outgoing;
        if (t == null)
        {
            await reply(Error(ErrorCodes.FileNotFound, "Unknown fileId", null));
            return;
        }
        if (TransferStates.IsFinal(t.State)) return;
        switch (p.State)
        {
            case FileStates.Accepted:
            case FileStates.Transferring:
                if (t.State == TransferStates.Preparing) return;
                t.State = TransferStates.Transferring;
                long bytes = Math.Clamp(p.Bytes ?? 0, 0, t.Size);
                bool first = p.State == FileStates.Accepted;
                Report(t, LiveFor(t), bytes, force: first);
                break;
            case FileStates.Done:
                t.State = TransferStates.Done;
                t.Bytes = t.Size;
                _chat.UpdateTransfer(t);
                Forget(t);
                Raise(t);
                NotchLinkLog.Info($"\"{t.Name}\" arrived on {deviceId}");
                break;
            case FileStates.Failed:
                End(t, TransferStates.Failed, p.Reason ?? FileFailReasons.IoError);
                NotchLinkLog.Warn($"\"{t.Name}\" failed on the phone: {p.Reason}");
                break;
            case FileStates.Cancelled:
                End(t, TransferStates.Cancelled, null);
                NotchLinkLog.Info($"\"{t.Name}\" cancelled on the phone");
                break;
        }
    }

    // ── Cancel ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The user cancelled a transfer on the PC: both sides drop it (the phone now, or via 410 when it tries).</summary>
    public async Task CancelAsync(string deviceId, string fileId, bool outgoing)
    {
        var t = _chat.GetTransfer(deviceId, outgoing, fileId);
        if (t == null || TransferStates.IsFinal(t.State)) return;
        End(t, TransferStates.Cancelled, null);
        NotchLinkLog.Info($"Cancelled \"{t.Name}\" on the PC");
        if (Link is { } link) await link.SendToAsync(deviceId, Progress(t, FileStates.Cancelled, t.Bytes));
    }

    // ── HTTP (protocol.md §8) ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>GET / HEAD /files/{fileId}: a file the PC offered to this phone. Range: bytes=N- (or N-M) resumes.</summary>
    internal async Task HandleDownloadAsync(HttpContext ctx, string deviceId, string fileId, bool head)
    {
        var t = _chat.GetTransfer(deviceId, true, fileId);
        if (t == null) { ctx.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        if (t.State is not (TransferStates.Offered or TransferStates.Transferring)) { ctx.Response.StatusCode = StatusCodes.Status410Gone; return; }
        var fi = new FileInfo(t.Path ?? "");
        if (!fi.Exists || fi.Length != t.Size || (t.Stamp is { } stamp && fi.LastWriteTimeUtc.Ticks != stamp))
        {
            NotchLinkLog.Warn($"\"{t.Name}\" changed or went away since it was offered");
            Fail(t, FileFailReasons.IoError, "the file changed or went away");
            if (Link is { } link) _ = link.SendToAsync(deviceId, Progress(t, FileStates.Failed, t.Bytes, FileFailReasons.IoError));
            ctx.Response.StatusCode = StatusCodes.Status410Gone;
            return;
        }

        long size = t.Size, from = 0, to = size - 1;
        bool partial = false;
        string? range = ctx.Request.Headers.Range;
        if (!string.IsNullOrEmpty(range) && TryParseRange(range, size, out from, out to, out bool satisfiable))
        {
            if (!satisfiable)
            {
                ctx.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                ctx.Response.Headers.ContentRange = $"bytes */{size}";
                return;
            }
            partial = true;
        }
        long length = size == 0 ? 0 : to - from + 1;
        ctx.Response.StatusCode = partial ? StatusCodes.Status206PartialContent : StatusCodes.Status200OK;
        ctx.Response.Headers.AcceptRanges = "bytes";
        ctx.Response.ContentType = string.IsNullOrWhiteSpace(t.Mime) ? "application/octet-stream" : t.Mime;
        ctx.Response.ContentLength = length;
        if (partial) ctx.Response.Headers.ContentRange = $"bytes {from}-{to}/{size}";
        if (head || length == 0) return;

        var live = LiveFor(t);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, live.Lifetime.Token, _shutdown.Token);
        NotchLinkLog.Info($"Sending \"{t.Name}\" to {deviceId} from byte {from}");
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long sent = 0;
        try
        {
            await using var fs = new FileStream(t.Path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            fs.Seek(from, SeekOrigin.Begin);
            while (sent < length)
            {
                int n = await fs.ReadAsync(buffer.AsMemory(0, (int)Math.Min(BufferSize, length - sent)), cts.Token);
                if (n == 0) break;
                await ctx.Response.Body.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                sent += n;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            NotchLinkLog.Info($"Sending \"{t.Name}\" to {deviceId} stopped after {from + sent} bytes ({(live.Lifetime.IsCancellationRequested ? "cancelled" : "connection dropped")})");
            ctx.Abort();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    /// <summary>HEAD /files/{fileId} for a file this phone is uploading: how much the PC has (Notchlink-Offset).</summary>
    internal bool TryHandleUploadHead(HttpContext ctx, string deviceId, string fileId)
    {
        var t = _chat.GetTransfer(deviceId, false, fileId);
        if (t == null) return false;
        if (t.State != TransferStates.Transferring) ctx.Response.StatusCode = StatusCodes.Status410Gone;
        else
        {
            ctx.Response.StatusCode = StatusCodes.Status200OK;
            ctx.Response.Headers[OffsetHeader] = PartialLength(t).ToString();
        }
        return true;
    }

    /// <summary>
    /// PUT /files/{fileId}?offset=N: bytes of a file the phone offered, written from N (which must be exactly what the
    /// PC has, else 409 with the right offset). A newer PUT for the same file takes over from an older one still
    /// hanging on a dead connection. When the last byte is in, the SHA-256 is checked and the file is saved.
    /// </summary>
    internal async Task HandleUploadAsync(HttpContext ctx, string deviceId, string fileId)
    {
        var t = _chat.GetTransfer(deviceId, false, fileId);
        if (t == null) { ctx.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        if (t.State != TransferStates.Transferring) { ctx.Response.StatusCode = StatusCodes.Status410Gone; return; }
        if (!long.TryParse(ctx.Request.Query["offset"], out long offset) || offset < 0) { ctx.Response.StatusCode = StatusCodes.Status400BadRequest; return; }

        var live = LiveFor(t);
        try { live.Upload?.Cancel(); } catch (ObjectDisposedException) { } // an older PUT stuck on a dropped connection
        try { await live.UploadLock.WaitAsync(ctx.RequestAborted); }
        catch (OperationCanceledException) { return; }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, live.Lifetime.Token, _shutdown.Token);
        live.Upload = cts;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long pos = offset;
        bool complete = false;
        try
        {
            t = _chat.GetTransfer(deviceId, false, fileId); // it may have been cancelled while this request waited
            if (t == null || t.State != TransferStates.Transferring) { ctx.Response.StatusCode = StatusCodes.Status410Gone; return; }
            long have = PartialLength(t);
            if (offset != have)
            {
                ctx.Response.StatusCode = StatusCodes.Status409Conflict;
                ctx.Response.Headers[OffsetHeader] = have.ToString();
                return;
            }
            if (ctx.Request.ContentLength is long declared && have + declared > t.Size)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                ctx.Response.Headers[OffsetHeader] = have.ToString();
                return;
            }
            if (!HasSpaceFor(t.Size - have))
            {
                ctx.Response.StatusCode = StatusCodes.Status507InsufficientStorage;
                Fail(t, FileFailReasons.NoSpace, "the disk is full");
                if (Link is { } link) _ = link.SendToAsync(deviceId, Progress(t, FileStates.Failed, have, FileFailReasons.NoSpace));
                return;
            }
            // Hash as the bytes arrive when this run has seen every byte so far; otherwise the file is re-read at the end.
            if (have == 0) { live.Hash?.Dispose(); live.Hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); live.HashedUpTo = 0; }
            else if (live.Hash != null && live.HashedUpTo != have) { live.Hash.Dispose(); live.Hash = null; }

            NotchLinkLog.Info($"Receiving \"{t.Name}\" from {deviceId} from byte {have}");
            await using (var fs = new FileStream(t.Path!, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read | FileShare.Delete, 1, FileOptions.Asynchronous))
            {
                fs.SetLength(have);
                fs.Seek(have, SeekOrigin.Begin);
                while (true)
                {
                    int n = await ctx.Request.Body.ReadAsync(buffer.AsMemory(0, BufferSize), cts.Token);
                    if (n == 0) break;
                    if (pos + n > t.Size)
                    {
                        await fs.FlushAsync(CancellationToken.None);
                        ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                        ctx.Response.Headers[OffsetHeader] = pos.ToString();
                        return;
                    }
                    await fs.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                    live.Hash?.AppendData(buffer, 0, n);
                    pos += n;
                    if (live.Hash != null) live.HashedUpTo = pos;
                    Report(t, live, pos);
                }
                await fs.FlushAsync(CancellationToken.None);
            }
            complete = pos == t.Size;
            Report(t, live, pos, force: true);
            ctx.Response.StatusCode = StatusCodes.Status204NoContent;
            ctx.Response.Headers[OffsetHeader] = pos.ToString();
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or BadHttpRequestException or Microsoft.AspNetCore.Connections.ConnectionResetException)
        {
            string why = live.Lifetime.IsCancellationRequested ? "cancelled" : ctx.RequestAborted.IsCancellationRequested ? "connection dropped" : "replaced by a newer request";
            NotchLinkLog.Info($"Receiving \"{t?.Name}\" from {deviceId} paused at {pos} bytes ({why})");
            if (t != null && !live.Lifetime.IsCancellationRequested) { t.Bytes = pos; Persist(t); Raise(t); }
            if (!ctx.RequestAborted.IsCancellationRequested) ctx.Abort();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (ReferenceEquals(live.Upload, cts)) live.Upload = null;
            live.UploadLock.Release();
        }
        if (complete && t != null)
        {
            await ctx.Response.CompleteAsync();
            await FinishIncomingAsync(t, live);
        }
    }

    /// <summary>All bytes are in: check the SHA-256, move the file to Downloads\Notch Link, tell the phone.</summary>
    private async Task FinishIncomingAsync(FileTransfer t, Live live)
    {
        if (Interlocked.Exchange(ref live.Finishing, 1) == 1) return; // a second, empty PUT at the end: already on it
        try
        {
            if (t.Size == 0 && !File.Exists(t.Path)) await File.WriteAllBytesAsync(t.Path!, Array.Empty<byte>());
            string? hash;
            if (live.Hash != null && live.HashedUpTo == t.Size) hash = Convert.ToHexString(live.Hash.GetHashAndReset()).ToLowerInvariant();
            else hash = t.Sha256 == null ? null : await HashFileAsync(t.Path!, _shutdown.Token);
            live.Hash?.Dispose();
            live.Hash = null;
            if (t.Sha256 != null && !string.Equals(hash, t.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                NotchLinkLog.Warn($"\"{t.Name}\": SHA-256 doesn't match, deleting it");
                End(t, TransferStates.Failed, FileFailReasons.HashMismatch);
                if (Link is { } l) await l.SendToAsync(t.DeviceId, Progress(t, FileStates.Failed, t.Size, FileFailReasons.HashMismatch));
                return;
            }
            if (t.Sha256 == null) NotchLinkLog.Warn($"\"{t.Name}\" came without a SHA-256; saved unchecked");
            string final = MoveToFolder(t.Path!, t.Name);
            t.Path = final;
            t.State = TransferStates.Done;
            t.Bytes = t.Size;
            _chat.UpdateTransfer(t);
            Forget(t);
            NotchLinkLog.Info($"Saved \"{t.Name}\" from {t.DeviceId} to {final}");
            if (Link is { } link) await link.SendToAsync(t.DeviceId, Progress(t, FileStates.Done, t.Size));
            Raise(t);
            Received?.Invoke(t);
        }
        catch (Exception ex)
        {
            NotchLinkLog.Error($"Saving \"{t.Name}\"", ex);
            End(t, TransferStates.Failed, FileFailReasons.IoError);
            if (Link is { } link) await link.SendToAsync(t.DeviceId, Progress(t, FileStates.Failed, t.Bytes, FileFailReasons.IoError));
        }
    }

    // ── Plumbing ──────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>In-memory state of a running transfer: cancel source, the PUT in progress, the running hash, throttles.</summary>
    private sealed class Live
    {
        public CancellationTokenSource Lifetime { get; } = new();
        public SemaphoreSlim UploadLock { get; } = new(1, 1);
        public CancellationTokenSource? Upload;
        public IncrementalHash? Hash;
        public long HashedUpTo;
        public long LastWire, LastUi, LastPersist;
        public int Finishing;
    }

    private static string Key(FileTransfer t) => $"{t.DeviceId}|{(t.Outgoing ? 1 : 0)}|{t.FileId}";

    private Live LiveFor(FileTransfer t)
    {
        lock (_gate)
        {
            if (!_live.TryGetValue(Key(t), out var live)) _live[Key(t)] = live = new Live();
            return live;
        }
    }

    /// <summary>Stops everything running for a finished transfer and drops its memory.</summary>
    private void Forget(FileTransfer t)
    {
        Live? live;
        lock (_gate) _live.Remove(Key(t), out live);
        if (live == null) return;
        try { live.Lifetime.Cancel(); } catch (ObjectDisposedException) { }
        live.Hash?.Dispose();
        live.Hash = null;
    }

    /// <summary>Ends a transfer (failed or cancelled): stops its requests, deletes a partial upload, tells the UI.</summary>
    private void End(FileTransfer t, string state, string? reason)
    {
        t.State = state;
        t.Reason = reason;
        Forget(t);
        if (!t.Outgoing && t.Path != null && IsPartial(t.Path))
        {
            try { File.Delete(t.Path); } catch (Exception ex) { NotchLinkLog.Warn($"Couldn't delete {t.Path}: {ex.Message}"); }
        }
        try { _chat.UpdateTransfer(t); } catch (Exception ex) { NotchLinkLog.Error("Storing a transfer", ex); }
        Raise(t);
    }

    private void Fail(FileTransfer t, string reason, string why)
    {
        NotchLinkLog.Warn($"\"{t.Name}\" failed ({reason}): {why}");
        End(t, TransferStates.Failed, reason);
    }

    private bool IsPartial(string path) =>
        path.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), ".partial", StringComparison.OrdinalIgnoreCase);

    /// <summary>New progress: to the phone every 500 ms (incoming only: the PC is the receiver), the UI every 100 ms, the database every 2 s.</summary>
    private void Report(FileTransfer t, Live live, long bytes, bool force = false)
    {
        t.Bytes = bytes;
        long now = Environment.TickCount64;
        if (!t.Outgoing && Link is { } link && (force || now - live.LastWire >= WireProgressMs))
        {
            live.LastWire = now;
            _ = link.SendToAsync(t.DeviceId, Progress(t, FileStates.Transferring, bytes)).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        if (force || now - live.LastUi >= UiProgressMs) { live.LastUi = now; Raise(t); }
        if (force || now - live.LastPersist >= PersistMs) { live.LastPersist = now; Persist(t); }
    }

    private void Persist(FileTransfer t)
    {
        try { _chat.UpdateTransfer(t); } catch (Exception ex) { NotchLinkLog.Error("Storing transfer progress", ex); }
    }

    private void Raise(FileTransfer t)
    {
        if (_disposed) return;
        try { Changed?.Invoke(new TransferUpdate(t.DeviceId, t.FileId, t.Outgoing, t.ToInfo())); }
        catch (Exception ex) { NotchLinkLog.Error("Transfer update handler", ex); }
    }

    /// <summary>Hourly (and at start): transfers not finished 24 h after their offer expire, and their partial data goes.</summary>
    private void Sweep()
    {
        if (_disposed) return;
        try
        {
            long cutoff = Now() - (long)Expiry.TotalMilliseconds;
            foreach (var t in _chat.ActiveTransfers().Where(x => x.CreatedAt < cutoff))
            {
                NotchLinkLog.Info($"\"{t.Name}\" expired (not finished within 24 h)");
                End(t, TransferStates.Failed, FileFailReasons.Expired);
                if (Link is { } link) _ = link.SendToAsync(t.DeviceId, Progress(t, FileStates.Failed, t.Bytes, FileFailReasons.Expired));
            }
            // Partial files nobody owns any more (a crash between finishing and moving, a deleted database).
            var dir = Path.Combine(Folder, ".partial");
            if (Directory.Exists(dir))
            {
                var keep = _chat.ActiveTransfers().Where(x => !x.Outgoing).Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.EnumerateFiles(dir, "*.partial"))
                    if (!keep.Contains(f) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow - Expiry)
                        try { File.Delete(f); } catch { }
            }
        }
        catch (Exception ex) { NotchLinkLog.Error("Transfer sweep", ex); }
    }

    private static long PartialLength(FileTransfer t)
    {
        try { var fi = new FileInfo(t.Path ?? ""); return fi.Exists ? fi.Length : 0; }
        catch { return 0; }
    }

    private bool HasSpaceFor(long bytes)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(Folder));
            if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return true; // a network share: let the write tell
            return new DriveInfo(root).AvailableFreeSpace >= bytes + SpaceMargin;
        }
        catch { return true; }
    }

    /// <summary>Moves a finished partial file into Downloads\Notch Link under its own name, "name (2).ext" if taken.</summary>
    private string MoveToFolder(string partial, string name)
    {
        Directory.CreateDirectory(Folder);
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        for (int i = 1; i < 10_000; i++)
        {
            string target = Path.Combine(Folder, i == 1 ? name : $"{stem} ({i}){ext}");
            if (File.Exists(target) || Directory.Exists(target)) continue;
            try { File.Move(partial, target); return target; }
            catch (IOException) when (File.Exists(target)) { } // taken meanwhile: next number
        }
        throw new IOException("No free file name");
    }

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>A name from the phone, made safe for Windows: no folders, no forbidden characters or device names, not too long.</summary>
    public static string SafeName(string? name)
    {
        string n = (name ?? "").Replace('\\', '/');
        n = n[(n.LastIndexOf('/') + 1)..];
        var invalid = Path.GetInvalidFileNameChars();
        n = new string(n.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (n.Length == 0 || n.All(c => c == '.')) n = "file";
        if (Reserved.Contains(Path.GetFileNameWithoutExtension(n))) n = "_" + n;
        if (n.Length > 150)
        {
            string ext = Path.GetExtension(n);
            if (ext.Length > 20) ext = "";
            n = n[..(150 - ext.Length)].TrimEnd('.', ' ') + ext;
        }
        return n;
    }

    /// <summary>A fileId from a phone: a UUID-like string, used in a file name, so only letters, digits and dashes.</summary>
    private static bool IsSafeId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    internal static async Task<string> HashFileAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            int n;
            while ((n = await fs.ReadAsync(buffer.AsMemory(0, 1024 * 1024), ct)) > 0) sha.AppendData(buffer, 0, n);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>Parses "bytes=N-" or "bytes=N-M" (one range). False = no usable range: send the whole file.</summary>
    private static bool TryParseRange(string header, long size, out long from, out long to, out bool satisfiable)
    {
        from = 0; to = size - 1; satisfiable = true;
        if (!header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) || header.Contains(',')) return false;
        var parts = header[6..].Split('-', 2);
        if (parts.Length != 2) return false;
        if (parts[0].Length == 0)
        {
            // Suffix range: the last N bytes.
            if (!long.TryParse(parts[1], out long last) || last <= 0) return false;
            from = Math.Max(0, size - last);
        }
        else
        {
            if (!long.TryParse(parts[0], out from) || from < 0) return false;
            if (parts[1].Length > 0 && (!long.TryParse(parts[1], out to) || to < from)) return false;
            if (parts[1].Length == 0) to = size - 1;
        }
        if (from >= size) { satisfiable = false; return true; }
        to = Math.Min(to, size - 1);
        return true;
    }

    private static Envelope Ack(string id) => Envelope.Create(MessageTypes.Ack, new AckPayload { State = AckStates.Delivered, Ids = { id } });

    private static Envelope Error(string code, string message, string? re) =>
        Envelope.Create(MessageTypes.Error, new ErrorPayload { Re = re, Code = code, Message = message });

    private static Envelope Progress(FileTransfer t, string state, long bytes, string? reason = null) =>
        Envelope.Create(MessageTypes.FileProgress, new FileProgressPayload { FileId = t.FileId, State = state, Bytes = bytes, Size = t.Size, Reason = reason });

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sweep.Dispose();
        _shutdown.Cancel();
        lock (_gate)
        {
            foreach (var live in _live.Values) { try { live.Lifetime.Cancel(); } catch { } live.Hash?.Dispose(); }
            _live.Clear();
        }
    }
}
