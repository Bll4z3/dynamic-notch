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

    /// <summary>
    /// The chat history (notch-link-chat.db), open also while Notch Link is off so the Phone page can show it. Null if
    /// the database couldn't be opened (then nothing is stored, and messages are only logged).
    /// </summary>
    public ChatStore? Chat { get; }

    /// <summary>A message was stored: one from a phone, or one typed on this PC. UI thread.</summary>
    public event Action<ChatMessage>? ChatMessageAdded;
    /// <summary>Outgoing messages (device id, message ids) moved to a new state: sent, delivered or read. UI thread.</summary>
    public event Action<string, IReadOnlyList<string>, string>? ChatStateChanged;
    /// <summary>A phone (device id) started (true) or stopped (false) typing in the chat (protocol.md typing). UI thread.</summary>
    public event Action<string, bool>? TypingChanged;

    /// <summary>File transfers (Phase 7), either way. Null when there's no history to keep them in.</summary>
    public FileTransfers? Transfers { get; }

    /// <summary>A file transfer moved on (state or progress, coalesced to ~10 a second). UI thread.</summary>
    public event Action<TransferUpdate>? TransferChanged;
    /// <summary>A file from a phone was saved to Downloads\Notch Link: (transfer, phone name). UI thread.</summary>
    public event Action<FileTransfer, string>? FileReceived;

    public NotchLinkService(SettingsService settings)
    {
        _settings = settings;
        _ui = DispatcherQueue.GetForCurrentThread();
        _settings.Changed += Sync;
        Devices.Changed += Raise;
        _codes.Consumed += () => _ui.TryEnqueue(() => PairingCodeUsed?.Invoke());
        try { Chat = new ChatStore(); }
        catch (Exception ex) { NotchLinkLog.Error("Couldn't open the chat history", ex); }
        if (Chat != null)
        {
            Transfers = new FileTransfers(Chat);
            Transfers.Changed += u => { if (!_disposed) _ui.TryEnqueue(() => TransferChanged?.Invoke(u)); };
            Transfers.Received += t =>
            {
                if (_disposed) return;
                string name = Devices.All.FirstOrDefault(d => d.DeviceId == t.DeviceId)?.Name ?? "Phone";
                _ui.TryEnqueue(() => FileReceived?.Invoke(t, name));
            };
            Transfers.MessageStateChanged += (d, ids, s) => { if (!_disposed) _ui.TryEnqueue(() => ChatStateChanged?.Invoke(d, ids, s)); };
            var transfers = Transfers;
            _ = Task.Run(transfers.ResumePending);
        }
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

    // ── Chat (the Phone page) ─────────────────────────────────────────────────────────────────────────────────────

    /// <summary>True when this phone is connected right now.</summary>
    public bool IsConnected(string deviceId) => _server?.IsConnected(deviceId) == true;

    /// <summary>
    /// Stores what the user typed as a text or link message and sends it if the phone is connected; otherwise it waits
    /// in the offline queue for the phone's next hello. Raises <see cref="ChatMessageAdded"/> at once (queued) and
    /// <see cref="ChatStateChanged"/> when it's sent and acked. Null if there's nothing to send or no history.
    /// </summary>
    public async Task<ChatMessage?> SendTextAsync(string deviceId, string text)
    {
        var chat = Chat;
        var draft = ChatMessage.Compose(deviceId, text);
        if (chat == null || draft == null) return null;
        var stored = await Task.Run(() => chat.InsertOutgoing(draft));
        ChatMessageAdded?.Invoke(stored);
        var server = _server;
        if (server != null) _ = Task.Run(async () =>
        {
            try { await server.DeliverAsync(stored); }
            catch (Exception ex) { NotchLinkLog.Error("Sending a message", ex); }
        });
        return stored;
    }

    /// <summary>
    /// Sends a file (dropped on the Phone page, picked, or from the Shelf): it shows at once as "preparing", is hashed
    /// and previewed in the background, then offered (file_offer + HTTPS, protocol.md §8), now or when the phone next
    /// connects. Null if the file is gone or there's no history.
    /// </summary>
    public async Task<ChatMessage?> QueueFileAsync(string deviceId, string path, string mime)
    {
        var transfers = Transfers;
        if (transfers == null) return null;
        ChatMessage? stored;
        try { stored = await Task.Run(() => transfers.Queue(deviceId, path, mime)); }
        catch (Exception ex) { NotchLinkLog.Error($"Queueing {path}", ex); return null; }
        if (stored != null) ChatMessageAdded?.Invoke(stored);
        return stored;
    }

    /// <summary>Stops a transfer (either way) on both sides.</summary>
    public Task CancelTransferAsync(string deviceId, string fileId, bool outgoing) =>
        Transfers is { } t ? Task.Run(() => t.CancelAsync(deviceId, fileId, outgoing)) : Task.CompletedTask;

    /// <summary>Folder received files are saved to (Downloads\Notch Link).</summary>
    public string? ReceivedFolder => Transfers?.Folder;

    /// <summary>The user has seen this thread: marks its messages read and tells the phone (now, or after it reconnects).</summary>
    public async Task MarkReadAsync(string deviceId)
    {
        var chat = Chat;
        if (chat == null) return;
        try
        {
            int n = await Task.Run(() => chat.MarkIncomingRead(deviceId));
            var server = _server;
            if (n > 0 && server != null) await Task.Run(() => server.SendReadAcksAsync(deviceId));
        }
        catch (Exception ex) { NotchLinkLog.Error("Marking messages read", ex); }
    }

    public Task<List<ChatMessage>> LoadPageAsync(string deviceId, long? beforeSeq, int limit = 50) =>
        Chat is { } chat ? Task.Run(() => chat.Page(deviceId, beforeSeq, limit)) : Task.FromResult(new List<ChatMessage>());

    public Task<int> UnreadCountAsync(string deviceId) =>
        Chat is { } chat ? Task.Run(() => chat.UnreadCount(deviceId)) : Task.FromResult(0);

    public Task<Dictionary<string, long>> LastActivityAsync() =>
        Chat is { } chat ? Task.Run(chat.LastActivity) : Task.FromResult(new Dictionary<string, long>());

    /// <summary>
    /// Removes a message from the thread on this PC only (an unsent one also leaves the queue). A file still moving is
    /// cancelled first; a received file stays in Downloads.
    /// </summary>
    public async Task DeleteMessageAsync(ChatMessage m)
    {
        if (Chat is not { } chat) return;
        if (m.Kind == Protocol.MessageKinds.File && m.FileId != null && Transfers is { } transfers)
            await Task.Run(() => transfers.CancelAsync(m.DeviceId, m.FileId, m.Outgoing));
        await Task.Run(() => chat.Delete(m.DeviceId, m.Seq));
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
            server = new NotchLinkServer(_identity.Value, _certificate.Value, Devices, _codes) { ApprovalHandler = RequestApprovalAsync, Chat = Chat, Transfers = Transfers };
        }
        catch (Exception ex)
        {
            NotchLinkLog.Error("Notch Link certificate", ex);
            SetState(NotchLinkState.Failed, "Couldn't create the encryption certificate: " + ex.Message);
            return;
        }
        server.SessionsChanged += Raise;
        server.MessageStored += m => { if (!_disposed) _ui.TryEnqueue(() => ChatMessageAdded?.Invoke(m)); };
        server.OutgoingStateChanged += (d, ids, s) => { if (!_disposed) _ui.TryEnqueue(() => ChatStateChanged?.Invoke(d, ids, s)); };
        server.Typing += (d, active) => { if (!_disposed) _ui.TryEnqueue(() => TypingChanged?.Invoke(d, active)); };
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
        Transfers?.Dispose();
        if (_server == null) Chat?.Dispose();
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
