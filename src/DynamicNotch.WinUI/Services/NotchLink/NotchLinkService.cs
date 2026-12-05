using System.IO;
using System.Net.Sockets;
using DynamicNotch.Services;
using Microsoft.UI.Dispatching;

namespace DynamicNotch.NotchLink;

public enum NotchLinkState { Off, Starting, Running, Failed }

/// <summary>
/// Runs the Notch Link server and the mDNS advertisement while Settings ▸ Notch Link is on (AppSettings.NotchLinkEnabled),
/// and stops both when it's turned off or the app quits. Start and stop run off the UI thread, one at a time.
/// </summary>
public sealed class NotchLinkService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly DispatcherQueue _ui;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Lazy<NotchLinkIdentity> _identity = new(NotchLinkIdentity.LoadOrCreate);
    private NotchLinkServer? _server;
    private MdnsAdvertiser? _mdns;
    private volatile bool _disposed;

    public NotchLinkState State { get; private set; } = NotchLinkState.Off;
    /// <summary>Why it couldn't start (only when <see cref="State"/> is Failed).</summary>
    public string? Error { get; private set; }
    public bool IsAdvertising => _mdns?.IsAdvertising == true;
    public int ConnectedCount => _server?.ConnectedCount ?? 0;
    public IReadOnlyList<string> ConnectedNames => _server?.ConnectedNames ?? Array.Empty<string>();
    public int Port => Protocol.ProtocolInfo.Port;

    /// <summary>State, advertising or connected phones changed. Always raised on the UI thread.</summary>
    public event Action? Changed;

    public NotchLinkService(SettingsService settings)
    {
        _settings = settings;
        _ui = DispatcherQueue.GetForCurrentThread();
        _settings.Changed += Sync;
    }

    public void Start() => Sync();

    private void Sync()
    {
        if (_disposed) return;
        bool want = _settings.Current.NotchLinkEnabled;
        if (State == NotchLinkState.Failed)
        {
            if (!want) SetState(NotchLinkState.Off, null); // otherwise Retry() tries again
            return;
        }
        if (want != (_server != null)) _ = Task.Run(ReconcileAsync);
    }

    /// <summary>
    /// Temporary (until the Phone page in Phase 5): sends a text message to the connected phone(s) from
    /// Settings ▸ Notch Link. Returns how many phones it went to.
    /// </summary>
    public async Task<int> SendTestMessageAsync(string text)
    {
        var server = _server;
        if (server == null || string.IsNullOrWhiteSpace(text)) return 0;
        int n = await Task.Run(() => server.SendTextAsync(text.Trim()));
        NotchLinkLog.Info($"Test message sent to {n} phone(s)");
        return n;
    }

    /// <summary>Try again after a failure (for example once the port is free).</summary>
    public void Retry()
    {
        if (State == NotchLinkState.Failed) _ = Task.Run(ReconcileAsync);
    }

    /// <summary>Brings the server in line with the setting. Serialised, so quick on/off/on toggles end up right.</summary>
    private async Task ReconcileAsync()
    {
        await _lock.WaitAsync();
        try
        {
            bool want = !_disposed && _settings.Current.NotchLinkEnabled;
            if (want && _server == null) await StartCoreAsync();
            else if (!want && _server != null) await StopCoreAsync();
        }
        catch (Exception ex) { NotchLinkLog.Error("Notch Link start/stop", ex); }
        finally { _lock.Release(); }
    }

    private async Task StartCoreAsync()
    {
        SetState(NotchLinkState.Starting, null);
        var server = new NotchLinkServer(_identity.Value);
        server.SessionsChanged += Raise;
        try
        {
            await server.StartAsync();
        }
        catch (Exception ex)
        {
            string why = Describe(ex);
            NotchLinkLog.Error($"Server failed to start: {why}", ex);
            SetState(NotchLinkState.Failed, why);
            return;
        }
        _server = server;
        _mdns = new MdnsAdvertiser();
        SetState(NotchLinkState.Running, null);
        await _mdns.StartAsync(_identity.Value.PcName, _identity.Value.PcId, Port, Protocol.ProtocolInfo.Version);
        Raise();
        if (FirewallRule.Check() != FirewallState.Allowed)
            NotchLinkLog.Warn("No Windows Firewall rule for this copy of the app yet: phones may be blocked (Settings ▸ Notch Link)");
    }

    private async Task StopCoreAsync()
    {
        if (_mdns != null) { await _mdns.StopAsync(); _mdns = null; }
        if (_server != null) { await _server.DisposeAsync(); _server = null; }
        SetState(NotchLinkState.Off, null);
    }

    private string Describe(Exception ex)
    {
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e.GetType().Name == "AddressInUseException" || e is SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse })
                return $"Port {Port} is already in use by another app.";
            if (e is SocketException { SocketErrorCode: SocketError.AccessDenied })
                return $"Windows won't let apps use port {Port} (it may be reserved by Hyper-V or WSL).";
        }
        return $"Couldn't start: {ex.Message}";
    }

    private void SetState(NotchLinkState state, string? error)
    {
        State = state;
        Error = error;
        Raise();
    }

    private void Raise()
    {
        if (_disposed) return;
        _ui.TryEnqueue(() => Changed?.Invoke());
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settings.Changed -= Sync;
        // Quit: stop quickly but cleanly, so phones see "going away" and the port is released.
        try { Task.Run(ReconcileAsync).Wait(TimeSpan.FromSeconds(5)); } catch { }
    }
}
