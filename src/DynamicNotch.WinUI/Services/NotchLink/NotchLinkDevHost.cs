using System.IO;

namespace DynamicNotch.NotchLink;

/// <summary>
/// Dev: <c>DynamicNotch.exe --notchlink-server [--seconds N] [--loopback] [--greet "text"] [--send-file path] [--pair] [--auto-allow] [--port N]</c>
/// runs only the Notch Link server and mDNS advertisement, headless, alongside a running notch (it skips the
/// single-instance check and the UI, and ignores the Settings switch). It uses the same certificate and paired devices
/// as the app. Output goes to the Notch Link log. Stops after N seconds (default 300) or when the process is ended.
/// --loopback listens on 127.0.0.1 only (no Windows Firewall prompt; the phone can't reach it, the emulator can at 10.0.2.2).
/// --pair makes a pairing code and writes the pairing link to notch-link-pair.txt in the log folder (and the log),
/// renewed every 2 minutes. --auto-allow allows every pairing request with a valid code (there's no notch to ask).
/// --send-file offers that file to each phone when it connects. Files phones send land in notch-link-dev-files in the
/// data folder (not Downloads), and the history in notch-link-chat-dev.db.
/// Test it with scripts/notchlink-test.ps1.
/// </summary>
internal static class NotchLinkDevHost
{
    public static void Run(string[] args)
    {
        int seconds = 300;
        int i = Array.FindIndex(args, a => a.Equals("--seconds", StringComparison.OrdinalIgnoreCase));
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var s)) seconds = Math.Clamp(s, 5, 24 * 3600);
        bool Has(string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);
        // --port N: another port, e.g. while the notch itself already serves 52525.
        int port = Protocol.ProtocolInfo.Port;
        int pi = Array.FindIndex(args, a => a.Equals("--port", StringComparison.OrdinalIgnoreCase));
        if (pi >= 0 && pi + 1 < args.Length && int.TryParse(args[pi + 1], out var pv) && pv is > 0 and < 65536) port = pv;

        NotchLinkLog.Info($"--- Dev server (--notchlink-server) for {seconds} s ---");
        var identity = NotchLinkIdentity.LoadOrCreate();
        using var certificate = NotchLinkCertificate.LoadOrCreate();
        var devices = new PairedDevices();
        var codes = new PairingCodes();
        // Its own history file, so test traffic stays out of the Phone page.
        using var chat = new ChatStore(Path.Combine(Services.SettingsService.DataFolder, "notch-link-chat-dev.db"));
        // Received test files land in the data folder, not the real Downloads\Notch Link.
        using var transfers = new FileTransfers(chat, Path.Combine(Services.SettingsService.DataFolder, "notch-link-dev-files"));
        transfers.Received += t => NotchLinkLog.Info($"Dev server: received file saved to {t.Path}");
        transfers.ResumePending();
        bool loopback = Has("--loopback"), autoAllow = Has("--auto-allow");
        var server = new NotchLinkServer(identity, certificate, devices, codes, port)
        {
            LoopbackOnly = loopback,
            Chat = chat,
            Transfers = transfers,
            ApprovalHandler = (a, _) =>
            {
                NotchLinkLog.Info($"Dev server: {(autoAllow ? "allowing" : "denying (no --auto-allow)")} pairing for {a.DeviceName}");
                return Task.FromResult<bool?>(autoAllow);
            },
        };
        var mdns = new MdnsAdvertiser();
        // --greet "text": send this message to each phone shortly after it connects (tests PC → phone headless).
        int g = Array.FindIndex(args, a => a.Equals("--greet", StringComparison.OrdinalIgnoreCase));
        string? greet = g >= 0 && g + 1 < args.Length ? args[g + 1] : null;
        // --send-file <path>: offer this file to each phone shortly after it connects (tests PC → phone transfers).
        int sf = Array.FindIndex(args, a => a.Equals("--send-file", StringComparison.OrdinalIgnoreCase));
        string? sendFile = sf >= 0 && sf + 1 < args.Length ? Path.GetFullPath(args[sf + 1]) : null;
        if (sendFile != null && !File.Exists(sendFile)) { NotchLinkLog.Warn($"Dev server: --send-file {sendFile} doesn't exist"); sendFile = null; }
        var sentFileTo = new HashSet<string>();
        int lastCount = 0;
        if (greet != null || sendFile != null)
            server.SessionsChanged += () =>
            {
                int count = server.ConnectedCount;
                bool more = count > lastCount;
                lastCount = count;
                // After hello_ok has gone out (SessionsChanged is raised just before it).
                if (more) _ = Task.Delay(1500).ContinueWith(async _ =>
                {
                    foreach (var id in server.ConnectedDeviceIds)
                    {
                        if (greet != null && ChatMessage.Compose(id, greet) is { } m) await server.DeliverAsync(chat.InsertOutgoing(m));
                        // Once per phone per run: a reconnect resumes the same transfer rather than starting another.
                        if (sendFile != null && sentFileTo.Add(id)) transfers.Queue(id, sendFile, MimeOf(sendFile));
                    }
                });
            };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            server.StartAsync().GetAwaiter().GetResult();
            mdns.StartAsync(identity.PcName, identity.PcId, server.Port, Protocol.ProtocolInfo.Version).GetAwaiter().GetResult();
            NotchLinkLog.Info($"Firewall: {FirewallRule.Check()}");
            if (Has("--pair"))
            {
                // A fresh code whenever the last one was used or ran out.
                string pairFile = Path.Combine(NotchLinkLog.Folder, "notch-link-pair.txt");
                while (!stop.IsCancellationRequested)
                {
                    var (code, expires) = codes.Create();
                    var ips = loopback ? new List<string> { "127.0.0.1", "10.0.2.2" } : NotchLinkNetwork.LocalIPv4();
                    string uri = PairingCodes.BuildUri(identity.PcId, identity.PcName, ips, server.Port, certificate.Fingerprint, code, expires);
                    Directory.CreateDirectory(NotchLinkLog.Folder);
                    File.WriteAllText(pairFile, uri);
                    NotchLinkLog.Info($"Dev server: pairing link written to {pairFile}");
                    while (!stop.IsCancellationRequested && codes.HasLiveCode) stop.Token.WaitHandle.WaitOne(500);
                }
            }
            else stop.Token.WaitHandle.WaitOne();
        }
        catch (Exception ex) { NotchLinkLog.Error("Dev server failed", ex); }
        finally
        {
            mdns.StopAsync().GetAwaiter().GetResult();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static string MimeOf(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg", ".png" => "image/png", ".gif" => "image/gif", ".webp" => "image/webp",
        ".mp4" => "video/mp4", ".mov" => "video/quicktime", ".mkv" => "video/x-matroska", ".pdf" => "application/pdf",
        ".txt" => "text/plain", ".zip" => "application/zip", _ => "application/octet-stream",
    };
}
