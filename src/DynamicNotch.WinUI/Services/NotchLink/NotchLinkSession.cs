using System.Net.WebSockets;
using System.Text;
using DynamicNotch.NotchLink.Protocol;

namespace DynamicNotch.NotchLink;

/// <summary>
/// One phone's WebSocket connection: the handshake (hello within 10 s, version check), the heartbeat (ping after 25 s
/// quiet, close after 60 s silent) and the message handling, as in docs/protocol.md §6 and §9.
/// The first frame is pair_request (a new phone: one-time code, then Allow / Deny in the notch, then a token) or hello
/// (a paired phone, with its token; anything else is refused with 4003). After that: ping gets pong, a message or
/// file_offer gets a delivered ack (offers and file_progress go to <see cref="FileTransfers"/>), unpair revokes the
/// token. Everything received is logged, secrets masked.
/// </summary>
internal sealed class NotchLinkSession
{
    private readonly WebSocket _ws;
    private readonly NotchLinkServer _server;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts;
    private DateTime _lastReceived = DateTime.UtcNow, _lastSent = DateTime.UtcNow;
    private DateTime _handshakeStart = DateTime.UtcNow;
    private bool _closing;
    private volatile bool _pairing; // a pair_request is waiting for Allow / Deny (handshake clock paused)
    private bool _paired;           // pairing succeeded on this connection: hello must follow

    public string Remote { get; }
    public string? DeviceId { get; private set; }
    public string? DeviceName { get; private set; }
    public bool IsAuthenticated { get; private set; }
    public int Version { get; private set; } = ProtocolInfo.Version;

    public NotchLinkSession(WebSocket ws, string remote, NotchLinkServer server, CancellationToken serverToken)
    {
        _ws = ws;
        Remote = remote;
        _server = server;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
    }

    private string Who => DeviceName != null ? $"{DeviceName} ({Remote})" : Remote;

