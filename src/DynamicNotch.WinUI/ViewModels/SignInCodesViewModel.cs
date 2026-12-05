using System.Diagnostics;
using DynamicNotch.Services;

namespace DynamicNotch.ViewModels;

public enum GmailTestState { None, Testing, Works, Rejected, Unreachable, Missing }

/// <summary>
/// Settings ▸ Pills ▸ Sign-in codes: detect codes in notifications, the Gmail connection (address + app password,
/// Connect / Disconnect / Test connection, live status) and the privacy switches. The app password is only ever passed
/// on to <see cref="SecretStore"/> (DPAPI) or to a connection test; it's never shown again once saved.
/// </summary>
public sealed class SignInCodesViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly SignInCodeService _codes;
    private readonly SecretStore _secret;

    public SignInCodesViewModel(SettingsService settings, SignInCodeService codes)
    {
        _settings = settings;
        _codes = codes;
        _secret = codes.GmailSecret;
        _codes.Gmail.StatusChanged += RaiseGmail;
        _secret.Changed += RaiseGmail;
    }

    private void RaiseGmail()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(GmailStatusText));
        OnPropertyChanged(nameof(GmailStatusKind));
    }

    // ---- Switches ----
    private bool Get(Func<AppSettings, bool> read) => read(_settings.Current);
    private void Put(bool value, Func<AppSettings, bool> read, Action<AppSettings, bool> write, string name)
    {
        if (value == read(_settings.Current)) return;
        _settings.Update(s => write(s, value));
        OnPropertyChanged(name);
    }

    public bool FromNotifications { get => Get(s => s.SignInCodesFromNotifications); set => Put(value, s => s.SignInCodesFromNotifications, (s, v) => s.SignInCodesFromNotifications = v, nameof(FromNotifications)); }
    public bool BlurUntilHover { get => Get(s => s.SignInCodeBlurUntilHover); set => Put(value, s => s.SignInCodeBlurUntilHover, (s, v) => s.SignInCodeBlurUntilHover = v, nameof(BlurUntilHover)); }
    public bool ClearClipboard { get => Get(s => s.SignInCodeClearClipboard); set => Put(value, s => s.SignInCodeClearClipboard, (s, v) => s.SignInCodeClearClipboard = v, nameof(ClearClipboard)); }
    public bool HideInFullscreen { get => Get(s => s.SignInCodeHideInFullscreen); set => Put(value, s => s.SignInCodeHideInFullscreen, (s, v) => s.SignInCodeHideInFullscreen = v, nameof(HideInFullscreen)); }

    // ---- Gmail ----
    public string SavedAddress => _settings.Current.GmailAddress;
    public bool IsConnected => _settings.Current.SignInCodesGmailEnabled && _secret.HasKey && SavedAddress.Length > 0;

    public string GmailStatusText
    {
        get
        {
            if (!IsConnected) return "Not connected";
            return _codes.Gmail.Status switch
            {
                GmailStatus.Connecting => $"Connecting to {SavedAddress}…",
                GmailStatus.Listening => $"Watching {SavedAddress} for codes",
                GmailStatus.Rejected => "Gmail rejected the sign-in. Check the address and the app password.",
                GmailStatus.Retrying => _codes.Gmail.RetryAt is { } at ? $"Can't reach Gmail. Trying again at {at:t}." : "Can't reach Gmail. Trying again soon.",
                _ => $"Connected to {SavedAddress}",
            };
        }
    }

    /// <summary>For the status colour: 1 = good, -1 = problem, 0 = neutral.</summary>
    public int GmailStatusKind => !IsConnected ? 0 : _codes.Gmail.Status switch
    {
        GmailStatus.Listening => 1,
        GmailStatus.Rejected or GmailStatus.Retrying => -1,
        _ => 0,
    };

    private GmailTestState _test;
    public GmailTestState TestState
    {
        get => _test;
        private set { if (Set(ref _test, value)) OnPropertyChanged(nameof(TestText)); }
    }

    public string TestText => TestState switch
    {
        GmailTestState.Testing => "Testing…",
        GmailTestState.Works => "Connection works",
        GmailTestState.Rejected => "Sign-in rejected. Use an app password, not your Google password.",
        GmailTestState.Unreachable => "Couldn't reach Gmail. Check your internet connection.",
        GmailTestState.Missing => "Enter your Gmail address and an app password first",
        _ => "",
    };

    private string _error = "";
    /// <summary>Why Connect didn't go through (empty = fine).</summary>
    public string ConnectError { get => _error; private set => Set(ref _error, value); }

    /// <summary>Google shows app passwords as "abcd efgh ijkl mnop"; the spaces aren't part of it.</summary>
    private static string CleanPassword(string typed) => new(typed.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static bool LooksLikeAddress(string a) => a.Length >= 3 && a.IndexOf('@') is > 0 and var at && at < a.Length - 1 && !a.Contains(' ');

    /// <summary>
    /// Saves the address and the app password (encrypted) and starts watching. An empty password box keeps the saved
    /// password (to change only the address, or to try again after an error). Returns false with <see cref="ConnectError"/>.
    /// </summary>
    public bool Connect(string address, string typedPassword)
    {
        address = address.Trim();
        string password = CleanPassword(typedPassword);
        if (!LooksLikeAddress(address)) { ConnectError = "Enter your Gmail address"; return false; }
        if (password.Length == 0 && !_secret.HasKey) { ConnectError = "Enter an app password"; return false; }
        ConnectError = "";
        TestState = GmailTestState.None;
        _settings.Update(s => { s.GmailAddress = address; s.SignInCodesGmailEnabled = true; });
        if (password.Length > 0) _secret.Set(password); // restarts the watcher with the new password
        else _codes.ReconnectGmail();
        OnPropertyChanged(nameof(SavedAddress));
        RaiseGmail();
        return true;
    }

    /// <summary>Stops watching and deletes the saved app password (the address stays, to make reconnecting easy).</summary>
    public void Disconnect()
    {
        _settings.Update(s => s.SignInCodesGmailEnabled = false);
        _secret.Remove();
        ConnectError = "";
        TestState = GmailTestState.None;
        RaiseGmail();
    }

    /// <summary>Tests what's typed, falling back to the saved address / password.</summary>
    public async Task TestAsync(string address, string typedPassword)
    {
        address = address.Trim();
        if (address.Length == 0) address = SavedAddress;
        string password = CleanPassword(typedPassword);
        if (password.Length == 0) password = _secret.Get() ?? "";
        if (!LooksLikeAddress(address) || password.Length == 0) { TestState = GmailTestState.Missing; return; }
        TestState = GmailTestState.Testing;
        var result = await GmailCodeWatcher.TestAsync(address, password, CancellationToken.None);
        TestState = result switch
        {
            GmailTestResult.Works => GmailTestState.Works,
            GmailTestResult.Rejected => GmailTestState.Rejected,
            _ => GmailTestState.Unreachable,
        };
    }

    public static void OpenAppPasswordPage()
    {
        try { Process.Start(new ProcessStartInfo(AppConfig.GmailAppPasswordUrl) { UseShellExecute = true }); }
        catch { /* no default browser */ }
    }
}
