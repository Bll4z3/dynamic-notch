using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DynamicNotch.NotchLink;

internal static class NotchLinkNetwork
{
    /// <summary>
    /// Up, non-virtual Wi-Fi / Ethernet adapters' IPv4 addresses (no loopback, Hyper-V, WSL, VPN or VM adapters), best
    /// first: Wi-Fi / Ethernet with a gateway. Used for the pairing QR code and Settings' "connect by hand" line.
    /// </summary>
    public static List<string> LocalIPv4()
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
