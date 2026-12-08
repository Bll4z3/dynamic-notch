using System.ComponentModel;
using System.Diagnostics;

namespace DynamicNotch.NotchLink;

public enum FirewallState { Unknown, Allowed, Missing, Blocked }

/// <summary>
/// The Windows Firewall rule that lets phones reach Notch Link: inbound TCP 52525 for this exe, on Private and Domain
/// networks only (not Public Wi-Fi). The setup adds it (installer task); a portable or dev copy can add it from
/// Settings ▸ Notch Link, which asks for administrator permission once. Reading the rules needs no admin rights.
/// Keep <see cref="RuleName"/> in step with installer/DynamicNotch.iss.
/// </summary>
public static class FirewallRule
{
    public const string RuleName = "Dynamic Notch (Notch Link)";
    private const int ProtocolTcp = 6, DirectionIn = 1, ActionBlock = 0, ActionAllow = 1;
    private const int ProfileDomain = 1, ProfilePrivate = 2, ProfilePublic = 4;

    public static string ExePath => Environment.ProcessPath ?? "";

    /// <summary>
    /// Allowed: our rule exists for this exe. Blocked: an inbound block rule for this exe exists (someone pressed Cancel
    /// on Windows' "allow access?" prompt; block rules beat allow rules). Missing: neither.
    /// </summary>
    public static FirewallState Check()
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
            bool ours = false, blocked = false;
            foreach (dynamic rule in policy.Rules)
            {
                if (!(bool)rule.Enabled || (int)rule.Direction != DirectionIn) continue;
                string? app = rule.ApplicationName;
                if (app == null || !string.Equals(app, ExePath, StringComparison.OrdinalIgnoreCase)) continue;
                int action = (int)rule.Action;
                if (action == ActionBlock) blocked = true;
                else if (action == ActionAllow && (string)rule.Name == RuleName) ours = true;
            }
            return blocked ? FirewallState.Blocked : ours ? FirewallState.Allowed : FirewallState.Missing;
        }
        catch (Exception ex)
        {
            NotchLinkLog.Error("Firewall check failed", ex);
            return FirewallState.Unknown;
        }
    }

    /// <summary>True when every active network is Public, where the rule doesn't apply.</summary>
    public static bool OnPublicNetworkOnly()
    {
        try
        {
            dynamic policy = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2")!)!;
            int current = (int)policy.CurrentProfileTypes;
            return (current & ProfilePublic) != 0 && (current & (ProfilePrivate | ProfileDomain)) == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Adds the rule (replacing any inbound rules for this exe, including block rules from a cancelled Windows prompt).
    /// Shows the UAC prompt. Returns false if the user said no or it failed.
    /// </summary>
    public static async Task<bool> AddAsync()
    {
        string exe = ExePath;
        string cmd =
            $"netsh advfirewall firewall delete rule name=all dir=in program=\"{exe}\" >nul 2>&1 & " +
            $"netsh advfirewall firewall delete rule name=\"{RuleName}\" program=\"{exe}\" >nul 2>&1 & " + // other copies keep theirs
            $"netsh advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow protocol=TCP localport={Protocol.ProtocolInfo.Port} " +
            $"program=\"{exe}\" profile=private,domain enable=yes description=\"Lets your paired phone connect to Dynamic Notch (Notch Link).\"";
        try
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + cmd)
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p == null) return false;
            await p.WaitForExitAsync();
            bool ok = Check() == FirewallState.Allowed;
            NotchLinkLog.Info(ok ? $"Firewall rule added for {exe}" : $"Firewall rule not added (exit code {p.ExitCode})");
            return ok;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) // the user pressed No on the UAC prompt
        {
            NotchLinkLog.Info("Firewall rule: administrator permission declined");
            return false;
        }
        catch (Exception ex)
        {
            NotchLinkLog.Error("Firewall rule add failed", ex);
            return false;
        }
    }
}
