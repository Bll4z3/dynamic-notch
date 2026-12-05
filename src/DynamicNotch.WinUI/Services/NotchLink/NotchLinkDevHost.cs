namespace DynamicNotch.NotchLink;

/// <summary>
/// Dev: <c>DynamicNotch.exe --notchlink-server [--seconds N] [--loopback] [--greet "text"]</c> runs only the Notch Link server and mDNS advertisement,
/// headless, alongside a running notch (it skips the single-instance check and the UI, and ignores the Settings switch).
/// Output goes to the Notch Link log. Stops after N seconds (default 300) or when the process is ended.
/// --loopback listens on 127.0.0.1 only (no Windows Firewall prompt; the phone can't reach it). Test it with
/// scripts/notchlink-test.ps1.
/// </summary>
internal static class NotchLinkDevHost
{
    public static void Run(string[] args)
    {
        int seconds = 300;
        int i = Array.FindIndex(args, a => a.Equals("--seconds", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var s)) seconds = Math.Clamp(s, 5, 24 * 3600);

        NotchLinkLog.Info($"--- Dev server (--notchlink-server) for {seconds} s ---");
        var identity = NotchLinkIdentity.LoadOrCreate();
        bool loopback = args.Contains("--loopback", StringComparer.OrdinalIgnoreCase);
        var server = new NotchLinkServer(identity) { LoopbackOnly = loopback };
        var mdns = new MdnsAdvertiser();
        // --greet "text": send this message to each phone shortly after it connects (tests PC → phone headless).
        int g = Array.FindIndex(args, a => a.Equals("--greet", StringComparison.OrdinalIgnoreCase));
        string? greet = g >= 0 && g + 1 < args.Length ? args[g + 1] : null;
        int lastCount = 0;
        if (greet != null)
            server.SessionsChanged += () =>
            {
                int count = server.ConnectedCount;
                bool more = count > lastCount;
                lastCount = count;
                // After hello_ok has gone out (SessionsChanged is raised just before it).
                if (more) _ = Task.Delay(1500).ContinueWith(_ => server.SendTextAsync(greet));
            };
        try
        {
            server.StartAsync().GetAwaiter().GetResult();
            mdns.StartAsync(identity.PcName, identity.PcId, server.Port, Protocol.ProtocolInfo.Version).GetAwaiter().GetResult();
            NotchLinkLog.Info($"Firewall: {FirewallRule.Check()}");
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
        }
        catch (Exception ex) { NotchLinkLog.Error("Dev server failed", ex); }
        finally
        {
            mdns.StopAsync().GetAwaiter().GetResult();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