    public async Task RunAsync()
    {
        NotchLinkLog.Info($"Connection opened from {Remote}");
        var heartbeat = HeartbeatAsync();
        try
        {
            while (_ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
            {
                string? frame = await ReceiveFrameAsync();
                if (frame == null) break;
                _lastReceived = DateTime.UtcNow;
                await HandleFrameAsync(frame);
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException ex) { NotchLinkLog.Info($"Connection from {Who} dropped ({ex.WebSocketErrorCode})"); }
        catch (Exception ex) { NotchLinkLog.Error($"Connection from {Who} failed", ex); }
        finally
        {
            _cts.Cancel();
            try { await heartbeat; } catch { }
            var status = _ws.CloseStatus;
            NotchLinkLog.Info($"Connection from {Who} closed" + (status != null ? $" ({(int)status} {_ws.CloseStatusDescription})" : ""));
            _ws.Dispose();
        }
    }

    /// <summary>Reads one whole text message. Null when the peer closed, or after a protocol-violation close.</summary>
    private async Task<string?> ReceiveFrameAsync()
    {
        var buffer = new byte[16 * 1024];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await _ws.ReceiveAsync(buffer, _cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (!_closing && _ws.State == WebSocketState.CloseReceived)
                    await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                return null;
            }
            if (result.MessageType == WebSocketMessageType.Binary)
            {
                await FailAsync(ErrorCodes.BadRequest, "Binary frames aren't used; send JSON text", CloseCodes.BadRequest, null);
                return null;
            }
            ms.Write(buffer, 0, result.Count);
            if (ms.Length > ProtocolInfo.MaxFrameBytes)
            {
                await FailAsync(ErrorCodes.BadRequest, "Message bigger than 1 MiB", CloseCodes.BadRequest, null);
                return null;
            }
            if (result.EndOfMessage) return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
    }

    private async Task HandleFrameAsync(string frame)
    {
        // file_progress "transferring" arrives twice a second during a transfer: not worth a log line each.
        bool chatter = frame.Contains("\"file_progress\"", StringComparison.Ordinal) && frame.Contains("\"transferring\"", StringComparison.Ordinal);
        if (!chatter) NotchLinkLog.Info($"← {Who}: {NotchLinkLog.Redact(frame)}");
        var e = Envelope.TryParse(frame, out var parseError);
        if (e == null)
        {
            await FailAsync(ErrorCodes.BadRequest, parseError ?? "Bad message", CloseCodes.BadRequest, null);
            return;
        }

        if (!IsAuthenticated)
        {
            if (_pairing)
            {
                // Waiting for the user to allow this phone: nothing else is expected, but keep a ping answered.
                if (e.Type == MessageTypes.Ping) await SendAsync(Envelope.Create(MessageTypes.Pong, new PongPayload { Re = e.Id }));
                return;
            }
            switch (e.Type)
            {
                case MessageTypes.Hello: await HandleHelloAsync(e); return;
                case MessageTypes.PairRequest when !_paired:
                    // Not awaited: the read loop keeps going, so a phone that leaves cancels the prompt in the notch.
                    _pairing = true;
                    _ = HandlePairRequestAsync(e);
                    return;
                default:
                    await FailAsync(ErrorCodes.Unauthorized, "Send hello first", CloseCodes.Unauthorized, e.Id);
                    return;
            }
        }

        switch (e.Type)
        {
            case MessageTypes.Ping:
                await SendAsync(Envelope.Create(MessageTypes.Pong, new PongPayload { Re = e.Id }));
                break;
            case MessageTypes.Pong:
                break;
            case MessageTypes.Message:
            {
                var m = e.PayloadAs<ChatMessagePayload>();
                if (m == null || string.IsNullOrEmpty(m.Kind)) { await SendErrorAsync(ErrorCodes.BadRequest, "message needs a kind", e.Id); break; }
                await HandleMessageAsync(e, m);
                break;
            }
            case MessageTypes.FileOffer:
            {
                var f = e.PayloadAs<FileOfferPayload>();
                if (f == null || string.IsNullOrEmpty(f.FileId)) { await SendErrorAsync(ErrorCodes.BadRequest, "file_offer needs a fileId", e.Id); break; }
                if (_server.Transfers is { } transfers)
                {
                    try { await transfers.OnOfferAsync(DeviceId!, e, f, SendAsync); }
                    catch (Exception ex) { NotchLinkLog.Error($"{Who}: file offer {e.Id}", ex); await SendErrorAsync(ErrorCodes.Internal, "Couldn't take the file", e.Id); }
                    break;
                }
                if (!_server.IsDuplicate(DeviceId!, e.Id)) NotchLinkLog.Info($"{Who}: file offer \"{f.Name}\" ({f.Size} bytes), no history to keep it in");
                await SendAckAsync(e.Id);
                await SendErrorAsync(ErrorCodes.FileRejected, "This PC can't store files right now", e.Id);
                break;
            }
            case MessageTypes.FileProgress:
            {
                if (e.PayloadAs<FileProgressPayload>() is { } p && _server.Transfers is { } transfers)
                {
                    try { await transfers.OnProgressAsync(DeviceId!, p, SendAsync); }
                    catch (Exception ex) { NotchLinkLog.Error($"{Who}: file progress", ex); }
                }
                break; // never acked
            }
            case MessageTypes.Ack:
            {
                var a = e.PayloadAs<AckPayload>();
                if (a?.Ids is { Count: > 0 } && a.State is AckStates.Delivered or AckStates.Read)
                {
                    try
                    {
                        _server.MarkOutgoing(DeviceId!, a.Ids, a.State);
                        _server.Transfers?.OnAcked(DeviceId!, a.Ids);
                    }
                    catch (Exception ex) { NotchLinkLog.Error($"{Who}: storing an ack", ex); }
                }
                break; // acks are never acked or answered
            }
            case MessageTypes.Typing:
                if (e.PayloadAs<TypingPayload>() is { } t) _server.OnTyping(DeviceId!, t.Active);
                break; // never acked or answered
            case MessageTypes.Status:
            case MessageTypes.Error:
                break; // logged above
            case MessageTypes.Unpair:
                if (_server.Devices.Remove(DeviceId!)) NotchLinkLog.Info($"{Who} unpaired itself; its token is revoked");
                await CloseAsync(CloseCodes.Unpaired, "Unpaired");
                break;
            case MessageTypes.Hello:
            case MessageTypes.PairRequest:
                await SendErrorAsync(ErrorCodes.BadRequest, "Already connected", e.Id);
                break;
            default:
                await SendErrorAsync(ErrorCodes.UnknownType, $"Unknown type \"{e.Type}\"", e.Id);
                break;
        }
    }

    private async Task HandleHelloAsync(Envelope e)
    {
        var hello = e.PayloadAs<HelloPayload>();
        if (hello == null || string.IsNullOrWhiteSpace(hello.DeviceId))
        {
            await FailAsync(ErrorCodes.BadRequest, "hello needs a deviceId", CloseCodes.BadRequest, e.Id);
            return;
        }

        // Highest version both sides speak (protocol.md §10): the envelope v is the phone's highest, minV its lowest.
        int phoneMax = e.V, phoneMin = hello.MinV ?? e.V;
        int common = Math.Min(phoneMax, ProtocolInfo.Version);
        if (common < Math.Max(phoneMin, ProtocolInfo.MinVersion))
        {
            await SendAsync(Envelope.Create(MessageTypes.Error, new ErrorPayload
            {
                Re = e.Id, Code = ErrorCodes.UnsupportedVersion, Fatal = true,
                Message = $"This PC speaks protocol {ProtocolInfo.MinVersion}–{ProtocolInfo.Version}, the phone {phoneMin}–{phoneMax}",
                Supported = new VersionRange { Min = ProtocolInfo.MinVersion, Max = ProtocolInfo.Version },
            }));
            await CloseAsync(CloseCodes.UnsupportedVersion, "Unsupported protocol version");
            return;
        }

        // Only paired phones, with their token (protocol.md §7, §12).
        string name = string.IsNullOrWhiteSpace(hello.DeviceName) ? "Phone" : hello.DeviceName.Trim();
        if (!_server.Devices.Verify(hello.DeviceId, hello.Token, name))
        {
            string why = string.IsNullOrEmpty(hello.Token) ? "No device token: pair this phone first"
                : _server.Devices.IsPaired(hello.DeviceId) ? "Unknown or revoked device token" : "This phone isn't paired with this PC";
            DeviceName = name;
            await FailAsync(ErrorCodes.Unauthorized, why, CloseCodes.Unauthorized, e.Id);
            return;
        }
        DeviceId = hello.DeviceId;
        DeviceName = name;
        Version = common;
        IsAuthenticated = true;
        await _server.RegisterAsync(this); // closes an older connection from the same phone (4009)

        await SendAsync(Envelope.Create(MessageTypes.HelloOk, new HelloOkPayload
        {
            Re = e.Id, V = common, PcId = _server.Identity.PcId, PcName = _server.Identity.PcName,
            App = typeof(NotchLinkSession).Assembly.GetName().Version?.ToString(3),
            HeartbeatSec = (int)ProtocolInfo.HeartbeatInterval.TotalSeconds,
        }));
        NotchLinkLog.Info($"{Who} connected: {hello.Model ?? "unknown model"}, {hello.Platform ?? "?"} app {hello.App ?? "?"}, protocol v{common}");
        await _server.FlushAsync(this); // the offline queue and missed read acks (protocol.md §6 step 4, §9)
    }

    /// <summary>
    /// A chat message (protocol.md §5, §9): stored, then acked delivered. A resend (same id) is acked again, delivered
    /// and read if the user has read it, but not shown twice. If storing fails there's no ack, so the phone resends later.
    /// </summary>
    private async Task HandleMessageAsync(Envelope e, ChatMessagePayload m)
    {
        var chat = _server.Chat;
        if (chat == null)
        {
            if (_server.IsDuplicate(DeviceId!, e.Id)) NotchLinkLog.Info($"{Who}: duplicate message {e.Id}, acking again");
            else NotchLinkLog.Info($"{Who}: {m.Kind} message: {Summary(m)}");
            await SendAckAsync(e.Id);
            return;
        }

        bool isNew;
        ChatMessage stored;
        string existing;
        try { isNew = chat.TryInsertIncoming(DeviceId!, e, m, out stored, out existing); }
        catch (Exception ex)
        {
            NotchLinkLog.Error($"{Who}: storing message {e.Id}", ex);
            await SendErrorAsync(ErrorCodes.Internal, "Couldn't store the message", e.Id);
            return;
        }
        await SendAckAsync(e.Id);
        if (isNew)
        {
            NotchLinkLog.Info($"{Who}: {m.Kind} message: {Summary(m)}");
            _server.OnMessageStored(stored);
        }
        else
        {
            NotchLinkLog.Info($"{Who}: duplicate message {e.Id}, acking again");
            if (existing == ChatStates.Read) await SendAckAsync(e.Id, AckStates.Read);
        }
    }

    /// <summary>
    /// pair_request (protocol.md §7): check the one-time code, ask the user in the notch (up to 60 s), and on Allow
    /// issue a token. The phone then sends hello with it on this same connection.
    /// </summary>
    private async Task HandlePairRequestAsync(Envelope e)
    {
        try
        {
            var p = e.PayloadAs<PairRequestPayload>();
            if (p == null || string.IsNullOrWhiteSpace(p.DeviceId))
            {
                await FailAsync(ErrorCodes.BadRequest, "pair_request needs a deviceId", CloseCodes.BadRequest, e.Id);
                return;
            }
            DeviceName = string.IsNullOrWhiteSpace(p.DeviceName) ? "Phone" : p.DeviceName.Trim();
            if (DeviceName.Length > 64) DeviceName = DeviceName[..64];

            string? reason = _server.Codes.TryConsume(p.Code);
            if (reason != null)
            {
                await RefusePairingAsync(e.Id, reason);
                return;
            }
            NotchLinkLog.Info($"{Who}: valid pairing code, asking the user");

            bool? allowed = null;
            var handler = _server.ApprovalHandler;
            if (handler != null)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                wait.CancelAfter(ProtocolInfo.PairApprovalTimeout);
                try { allowed = await handler(new PairApproval(p.DeviceId, DeviceName, p.Model), wait.Token); }
                catch (OperationCanceledException) { allowed = null; }
            }
            else allowed = false;
            if (_cts.IsCancellationRequested || _ws.State != WebSocketState.Open)
            {
                NotchLinkLog.Info($"{Who} left before the pairing was answered");
                return;
            }

            if (allowed != true)
            {
                await RefusePairingAsync(e.Id, allowed == false ? PairFailReasons.Denied : PairFailReasons.Timeout);
                return;
            }

            string token = _server.Devices.Add(p.DeviceId, DeviceName, p.Model);
            _paired = true;
            _handshakeStart = DateTime.UtcNow; // hello must follow within 10 s
            await SendAsync(Envelope.Create(MessageTypes.PairResult, new PairResultPayload
            {
                Re = e.Id, Ok = true, Token = token, PcId = _server.Identity.PcId, PcName = _server.Identity.PcName,
            }));
            NotchLinkLog.Info($"{Who} paired");
        }
        catch (Exception ex) { NotchLinkLog.Error($"Pairing {Who} failed", ex); await CloseAsync(CloseCodes.Unauthorized, "Pairing failed"); }
        finally { _pairing = false; }
    }

    private async Task RefusePairingAsync(string re, string reason)
    {
        NotchLinkLog.Warn($"{Who}: pairing refused ({reason})");
        await SendAsync(Envelope.Create(MessageTypes.PairResult, new PairResultPayload { Re = re, Ok = false, Reason = reason }));
        await CloseAsync(CloseCodes.Unauthorized, "Pairing refused");
    }

    private async Task HeartbeatAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token);
                var now = DateTime.UtcNow;
                if (!IsAuthenticated)
                {
                    // Sent from here rather than by cancelling the read: a cancelled read aborts the socket, and the
                    // phone would never see the error. Paused while the user decides on a pairing request.
                    if (_pairing) continue;
                    if (now - _handshakeStart > ProtocolInfo.HandshakeTimeout)
                    {
                        await FailAsync(ErrorCodes.HandshakeTimeout, "No hello or pair_request within 10 s", CloseCodes.Timeout, null);
                        return;
                    }
                    continue;
                }
                if (now - _lastReceived > ProtocolInfo.DeadAfter)
                {
                    NotchLinkLog.Warn($"{Who}: nothing received for {ProtocolInfo.DeadAfter.TotalSeconds:0} s, closing");
                    await CloseAsync(CloseCodes.Timeout, "Heartbeat timeout");
                    _cts.Cancel();
                    return;
                }
                if (now - _lastSent >= ProtocolInfo.HeartbeatInterval)
                    await SendAsync(Envelope.Create(MessageTypes.Ping, new EmptyPayload()));
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Sends one envelope. False if the connection is closed or the send failed (nothing was sent).</summary>
    public async Task<bool> SendAsync(Envelope e)
    {
        if (_ws.State != WebSocketState.Open || _closing) return false;
        var bytes = Encoding.UTF8.GetBytes(e.ToJson());
        await _sendLock.WaitAsync();
        try
        {
            if (_ws.State != WebSocketState.Open) return false;
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            _lastSent = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException) { return false; }
        finally { _sendLock.Release(); }
        if (e.Type is not (MessageTypes.Ping or MessageTypes.Pong) && !(e.Type == MessageTypes.FileProgress && IsTransferring(e)))
            NotchLinkLog.Info($"→ {Who}: {e.Type} {e.Id}");
        return true;
    }

