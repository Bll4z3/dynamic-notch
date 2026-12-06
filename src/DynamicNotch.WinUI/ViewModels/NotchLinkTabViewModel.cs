using System.Diagnostics;
using DynamicNotch.NotchLink;
using DynamicNotch.Services;

namespace DynamicNotch.ViewModels;

/// <summary>"Notch Link" settings tab: the on/off switch, the server status, pairing, paired phones, this PC's addresses and the firewall rule.</summary>
public sealed class NotchLinkTabViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly NotchLinkService _link;
    private FirewallState _firewall = FirewallState.Unknown;
    private bool _publicNetwork, _firewallBusy;

    public NotchLinkTabViewModel(SettingsService settings, NotchLinkService link)
    {
        _settings = settings;
        _link = link;
        _link.Changed += () =>
        {
            foreach (var n in new[] { nameof(Enabled), nameof(StatusText), nameof(StatusKind), nameof(AddressText), nameof(CanRetry), nameof(CanSendTest), nameof(CanPair) }) OnPropertyChanged(n);
            if (_link.State == NotchLinkState.Running) _ = RefreshFirewallAsync();
            else if (_pairing != null) { EndPairing(); SetPairingStatus("", 0); }
            OnDevicesChanged(); // Changed also covers paired / unpaired / connected
        };
        _link.PairingCodeUsed += OnPairingCodeUsed;
    }

    public bool Enabled
    {
        get => _settings.Current.NotchLinkEnabled;
        set
        {
            if (value == _settings.Current.NotchLinkEnabled) return;
            _settings.Update(s => s.NotchLinkEnabled = value);
            OnPropertyChanged();
        }
    }

    public string StatusText => _link.State switch
    {
        NotchLinkState.Off => "Off",
        NotchLinkState.Starting => "Starting…",
        NotchLinkState.Failed => _link.Error ?? "Couldn't start",
        _ => (_link.ConnectedCount switch
        {
            0 => "Running · no phone connected",
            1 => $"Running · {_link.ConnectedNames.FirstOrDefault()} connected",
            int n => $"Running · {n} phones connected",
        }) + (_link.IsAdvertising ? "" : " · not discoverable (use the IP)"),
    };

    /// <summary>1 running, 0 off / starting, -1 failed.</summary>
    public int StatusKind => _link.State switch { NotchLinkState.Running => 1, NotchLinkState.Failed => -1, _ => 0 };
    public bool CanRetry => _link.State == NotchLinkState.Failed;
    public void Retry() => _link.Retry();

    /// <summary>This PC's local addresses with the port, for typing into the phone by hand.</summary>
    public string AddressText
    {
        get
        {
            if (_link.State != NotchLinkState.Running) return "";
            var ips = NotchLinkNetwork.LocalIPv4();
            return ips.Count == 0 ? "No network connection" : string.Join("   ", ips.Select(ip => $"{ip}:{_link.Port}"));
        }
    }

    public string FirewallText => _firewall switch
    {
        FirewallState.Allowed when _publicNetwork => "Allowed on Private networks, but this network is set to Public. Set it to Private in Windows Settings ▸ Network & internet.",
        FirewallState.Allowed => "Phones on your Private (home) network can connect.",
        FirewallState.Blocked => "Windows Firewall is blocking Dynamic Notch. Allow it to let your phone connect.",
        FirewallState.Missing => "Windows Firewall may block your phone. Allow it once (asks for administrator permission).",
        _ => "Couldn't check Windows Firewall.",
    };

    /// <summary>1 allowed, 0 unknown, -1 needs action.</summary>
    public int FirewallKind => _firewall switch
    {
        FirewallState.Allowed when !_publicNetwork => 1,
        FirewallState.Allowed or FirewallState.Unknown => 0,
        _ => -1,
    };

    public bool CanAllowFirewall => _firewall is FirewallState.Missing or FirewallState.Blocked && !_firewallBusy;

    public async Task RefreshFirewallAsync()
    {
        var (state, pub) = await Task.Run(() => (FirewallRule.Check(), FirewallRule.OnPublicNetworkOnly()));
        _firewall = state;
        _publicNetwork = pub;
        foreach (var n in new[] { nameof(FirewallText), nameof(FirewallKind), nameof(CanAllowFirewall) }) OnPropertyChanged(n);
    }

    public async Task AllowFirewallAsync()
    {
        if (_firewallBusy) return;
        _firewallBusy = true;
        OnPropertyChanged(nameof(CanAllowFirewall));
        try { await FirewallRule.AddAsync(); }
        finally
        {
            _firewallBusy = false;
            await RefreshFirewallAsync();
        }
    }

    // ---- Temporary test message (until the Phone page in Phase 5) ----

    public bool CanSendTest => _link.State == NotchLinkState.Running && _link.ConnectedCount > 0;

    private string _testResult = "";
    public string TestResult { get => _testResult; private set => Set(ref _testResult, value); }

    /// <summary>Sends a text message to the connected phone. True if it went out (the box can be cleared).</summary>
    public async Task<bool> SendTestAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        int n = await _link.SendTestMessageAsync(text);
        TestResult = n switch
        {
            0 => "No phone is connected.",
            1 => $"Sent to {_link.ConnectedNames.FirstOrDefault() ?? "the phone"}.",
            _ => $"Sent to {n} phones.",
        };
        return n > 0;
    }

    public void OpenLogFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(NotchLinkLog.Folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{NotchLinkLog.Folder}\"") { UseShellExecute = true });
        }
        catch { }
    }

    // ---- Pairing ----

    /// <summary>The pairing code on show (QR code, code, countdown), or null.</summary>
    public PairingOffer? Pairing
    {
        get => _pairing;
        private set
        {
            if (ReferenceEquals(_pairing, value)) return;
            _pairing = value;
            using var gen = new QRCoder.QRCodeGenerator();
            QrPng = value == null ? null
                : new QRCoder.PngByteQRCode(gen.CreateQrCode(value.Uri, QRCoder.QRCodeGenerator.ECCLevel.M)).GetGraphic(8);
            OnPropertyChanged();
            OnPropertyChanged(nameof(PairingCountdown));
        }
    }
    private PairingOffer? _pairing;

    /// <summary>The pairing URI as a QR code image (PNG bytes, black on white so any phone camera reads it).</summary>
    public byte[]? QrPng { get; private set; }

    /// <summary>"Expires in 1:42".</summary>
    public string PairingCountdown
    {
        get
        {
            if (_pairing == null) return "";
            var left = _pairing.Expires - DateTimeOffset.UtcNow;
            if (left < TimeSpan.Zero) left = TimeSpan.Zero;
            return $"Expires in {(int)left.TotalMinutes}:{left.Seconds:00}";
        }
    }

    /// <summary>A line under the Pair button: the code was used / ran out / a phone was paired. Empty = none.</summary>
    public string PairingStatus { get => _pairingStatus; private set => Set(ref _pairingStatus, value); }
    private string _pairingStatus = "";
    /// <summary>1 good news (paired), -1 a problem, 0 neutral.</summary>
    public int PairingStatusKind { get => _pairingStatusKind; private set => Set(ref _pairingStatusKind, value); }
    private int _pairingStatusKind;

    public bool CanPair => _link.State == NotchLinkState.Running;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _tick;
    private HashSet<string> _devicesBeforePairing = new();

    public void StartPairing()
    {
        var offer = _link.StartPairing();
        if (offer == null) return;
        _devicesBeforePairing = _link.Devices.All.Select(d => d.DeviceId).ToHashSet();
        SetPairingStatus("", 0);
        Pairing = offer;
        if (_tick == null)
        {
            _tick = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            _tick.Interval = TimeSpan.FromSeconds(1);
            _tick.Tick += (_, _) => OnTick();
        }
        _tick.Start();
    }

    public void CancelPairing()
    {
        _link.CancelPairing();
        EndPairing();
        SetPairingStatus("", 0);
    }

    /// <summary>Copies the pairing link (for a debug phone app or the emulator), kept out of clipboard history.</summary>
    public void CopyPairingLink()
    {
        if (_pairing == null) return;
        try
        {
            var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(_pairing.Uri);
            Windows.ApplicationModel.DataTransfer.Clipboard.SetContentWithOptions(package,
                new Windows.ApplicationModel.DataTransfer.ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            SetPairingStatus("Pairing link copied.", 0);
        }
        catch { SetPairingStatus("Couldn't copy the link.", -1); }
    }

    private void OnTick()
    {
        if (_pairing == null) { _tick?.Stop(); return; }
        if (DateTimeOffset.UtcNow > _pairing.Expires)
        {
            _link.CancelPairing();
            EndPairing();
            SetPairingStatus("The code expired. Make a new one to pair a phone.", -1);
            return;
        }
        OnPropertyChanged(nameof(PairingCountdown));
    }

    private void EndPairing()
    {
        _tick?.Stop();
        Pairing = null;
    }

    private void OnPairingCodeUsed()
    {
        if (_pairing == null) return;
        EndPairing();
        SetPairingStatus("Code scanned. Allow the phone in the notch to finish pairing.", 0);
    }

    private void SetPairingStatus(string text, int kind)
    {
        PairingStatus = text;
        PairingStatusKind = kind;
    }

    // ---- Paired devices ----

    public sealed record DeviceRow(string DeviceId, string Name, string Detail, bool Connected);

    public IReadOnlyList<DeviceRow> Devices
    {
        get
        {
            var connected = _link.ConnectedDeviceIds.ToHashSet();
            return _link.Devices.All.Select(d =>
            {
                bool on = connected.Contains(d.DeviceId);
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(d.Model)) parts.Add(d.Model!);
                parts.Add($"Paired {d.PairedAt.LocalDateTime:d MMM yyyy}");
                parts.Add(on ? "Connected" : d.LastSeen is { } seen ? $"Last seen {Ago(seen)}" : "Not connected yet");
                return new DeviceRow(d.DeviceId, d.Name, string.Join(" · ", parts), on);
            }).ToList();
        }
    }

    public Task UnpairAsync(string deviceId) => _link.UnpairAsync(deviceId);

    private void OnDevicesChanged()
    {
        OnPropertyChanged(nameof(Devices));
        var added = _link.Devices.All.FirstOrDefault(d => !_devicesBeforePairing.Contains(d.DeviceId));
        if (added != null)
        {
            _devicesBeforePairing.Add(added.DeviceId);
            EndPairing();
            SetPairingStatus($"Paired with {added.Name}.", 1);
        }
    }

    private static string Ago(DateTimeOffset t)
    {
        var d = DateTimeOffset.Now - t;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return $"{(int)d.TotalMinutes} min ago";
        if (d.TotalDays < 1) return $"{(int)d.TotalHours} h ago";
        return t.LocalDateTime.ToString("d MMM yyyy");
    }
}
