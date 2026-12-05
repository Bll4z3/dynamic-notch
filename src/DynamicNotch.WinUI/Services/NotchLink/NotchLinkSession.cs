using System.Net.WebSockets;
using System.Text;
using DynamicNotch.NotchLink.Protocol;

namespace DynamicNotch.NotchLink;

/// <summary>
/// One phone's WebSocket connection: the handshake (hello within 10 s, version check), the heartbeat (ping after 25 s
/// quiet, close after 60 s silent) and the message handling, as in docs/protocol.md §6 and §9.
/// Phase 2: everything received is logged; hello gets hello_ok, ping gets pong, a message or file_offer gets a
/// delivered ack. No token is required yet (pairing is Phase 4).
/// </summary>
internal sealed class NotchLinkSession
{
    private readonly WebSocket _ws;
    private readonly NotchLinkServer _server;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts;
    private DateTime _lastReceived = DateTime.UtcNow, _lastSent = DateTime.UtcNow;
    private bool _closing;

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
        NotchLinkLog.Info($"← {Who}: {NotchLinkLog.Redact(frame)}");
        var e = Envelope.TryParse(frame, out var parseError);
        if (e == null)
        {
            await FailAsync(ErrorCodes.BadRequest, parseError ?? "Bad message", CloseCodes.BadRequest, null);
            return;
        }

        if (!IsAuthenticated)
        {
            switch (e.Type)
            {
                case MessageTypes.Hello: await HandleHelloAsync(e); return;
                case MessageTypes.PairRequest:
                    // Pairing arrives in Phase 4.
                    await SendAsync(Envelope.Create(MessageTypes.PairResult, new PairResultPayload { Re = e.Id, Ok = false, Reason = PairFailReasons.CodeInvalid }));
                    await CloseAsync(CloseCodes.Unauthorized, "Pairing isn't available yet");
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
                if (_server.IsDuplicate(DeviceId!, e.Id)) NotchLinkLog.Info($"{Who}: duplicate message {e.Id}, acking again");
                else NotchLinkLog.Info($"{Who}: {m.Kind} message: {Summary(m)}");
                await SendAckAsync(e.Id);
                break;
            }
            case MessageTypes.FileOffer:
            {
                var f = e.PayloadAs<FileOfferPayload>();
                if (f == null || string.IsNullOrEmpty(f.FileId)) { await SendErrorAsync(ErrorCodes.BadRequest, "file_offer needs a fileId", e.Id); break; }
                if (!_server.IsDuplicate(DeviceId!, e.Id)) NotchLinkLog.Info($"{Who}: file offer \"{f.Name}\" ({f.Size} bytes); transfers arrive in Phase 7");
                await SendAckAsync(e.Id);
                break;
            }
            case MessageTypes.Ack:
            case MessageTypes.Status:
            case MessageTypes.FileProgress:
            case MessageTypes.Error:
                break; // logged above
            case MessageTypes.Unpair:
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

        // Phase 2: no token check yet (protocol.md §2: token-less hello is allowed until Phase 4).
        DeviceId = hello.DeviceId;
        DeviceName = string.IsNullOrWhiteSpace(hello.DeviceName) ? "Phone" : hello.DeviceName.Trim();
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
    }

    private async Task HeartbeatAsync()
    {
        try
        {
            var opened = DateTime.UtcNow;
            while (!_cts.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), _cts.Token);
                var now = DateTime.UtcNow;
                if (!IsAuthenticated)
                {
                    // Sent from here rather than by cancelling the read: a cancelled read aborts the socket, and the
                    // phone would never see the error.
                    if (now - opened > ProtocolInfo.HandshakeTimeout)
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

    public async Task SendAsync(Envelope e)
    {
        if (_ws.State != WebSocketState.Open) return;
        var bytes = Encoding.UTF8.GetBytes(e.ToJson());
        await _sendLock.WaitAsync();
        try
        {
            if (_ws.State != WebSocketState.Open) return;
            await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            _lastSent = DateTime.UtcNow;
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException) { return; }
        finally { _sendLock.Release(); }
        if (e.Type is not (MessageTypes.Ping or MessageTypes.Pong)) NotchLinkLog.Info($"→ {Who}: {e.Type} {e.Id}");
    }

    private Task SendAckAsync(string id) =>
        SendAsync(Envelope.Create(MessageTypes.Ack, new AckPayload { State = AckStates.Delivered, Ids = { id } }));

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
