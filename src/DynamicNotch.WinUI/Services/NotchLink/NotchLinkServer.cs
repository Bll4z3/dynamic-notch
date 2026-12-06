using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using DynamicNotch.NotchLink.Protocol;

namespace DynamicNotch.NotchLink;

/// <summary>A phone asking to pair, waiting for Allow / Deny in the notch.</summary>
public sealed record PairApproval(string DeviceId, string DeviceName, string? Model);

/// <summary>
/// The embedded Kestrel server: listens on every interface (IPv4 and IPv6) on port 52525, TLS only, with the WebSocket
/// endpoint at wss://…/ws. The /files endpoints arrive in Phase 7. Everything else is 404.
/// </summary>
internal sealed class NotchLinkServer : IAsyncDisposable
{
    private readonly object _gate = new();
    private readonly List<NotchLinkSession> _sessions = new();
    private readonly Dictionary<string, (HashSet<string> Set, Queue<string> Order)> _seen = new();
    private const int SeenPerDevice = 5000;
    private WebApplication? _app;
    private CancellationTokenSource? _cts;

    public NotchLinkIdentity Identity { get; }
    public int Port { get; }

    /// <summary>Raised (on a worker thread) when a phone connects or disconnects.</summary>
    public event Action? SessionsChanged;

    /// <summary>Dev only: listen on 127.0.0.1 alone (no firewall prompt, unreachable from the phone).</summary>
    public bool LoopbackOnly { get; init; }

    public NotchLinkCertificate Certificate { get; }
    public PairedDevices Devices { get; }
    public PairingCodes Codes { get; }

    /// <summary>
    /// Asks the user whether to allow a phone that sent a valid pairing code. Answers true (allow), false (deny) or
    /// null (no answer: the token was cancelled by the 60 s limit or the phone leaving). No handler = deny.
    /// </summary>
    public Func<PairApproval, CancellationToken, Task<bool?>>? ApprovalHandler { get; init; }

    /// <summary>
    /// The chat history, offline queue and de-duplication record (protocol.md §9). Null = nothing stored: messages are
    /// only logged and acked, de-duplicated in memory.
    /// </summary>
    public ChatStore? Chat { get; init; }

    /// <summary>A new message from a phone was stored (not raised for resends). Worker thread.</summary>
    public event Action<ChatMessage>? MessageStored;
    /// <summary>Outgoing messages of a phone moved to a new state (sent, delivered, read). Worker thread.</summary>
    public event Action<string, IReadOnlyList<string>, string>? OutgoingStateChanged;

    public NotchLinkServer(NotchLinkIdentity identity, NotchLinkCertificate certificate, PairedDevices devices, PairingCodes codes,
        int port = ProtocolInfo.Port)
    {
        Identity = identity;
        Certificate = certificate;
        Devices = devices;
        Codes = codes;
        Port = port;
    }

    /// <summary>Device ids of the phones connected right now.</summary>
    public IReadOnlyList<string> ConnectedDeviceIds
    {
        get { lock (_gate) return _sessions.Where(s => s.IsAuthenticated).Select(s => s.DeviceId!).ToList(); }
    }

    /// <summary>Unpaired on this PC: tells a connected phone (unpair), then closes it with 4000.</summary>
    public async Task DisconnectUnpairedAsync(string deviceId)
    {
        List<NotchLinkSession> targets;
        lock (_gate) targets = _sessions.Where(s => s.IsAuthenticated && s.DeviceId == deviceId).ToList();
        foreach (var s in targets)
        {
            await s.SendAsync(Envelope.Create(MessageTypes.Unpair, new UnpairPayload { DeviceId = deviceId, Reason = "user" }));
            await s.CloseAsync(CloseCodes.Unpaired, "Unpaired on the PC");
        }
    }

    public int ConnectedCount { get { lock (_gate) return _sessions.Count(s => s.IsAuthenticated); } }

    public IReadOnlyList<string> ConnectedNames
    {
        get { lock (_gate) return _sessions.Where(s => s.IsAuthenticated).Select(s => s.DeviceName ?? "Phone").ToList(); }
    }

