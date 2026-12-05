using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using DynamicNotch.NotchLink;
using DynamicNotch.Services;

namespace DynamicNotch.ViewModels;

/// <summary>"Notch Link" settings tab: the on/off switch, the server status, this PC's addresses and the firewall rule.</summary>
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
            foreach (var n in new[] { nameof(Enabled), nameof(StatusText), nameof(StatusKind), nameof(AddressText), nameof(CanRetry), nameof(CanSendTest) }) OnPropertyChanged(n);
            if (_link.State == NotchLinkState.Running) _ = RefreshFirewallAsync();
        };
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
            var ips = LocalIPv4();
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

    /// <summary>Up, non-virtual Wi-Fi / Ethernet adapters' IPv4 addresses (no loopback, Hyper-V, WSL, VPN or VM adapters).</summary>
    private static List<string> LocalIPv4()
    {
        var result = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.GigabitEthernet)) continue;
                var d = (nic.Description + " " + nic.Name).ToLowerInvariant();
                if (new[] { "virtual", "hyper-v", "vethernet", "vmware", "virtualbox", "wsl", "loopback", "tap-", "wireguard", "tailscale" }.Any(d.Contains)) continue;
                var props = nic.GetIPProperties();
                if (props.GatewayAddresses.Count == 0) continue; // a real LAN has a router
                foreach (var a in props.UnicastAddresses)
                    if (a.Address.AddressFamily == AddressFamily.InterNetwork && !a.Address.ToString().StartsWith("169.254."))
                        result.Add(a.Address.ToString());
            }
        }
        catch { }
        return result;
    }
}
