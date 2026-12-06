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

    /// <summary>Sends a text message to every connected phone. Returns how many it went to.</summary>
    public async Task<int> SendTextAsync(string text)
    {
        List<NotchLinkSession> targets;
        lock (_gate) targets = _sessions.Where(s => s.IsAuthenticated).ToList();
        foreach (var s in targets)
        {
            var e = Envelope.Create(MessageTypes.Message, new ChatMessagePayload { Kind = MessageKinds.Text, Text = text });
            await s.SendAsync(e);
        }
        return targets.Count;
    }

    /// <summary>True if this message id from this phone was already seen (de-duplication, protocol.md Â§9).</summary>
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