    private static bool IsTransferring(Envelope e) =>
        e.Payload.ValueKind == System.Text.Json.JsonValueKind.Object && e.Payload.TryGetProperty("state", out var s) &&
        s.ValueKind == System.Text.Json.JsonValueKind.String && s.GetString() == FileStates.Transferring;

    private Task<bool> SendAckAsync(string id, string state = AckStates.Delivered) =>
        SendAsync(Envelope.Create(MessageTypes.Ack, new AckPayload { State = state, Ids = { id } }));

    private Task SendErrorAsync(string code, string message, string? re) =>
        SendAsync(Envelope.Create(MessageTypes.Error, new ErrorPayload { Re = re, Code = code, Message = message }));

    /// <summary>Sends a fatal error, then closes with the matching code.</summary>
    private async Task FailAsync(string code, string message, int closeCode, string? re)
    {
        NotchLinkLog.Warn($"{Who}: {code}: {message}");
        await SendAsync(Envelope.Create(MessageTypes.Error, new ErrorPayload { Re = re, Code = code, Message = message, Fatal = true }));
        await CloseAsync(closeCode, message);
    }

    public async Task CloseAsync(int code, string reason)
    {
        if (_closing) return;
        _closing = true;
        try
        {
            if (_ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseOutputAsync((WebSocketCloseStatus)code, reason.Length > 120 ? reason[..120] : reason, timeout.Token);
            }
        }
        catch { }
        // Give the phone a moment to answer the close frame, then drop the connection regardless.
        try { _cts.CancelAfter(TimeSpan.FromSeconds(2)); } catch (ObjectDisposedException) { }
    }

    private static string Summary(ChatMessagePayload m) => m.Kind switch
    {
        MessageKinds.Text => Quote(m.Text),
        MessageKinds.Link => m.Url ?? "(no url)",
        MessageKinds.File => $"{m.Name} ({m.Size} bytes)",
        _ => "(unsupported kind)",
    };

    private static string Quote(string? s) => s == null ? "(empty)" : "\"" + (s.Length > 200 ? s[..200] + "…" : s) + "\"";
}
