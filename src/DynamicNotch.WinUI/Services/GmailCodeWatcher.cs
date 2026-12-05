using System.IO;
using System.Net.NetworkInformation;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using MimeKit;

namespace DynamicNotch.Services;

public enum GmailStatus { Off, Connecting, Listening, Rejected, Retrying }
public enum GmailTestResult { Works, Rejected, Unreachable }

/// <summary>
/// Watches a Gmail inbox for new sign-in codes over IMAP IDLE (imap.gmail.com:993, TLS), signed in with the address and
/// an app password. The inbox is opened read-only (EXAMINE) and bodies are fetched with BODY.PEEK, so nothing is ever
/// marked read, moved or changed. Only mail that arrives while it's connected, and is under 10 minutes old, is read; its
/// text (or HTML turned into text) goes through <see cref="OtpExtractor"/>. IDLE is renewed every 9 minutes; a dropped
/// connection reconnects with backoff (and at once when the network comes back); a rejected password stops it until the
/// settings change. Nothing it reads, and never the password, is logged.
/// </summary>
public sealed class GmailCodeWatcher : IDisposable
{
    private static readonly TimeSpan[] Backoff =
    {
        TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30),
        TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5),
    };
    private const int ClientTimeoutMs = 30_000;
    private const int MaxBodyChars = 200_000;

    private CancellationTokenSource? _run;
    private volatile CancellationTokenSource? _kick; // the current connection; cancelled to reconnect at once
    private volatile GmailStatus _status = GmailStatus.Off;

    public GmailStatus Status => _status;
    /// <summary>When the next reconnect is due (Retrying only).</summary>
    public DateTime? RetryAt { get; private set; }

    /// <summary>Raised on the UI thread.</summary>
    public event Action? StatusChanged;
    /// <summary>(sender, code), raised on the UI thread.</summary>
    public event Action<string, string>? CodeFound;

    public GmailCodeWatcher()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
    }

    public bool IsRunning => _run != null;

    /// <summary>(Re)start watching. The password is read through <paramref name="password"/> on each connect, not kept.</summary>
    public void Start(string address, Func<string?> password)
    {
        Stop();
        var run = new CancellationTokenSource();
        _run = run;
        _ = Task.Run(() => RunAsync(address, password, run.Token));
    }

    public void Stop()
    {
        var run = _run;
        _run = null;
        if (run != null) { try { run.Cancel(); } catch { } run.Dispose(); }
        SetStatus(GmailStatus.Off);
    }

    /// <summary>Connect, sign in and open the inbox once, then disconnect (Settings ▸ Test connection).</summary>
    public static async Task<GmailTestResult> TestAsync(string address, string password, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            using var client = new ImapClient { Timeout = ClientTimeoutMs };
            await ConnectAsync(client, address, password, timeout.Token);
            await client.DisconnectAsync(true, timeout.Token);
            return GmailTestResult.Works;
        }
        catch (AuthenticationException) { return GmailTestResult.Rejected; }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Gmail test failed: {ex.GetType().Name}");
            return GmailTestResult.Unreachable;
        }
    }

    private static async Task ConnectAsync(ImapClient client, string address, string password, CancellationToken ct)
    {
        await client.ConnectAsync(AppConfig.GmailImapHost, AppConfig.GmailImapPort, SecureSocketOptions.SslOnConnect, ct);
        await client.AuthenticateAsync(address, password, ct);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly, ct);
    }

    private async Task RunAsync(string address, Func<string?> getPassword, CancellationToken ct)
    {
        int failures = 0;
        while (!ct.IsCancellationRequested)
        {
            using var kick = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _kick = kick;
            bool kicked = false;
            try
            {
                SetStatus(GmailStatus.Connecting);
                string? password = getPassword();
                if (string.IsNullOrEmpty(password)) { SetStatus(GmailStatus.Rejected); return; }
                using var client = new ImapClient { Timeout = ClientTimeoutMs };
                await ConnectAsync(client, address, password, kick.Token);
                password = null;
                failures = 0;
                SetStatus(GmailStatus.Listening);
                await WatchAsync(client, kick.Token);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { kicked = true; } // network changed: reconnect now
            catch (AuthenticationException)
            {
                // A wrong or revoked app password: don't retry it into a lockout. Settings restarts us.
                if (!ct.IsCancellationRequested) SetStatus(GmailStatus.Rejected);
                return;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Gmail watcher dropped: {ex.GetType().Name}");
            }
            finally { _kick = null; }

            if (ct.IsCancellationRequested) return;
            var wait = kicked ? TimeSpan.FromSeconds(2) : Backoff[Math.Min(failures, Backoff.Length - 1)];
            if (!kicked) failures++;
            RetryAt = DateTime.Now + wait;
            SetStatus(GmailStatus.Retrying);
            try { await Task.Delay(wait, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task WatchAsync(ImapClient client, CancellationToken ct)
    {
        var inbox = client.Inbox;
        uint next = inbox.UidNext?.Id ?? await LastUidAsync(inbox, ct) + 1;

        CancellationTokenSource? done = null;
        bool arrived = false;
        void OnCountChanged(object? sender, EventArgs e)
        {
            arrived = true;
            try { done?.Cancel(); } catch { }
        }
        inbox.CountChanged += OnCountChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (client.Capabilities.Contains(ImapCapability.Idle))
                {
                    using var idleDone = new CancellationTokenSource(AppConfig.GmailIdleRefresh);
                    done = idleDone;
                    if (!arrived) await client.IdleAsync(idleDone.Token, ct);
                    done = null;
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(60), ct);
                    await client.NoOpAsync(ct);
                }

                if (arrived)
                {
                    arrived = false;
                    next = await FetchNewAsync(inbox, next, ct);
                }
            }
        }
        finally { inbox.CountChanged -= OnCountChanged; }
    }

    private static async Task<uint> LastUidAsync(IMailFolder inbox, CancellationToken ct)
    {
        if (inbox.Count == 0) return 0;
        var last = await inbox.FetchAsync(inbox.Count - 1, inbox.Count - 1, new FetchRequest(MessageSummaryItems.UniqueId), ct);
        return last.Count > 0 ? last[0].UniqueId.Id : 0;
    }

    /// <summary>Reads mail with a UID from <paramref name="next"/> on; returns the next UID to start from.</summary>
    private async Task<uint> FetchNewAsync(IMailFolder inbox, uint next, CancellationToken ct)
    {
        var range = new UniqueIdRange(new UniqueId(Math.Max(1, next)), UniqueId.MaxValue);
        var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope |
                                       MessageSummaryItems.InternalDate | MessageSummaryItems.BodyStructure);
        var items = await inbox.FetchAsync(range, request, ct);
        foreach (var s in items.OrderBy(i => i.UniqueId.Id))
        {
            if (s.UniqueId.Id < next) continue; // "n:*" always returns the newest message, even if it's older
            next = s.UniqueId.Id + 1;
            if (s.InternalDate is { } at && DateTimeOffset.UtcNow - at > AppConfig.SignInCodeMaxMailAge) continue;

            string subject = s.Envelope?.Subject ?? "";
            string sender = SenderName(s.Envelope?.From);
            OtpMatch? match = null;
            if (s.TextBody != null) match = OtpExtractor.Extract(sender, subject, await PartTextAsync(inbox, s, s.TextBody, ct));
            if (match == null && s.HtmlBody != null)
                match = OtpExtractor.Extract(sender, subject, OtpExtractor.HtmlToText(await PartTextAsync(inbox, s, s.HtmlBody, ct)));
            if (match == null && s.TextBody == null && s.HtmlBody == null) match = OtpExtractor.Extract(sender, subject, "");
            if (match != null)
            {
                var (who, code) = (match.Sender, match.Code);
                Ui.Post(() => CodeFound?.Invoke(who, code));
            }
        }
        return next;
    }

    private static async Task<string> PartTextAsync(IMailFolder inbox, IMessageSummary s, BodyPart part, CancellationToken ct)
    {
        try
        {
            if (await inbox.GetBodyPartAsync(s.UniqueId, part, ct) is TextPart text)
            {
                var t = text.Text ?? "";
                return t.Length > MaxBodyChars ? t[..MaxBodyChars] : t;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not IOException and not ImapProtocolException)
        {
            System.Diagnostics.Debug.WriteLine($"Gmail body read failed: {ex.GetType().Name}");
        }
        return "";
    }

    /// <summary>The From display name ("Google"), else the address's domain ("accounts.example.com").</summary>
    private static string SenderName(InternetAddressList? from)
    {
        var mailbox = from?.Mailboxes.FirstOrDefault();
        if (mailbox == null) return "Email";
        if (!string.IsNullOrWhiteSpace(mailbox.Name)) return mailbox.Name.Trim();
        return string.IsNullOrEmpty(mailbox.Domain) ? "Email" : mailbox.Domain;
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        try { _kick?.Cancel(); } catch { }
    }

    private void SetStatus(GmailStatus s)
    {
        _status = s;
        if (s != GmailStatus.Retrying) RetryAt = null;
        Ui.Post(() => StatusChanged?.Invoke());
    }

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        Stop();
    }
}
