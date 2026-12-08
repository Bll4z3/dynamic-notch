using System.IO;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DynamicNotch.Services;

public enum NotificationAccess
{
    Unknown,
    /// <summary>Running without package identity (plain debug run) — the API is unavailable.</summary>
    NoPackageIdentity,
    Denied,
    Allowed,
    Unavailable,
}

/// <summary>
/// Mirrors new Windows toast notifications as pills using UserNotificationListener. Requires
/// package identity (an MSIX install, or the setup's identity package) and the user's permission; when either is missing, the rest of the
/// app keeps working and <see cref="Access"/> explains why.
/// </summary>
public sealed class NotificationService : IDisposable
{
    private UserNotificationListener? _listener;
    private readonly HashSet<uint> _seen = new();
    private DispatcherTimer? _poll;
    private bool _eventMode;
    private bool _busy;

    public NotificationAccess Access { get; private set; } = NotificationAccess.Unknown;

    public event Action<PillRequest>? Pill;
    public event Action<NotificationAccess>? AccessChanged;

    /// <summary>Set by App: where sign-in codes found in toasts go, and the setting that turns that on.</summary>
    public SignInCodeService? Codes { get; set; }
    public SettingsService? Settings { get; set; }

    /// <summary>Name of the identity package the setup registers (Package\Identity\AppxManifest.xml).</summary>
    private const string IdentityPackageName = "DynamicNotch.Desktop";

    public static bool HasPackageIdentity()
    {
        try { return Package.Current?.Id != null; }
        catch { return false; }
    }

    /// <summary>
    /// A real MSIX install (make-msix / register-dev): files live in the package, which owns Start entry, startup task and
    /// updates. False for unpackaged runs and for copies installed by the setup, whose identity package only lends the
    /// exe an identity (for app notifications) while the files stay in the install folder and update in place.
    /// </summary>
    public static bool IsFullPackage()
    {
        try { return Package.Current?.Id is { } id && id.Name != IdentityPackageName; }
        catch { return false; }
    }

    /// <summary>Must be called on the UI thread (RequestAccessAsync shows a consent prompt).</summary>
    public async Task StartAsync()
    {
        if (!HasPackageIdentity()) { SetAccess(NotificationAccess.NoPackageIdentity); return; }
        try
        {
            _listener = UserNotificationListener.Current;
            var status = await _listener.RequestAccessAsync();
            if (status != UserNotificationListenerAccessStatus.Allowed)
            {
                SetAccess(NotificationAccess.Denied);
                return;
            }
            SetAccess(NotificationAccess.Allowed);

            foreach (var n in await _listener.GetNotificationsAsync(NotificationKinds.Toast)) _seen.Add(n.Id);

            try
            {
                // Event delivery is only supported for some app types/builds; fall back to a light poll.
                _listener.NotificationChanged += OnNotificationChanged;
                _eventMode = true;
            }
            catch
            {
                _eventMode = false;
                _poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                _poll.Tick += async (_, _) => await CheckForNewAsync();
                _poll.Start();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Notification listener unavailable: {ex.Message}");
            SetAccess(NotificationAccess.Unavailable);
        }
    }

    /// <summary>Re-check after the user changes the permission in Settings.</summary>
    public async Task RetryAsync()
    {
        Dispose();
        _seen.Clear();
        await StartAsync();
    }

    public static void OpenPermissionSettings()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-notifications") { UseShellExecute = true }); }
        catch { }
    }

    private void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        if (args.ChangeKind != UserNotificationChangedKind.Added) return;
        Ui.Post(async () => await CheckForNewAsync());
    }

    private async Task CheckForNewAsync()
    {
        if (_listener == null || _busy) return;
        _busy = true;
        try
        {
            var list = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            var current = new HashSet<uint>();
            foreach (var n in list)
            {
                current.Add(n.Id);
                if (_seen.Contains(n.Id)) continue;
                if (TryReportCode(n)) continue; // shown as a sign-in code pill instead (and kept out of the history)
                var pill = await ToPillAsync(n);
                if (pill != null) Pill?.Invoke(pill);
            }
            _seen.Clear();
            _seen.UnionWith(current);
        }
        catch (UnauthorizedAccessException)
        {
            SetAccess(NotificationAccess.Denied);
            _poll?.Stop();
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Notification read failed: {ex.Message}"); }
        finally { _busy = false; }
    }

    /// <summary>
    /// "Detect codes from notifications": a toast with a one-time sign-in code goes to <see cref="Codes"/> instead of
    /// becoming a pill. The sender is the app's name, or the toast's title for SMS relayed by Phone Link (the contact).
    /// </summary>
    private bool TryReportCode(UserNotification n)
    {
        if (Codes == null || Settings?.Current.SignInCodesFromNotifications != true) return false;
        try
        {
            string appName = AppName(n);
            var texts = Texts(n);
            if (texts.Count == 0) return false;
            bool phoneLink = appName.Contains("Phone Link", StringComparison.OrdinalIgnoreCase) ||
                             appName.Contains("Your Phone", StringComparison.OrdinalIgnoreCase);
            string sender = phoneLink || string.IsNullOrEmpty(appName) ? texts[0] : appName;
            var match = OtpExtractor.Extract(sender, texts[0], string.Join("\n", texts.Skip(1)));
            if (match == null) return false;
            Codes.Report(match.Sender, match.Code, CodeSource.Notification);
            return true;
        }
        catch { return false; }
    }

    private static string AppName(UserNotification n)
    {
        try { return n.AppInfo?.DisplayInfo?.DisplayName ?? ""; }
        catch { return ""; }
    }

    private static List<string> Texts(UserNotification n)
    {
        var binding = n.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
        return binding?.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList()
               ?? new List<string>();
    }

    private static async Task<PillRequest?> ToPillAsync(UserNotification n)
    {
        string appName = AppName(n);
        Windows.Graphics.Imaging.SoftwareBitmap? logo = null;
        try
        {
            var logoRef = n.AppInfo?.DisplayInfo?.GetLogo(new Windows.Foundation.Size(64, 64));
            if (logoRef != null) logo = await LoadAsync(logoRef);
        }
        catch { /* some Win32 senders have no logo */ }

        var texts = Texts(n);
        if (texts.Count == 0 && string.IsNullOrEmpty(appName)) return null;

        string title = texts.Count > 0 ? texts[0] : appName;
        string body = texts.Count > 1 ? string.Join(" · ", texts.Skip(1)) : "";
        return new PillRequest(PillSource.App, title, body, Logo: logo, AppName: appName);
    }

    private static Task<Windows.Graphics.Imaging.SoftwareBitmap?> LoadAsync(Windows.Storage.Streams.RandomAccessStreamReference r) =>
        ImageLoader.LoadAsync(r, 64);

    private void SetAccess(NotificationAccess a)
    {
        Access = a;
        AccessChanged?.Invoke(a);
    }

    public void Dispose()
    {
        _poll?.Stop();
        _poll = null;
        if (_listener != null && _eventMode)
        {
            try { _listener.NotificationChanged -= OnNotificationChanged; } catch { }
        }
        _eventMode = false;
    }
}
