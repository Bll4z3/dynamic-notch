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
    private readonly Lazy<NotchLinkCertificate> _certificate = new(NotchLinkCertificate.LoadOrCreate);
    private readonly PairingCodes _codes = new();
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

    /// <summary>The phones paired with this PC (also while Notch Link is off).</summary>
    public PairedDevices Devices { get; } = new();

    /// <summary>Device ids connected right now.</summary>
    public IReadOnlyList<string> ConnectedDeviceIds => _server?.ConnectedDeviceIds ?? Array.Empty<string>();

    /// <summary>A phone with a valid pairing code is waiting for Allow / Deny. Raised on the UI thread.</summary>
    public event Action<PairApprovalRequest>? ApprovalRequested;
    /// <summary>The request with this key was answered, timed out, or the phone left: take the prompt away. UI thread.</summary>
    public event Action<string>? ApprovalWithdrawn;
    /// <summary>The live pairing code was used, so the QR code in Settings is spent. UI thread.</summary>
    public event Action? PairingCodeUsed;

    public NotchLinkService(SettingsService settings)
    {
        _settings = settings;
        _ui = DispatcherQueue.GetForCurrentThread();
        _settings.Changed += Sync;
        Devices.Changed += Raise;
        _codes.Consumed += () => _ui.TryEnqueue(() => PairingCodeUsed?.Invoke());
    }

    /// <summary>
    /// A new one-time pairing code and the notchlink:// URI for the QR code (protocol.md §7). Null while the server
    /// isn't running.
    /// </summary>
    public PairingOffer? StartPairing()
    {
        if (_server == null || State != NotchLinkState.Running) return null;
        var (code, expires) = _codes.Create();
        var uri = PairingCodes.BuildUri(_identity.Value.PcId, _identity.Value.PcName, NotchLinkNetwork.LocalIPv4(), Port,
            _certificate.Value.Fingerprint, code, expires);
        NotchLinkLog.Info("Pairing code created (valid 2 minutes)");
        return new PairingOffer(code, expires, uri);
    }

    public void CancelPairing() => _codes.Cancel();

    /// <summary>Forgets a phone: its token stops working, and if it's connected it's told and disconnected (4000).</summary>
    public async Task UnpairAsync(string deviceId)
    {
        if (Devices.Remove(deviceId)) NotchLinkLog.Info($"Unpaired device {deviceId} from Settings");
        var server = _server;
        if (server != null) await Task.Run(() => server.DisconnectUnpairedAsync(deviceId));
    }

    /// <summary>Bridges a session's pairing request to the notch prompt (see <see cref="ApprovalRequested"/>).</summary>
    private async Task<bool?> RequestApprovalAsync(PairApproval approval, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = new PairApprovalRequest(approval, Guid.NewGuid().ToString(), v => tcs.TrySetResult(v));
        using (ct.Register(() => tcs.TrySetResult(null)))
        {
            if (!_ui.TryEnqueue(() =>
                {
                    if (ApprovalRequested == null) tcs.TrySetResult(false); // no notch window (headless): deny
                    else ApprovalRequested(request);
                }))
                return false;
            var answer = await tcs.Task;
            _ui.TryEnqueue(() => ApprovalWithdrawn?.Invoke(request.Key));
            NotchLinkLog.Info($"Pairing {approval.DeviceName}: " + answer switch { true => "allowed", false => "denied", _ => "no answer" });
            return answer;
        }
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
        NotchLinkServer server;
        try
        {
            server = new NotchLinkServer(_identity.Value, _certificate.Value, Devices, _codes) { ApprovalHandler = RequestApprovalAsync };
        }
        catch (Exception ex)
        {
            NotchLinkLog.Error("Notch Link certificate", ex);
            SetState(NotchLinkState.Failed, "Couldn't create the encryption certificate: " + ex.Message);
            return;
        }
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
        _codes.Cancel();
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
        if (_certificate.IsValueCreated && _server == null) _certificate.Value.Dispose(); // drops its temporary key container
    }
}

/// <summary>
/// A pairing request waiting in the notch: who is asking, a key for the prompt, and <see cref="Answer"/> (true =
/// Allow, false = Deny). Answering twice, or after it timed out, does nothing.
/// </summary>
public sealed class PairApprovalRequest
{
    private readonly Action<bool> _answer;

    public PairApproval Device { get; }
    public string Key { get; }

    internal PairApprovalRequest(PairApproval device, string key, Action<bool> answer)
    {
        Device = device;
        Key = key;
        _answer = answer;
    }

    public void Answer(bool allow) => _answer(allow);
}
