using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace DynamicNotch.Services;

public enum CodeSource { Notification, Gmail }

/// <summary>
/// Sign-in codes: the one place codes from notifications (NotificationService) and Gmail (<see cref="GmailCodeWatcher"/>)
/// meet. The same code within 2 minutes is shown once. Copying puts it on the clipboard marked "not for clipboard
/// history / cloud" (CanIncludeInClipboardHistory = 0, which ClipboardService also skips), and can clear it again after
/// 2 minutes. Codes are kept in memory only (for the duplicate check) and never logged or put in the notification history.
/// </summary>
public sealed class SignInCodeService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly SecretStore _gmailSecret;
    private readonly Dictionary<string, DateTime> _recent = new();
    private readonly DispatcherQueueTimer _clearTimer;
    private string? _copied;
    private string? _gmailFor; // the address the watcher was started for

    public GmailCodeWatcher Gmail { get; } = new();
    public SecretStore GmailSecret => _gmailSecret;

    /// <summary>(sender, code, source) for a new code, on the UI thread.</summary>
    public event Action<string, string, CodeSource>? CodeFound;

    public SignInCodeService(SettingsService settings, SecretStore gmailSecret)
    {
        _settings = settings;
        _gmailSecret = gmailSecret;
        _clearTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _clearTimer.IsRepeating = false;
        _clearTimer.Interval = AppConfig.SignInCodeClipboardClear;
        _clearTimer.Tick += (_, _) => { _clearTimer.Stop(); ClearIfStillCopied(); };

        Gmail.CodeFound += (sender, code) => Report(sender, code, CodeSource.Gmail);
        _settings.Changed += SyncGmail;
        _gmailSecret.Changed += () => { _gmailFor = null; SyncGmail(); }; // a new password: sign in again
    }

    /// <summary>Starts the Gmail watcher if it's set up.</summary>
    public void Start() => SyncGmail();

    /// <summary>Try Gmail again now (after "Sign-in rejected", or to skip the backoff).</summary>
    public void ReconnectGmail()
    {
        _gmailFor = null;
        SyncGmail();
    }

    private void SyncGmail()
    {
        var s = _settings.Current;
        string address = s.GmailAddress.Trim();
        bool want = s.SignInCodesGmailEnabled && address.Length > 0 && _gmailSecret.HasKey;
        if (!want)
        {
            _gmailFor = null;
            if (Gmail.IsRunning) Gmail.Stop();
            return;
        }
        if (Gmail.IsRunning && _gmailFor == address) return;
        _gmailFor = address;
        Gmail.Start(address, _gmailSecret.Get);
    }

    /// <summary>A code was found. Shown once per code per 2 minutes, whichever source saw it first.</summary>
    public void Report(string sender, string code, CodeSource source)
    {
        var now = DateTime.UtcNow;
        foreach (var old in _recent.Where(p => now - p.Value > AppConfig.SignInCodeDedupeWindow).Select(p => p.Key).ToList())
            _recent.Remove(old);
        if (_recent.ContainsKey(code)) return;
        _recent[code] = now;
        CodeFound?.Invoke(sender, code, source);
    }

    /// <summary>Puts the code on the clipboard, kept out of clipboard history and the cloud clipboard.</summary>
    public bool CopyCode(string code)
    {
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(code);
            bool ok = Clipboard.SetContentWithOptions(package, new ClipboardContentOptions { IsAllowedInHistory = false, IsRoamable = false });
            if (!ok) return false;
            Clipboard.Flush();
            _copied = code;
            _clearTimer.Stop();
            if (_settings.Current.SignInCodeClearClipboard) _clearTimer.Start();
            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Copying the code failed: {ex.GetType().Name}");
            return false;
        }
    }

    /// <summary>Empties the clipboard if it still holds the code we copied (anything copied since is left alone).</summary>
    private void ClearIfStillCopied()
    {
        var code = _copied;
        _copied = null;
        if (code == null) return;
        if (!OpenClipboardRetry()) return;
        try
        {
            if (ReadClipboardText() == code) EmptyClipboard();
        }
        finally { CloseClipboard(); }
    }

    public void Dispose()
    {
        if (_clearTimer.IsRunning) { _clearTimer.Stop(); ClearIfStillCopied(); }
        Gmail.Dispose();
    }

    // ---- Win32 clipboard (synchronous, so it also works while quitting) ---------------------------
    private const uint CF_UNICODETEXT = 13;

    private static bool OpenClipboardRetry()
    {
        for (int i = 0; i < 5; i++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            Thread.Sleep(20);
        }
        return false;
    }

    private static string? ReadClipboardText()
    {
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
        var handle = GetClipboardData(CF_UNICODETEXT);
        if (handle == IntPtr.Zero) return null;
        var ptr = GlobalLock(handle);
        if (ptr == IntPtr.Zero) return null;
        try { return Marshal.PtrToStringUni(ptr); }
        finally { GlobalUnlock(handle); }
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint uFormat);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr hMem);
}