    /// <summary>Starts listening. Throws (IOException / SocketException) if the port can't be opened.</summary>
    public async Task StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = "Production",
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LogBridge());
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(k =>
        {
            // TLS only (wss:// and https://), with the PC's self-signed certificate that phones pin (protocol.md §12).
            void Tls(Microsoft.AspNetCore.Server.Kestrel.Core.ListenOptions o) => o.UseHttps(Certificate.Certificate);
            if (LoopbackOnly) k.Listen(IPAddress.Loopback, Port, Tls);
            else k.ListenAnyIP(Port, Tls); // 0.0.0.0 and [::]
            k.Limits.MaxRequestBodySize = null; // file uploads (Phase 7) stream; the WebSocket has its own 1 MiB cap
            k.AddServerHeader = false;
        });

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.Zero }); // the protocol has its own ping/pong
        app.Map("/ws", HandleWebSocketAsync);

        _cts = new CancellationTokenSource();
        try
        {
            await app.StartAsync();
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
        _app = app;
        NotchLinkLog.Info($"Server listening on port {Port} (wss://<this PC>:{Port}/ws), pcId {Identity.PcId}, name \"{Identity.PcName}\", " +
                          $"certificate {Certificate.Fingerprint}, {Devices.All.Count} paired phone(s)");
    }

    private async Task HandleWebSocketAsync(HttpContext ctx)
    {
        string remote = $"{ctx.Connection.RemoteIpAddress?.MapToIPv4()}:{ctx.Connection.RemotePort}";
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            NotchLinkLog.Info($"Plain HTTP request to /ws from {remote}, refused");
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            await ctx.Response.WriteAsync("Notch Link: this endpoint only accepts WebSocket connections.");
            return;
        }
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var session = new NotchLinkSession(ws, remote, this, _cts?.Token ?? CancellationToken.None);
        lock (_gate) _sessions.Add(session);
        try { await session.RunAsync(); }
        finally
        {
            bool wasAuth = session.IsAuthenticated;
            lock (_gate) _sessions.Remove(session);
            if (wasAuth) SessionsChanged?.Invoke();
        }
    }

    /// <summary>A phone finished hello: closes any older connection from the same phone (protocol.md Â§2).</summary>
    public async Task RegisterAsync(NotchLinkSession session)
    {
        List<NotchLinkSession> older;
        lock (_gate) older = _sessions.Where(s => s != session && s.IsAuthenticated && s.DeviceId == session.DeviceId).ToList();
        foreach (var s in older) await s.CloseAsync(CloseCodes.Replaced, "Replaced by a newer connection");
        SessionsChanged?.Invoke();
    }

    /// <summary>The phone's live session, if it's connected and past hello.</summary>
    private NotchLinkSession? SessionFor(string deviceId)
    {
        lock (_gate) return _sessions.LastOrDefault(s => s.IsAuthenticated && s.DeviceId == deviceId);
    }

    public bool IsConnected(string deviceId) => SessionFor(deviceId) != null;

    /// <summary>
    /// Sends a stored outgoing message to its phone if it's connected, and marks it sent. False if the phone isn't
    /// connected: it stays queued and goes out after the next hello (<see cref="FlushAsync"/>).
    /// </summary>
    public async Task<bool> DeliverAsync(ChatMessage m)
    {
        var s = SessionFor(m.DeviceId);
        if (s == null || !await s.SendAsync(m.ToEnvelope())) return false;
        MarkOutgoing(m.DeviceId, new[] { m.Id }, ChatStates.Sent);
        return true;
    }

    /// <summary>
    /// Right after hello_ok: resends the phone's offline queue in order, with the original ids and ts, then any read
    /// acks it missed (protocol.md §9).
    /// </summary>
    public async Task FlushAsync(NotchLinkSession s)
    {
        var chat = Chat;
        if (chat == null || s.DeviceId is not { } deviceId) return;
        try
        {
            var queued = chat.Queued(deviceId);
            var sent = new List<string>();
            foreach (var m in queued)
            {
                if (!await s.SendAsync(m.ToEnvelope())) break;
                sent.Add(m.Id);
            }
            if (sent.Count > 0)
            {
                NotchLinkLog.Info($"Resent {sent.Count} queued message(s) to {s.DeviceName}");
                MarkOutgoing(deviceId, sent, ChatStates.Sent);
            }
            await SendReadAcksAsync(deviceId);
        }
        catch (Exception ex) { NotchLinkLog.Error("Flushing the offline queue", ex); }
    }

    /// <summary>Sends read acks for every message the user has seen that the phone hasn't been told about yet.</summary>
    public async Task SendReadAcksAsync(string deviceId)
    {
        var chat = Chat;
        var s = SessionFor(deviceId);
        if (chat == null || s == null) return;
        var due = chat.ReadAcksDue(deviceId);
        foreach (var batch in due.Chunk(500)) // well inside the 1 MiB frame limit
        {
            if (!await s.SendAsync(Envelope.Create(MessageTypes.Ack, new AckPayload { State = AckStates.Read, Ids = batch.ToList() }))) return;
            chat.MarkReadAcked(deviceId, batch);
        }
    }

    /// <summary>A phone's user started (true) or stopped (false) typing in the chat. Worker thread.</summary>
    public event Action<string, bool>? Typing;

    internal void OnTyping(string deviceId, bool active) => Typing?.Invoke(deviceId, active);

    /// <summary>A session stored a new message from its phone.</summary>
    internal void OnMessageStored(ChatMessage m) => MessageStored?.Invoke(m);

    /// <summary>Moves outgoing messages forward (sent, or an ack from the phone) and tells the UI which changed.</summary>
    internal void MarkOutgoing(string deviceId, IEnumerable<string> ids, string state)
    {
        var chat = Chat;
        if (chat == null) return;
        var changed = chat.MarkOutgoing(deviceId, ids, state);
        if (changed.Count > 0) OutgoingStateChanged?.Invoke(deviceId, changed, state);
    }

    /// <summary>True if this file_offer id from this phone was already seen (de-duplication, protocol.md §9; Phase 7 stores offers).</summary>
    public bool IsDuplicate(string deviceId, string id)
    {
        lock (_gate)
        {
            if (!_seen.TryGetValue(deviceId, out var seen)) _seen[deviceId] = seen = (new HashSet<string>(), new Queue<string>());
            if (!seen.Set.Add(id)) return true;
            seen.Order.Enqueue(id);
            if (seen.Order.Count > SeenPerDevice) seen.Set.Remove(seen.Order.Dequeue());
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        var app = _app;
        _app = null;
        if (app == null) return;
        List<NotchLinkSession> all;
        lock (_gate) all = _sessions.ToList();
        await Task.WhenAll(all.Select(s => s.CloseAsync(CloseCodes.GoingAway, "Notch Link turned off")));
        _cts?.Cancel();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(timeout.Token);
        }
        catch (Exception ex) { NotchLinkLog.Error("Server stop", ex); }
        await app.DisposeAsync();
        _cts?.Dispose();
        _cts = null;
        NotchLinkLog.Info("Server stopped");
    }

    /// <summary>Sends ASP.NET Core's own warnings and errors to the Notch Link log.</summary>
    private sealed class LogBridge : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var text = "Kestrel: " + formatter(state, exception);
            if (logLevel >= LogLevel.Error) NotchLinkLog.Error(text, exception); else NotchLinkLog.Warn(text);
        }
        public void Dispose() { }
    }
}
