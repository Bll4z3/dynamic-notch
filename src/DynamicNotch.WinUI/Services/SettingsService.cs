using System.IO;
using System.Text.Json;

namespace DynamicNotch.Services;

public sealed class AppSettings
{
    public bool MinimalNotch { get; set; }
    public bool StartWithWindows { get; set; }
    public bool ShowAppNotifications { get; set; } = true;
    public bool ShowDevicePills { get; set; } = true;
    public bool ShowNetworkPills { get; set; } = true;
    public bool ShowBatteryPills { get; set; } = true;
    public int LowBatteryPercent { get; set; } = 20;
    /// <summary>Ids of notch pages switched off in Settings ▸ Pages (see PageRegistry).</summary>
    public List<string> DisabledPages { get; set; } = new();
    /// <summary>The page order chosen in Settings ▸ Pages (page ids; empty = the built-in order).</summary>
    public List<string> PageOrder { get; set; } = new();

    // ---- Focus timer (Settings ▸ Focus Timer) ----
    public List<FocusInterval> FocusRoutine { get; set; } = Services.FocusRoutine.Defaults();
    /// <summary>Start the next phase by itself when one ends (otherwise wait for Start).</summary>
    public bool FocusAutoStart { get; set; } = true;
    public bool FocusSound { get; set; } = true;

    // ---- Fullscreen apps ----
    /// <summary>Hide the notch while another app is fullscreen (video, game, presentation).</summary>
    public bool HideWhenFullscreen { get; set; } = true;

    // ---- Appearance (Settings ▸ General) ----
    /// <summary>The chosen UI font (FontService id, e.g. "bundled:Geist"); null = the default (Inter).</summary>
    public string? FontId { get; set; }

    // ---- Activity pills (Settings ▸ Pills) ----
    public bool ShowVolumePill { get; set; } = true;
    public bool ShowBrightnessPill { get; set; } = true;
    public bool ShowCapsLockPill { get; set; } = true;
    public bool ShowDownloadPill { get; set; } = true;
    /// <summary>"Next song": the cover, title and artist when the playing track changes.</summary>
    public bool ShowNextSongPill { get; set; } = true;
    // (Charging and low battery use ShowBatteryPills.)

    // ---- Sign-in codes (Settings ▸ Pills ▸ Sign-in codes) ----
    /// <summary>Spot one-time sign-in codes in new Windows notifications and show them in the notch.</summary>
    public bool SignInCodesFromNotifications { get; set; } = true;
    /// <summary>Also watch the Gmail inbox (IMAP, with an app password kept in gmail.key) for codes.</summary>
    public bool SignInCodesGmailEnabled { get; set; }
    /// <summary>The Gmail address to watch (not secret; the app password is DPAPI-encrypted on its own).</summary>
    public string GmailAddress { get; set; } = "";
    /// <summary>Clear the clipboard 2 minutes after copying a code (only if it still holds that code).</summary>
    public bool SignInCodeClearClipboard { get; set; }
    /// <summary>Blur the code in the pill until the pointer is over it.</summary>
    public bool SignInCodeBlurUntilHover { get; set; }
    /// <summary>Hold codes back while an app is full screen (presentations, screen sharing); shown after if still fresh.</summary>
    public bool SignInCodeHideInFullscreen { get; set; } = true;

    // ---- Notch Link (Settings ▸ Notch Link): the PC ↔ phone link server, off until turned on ----
    public bool NotchLinkEnabled { get; set; }
    /// <summary>Settings ▸ Claude Code: receive Claude Code's hook events (the hooks themselves are installed separately).</summary>
    public bool ClaudeCodeEnabled { get; set; } = true;
    /// <summary>Claude Code on the closed notch: the progress strip while a session works (Settings ▸ Claude Code).</summary>
    public bool ClaudeProgressEnabled { get; set; } = true;
    /// <summary>What wins the closed notch while Claude works: "claude", "balanced" (a running timer keeps it) or "content".</summary>
    public string ClaudeClosedPriority { get; set; } = "balanced";
    /// <summary>The completion moment (flash, glow, tick) when a session finishes its turn.</summary>
    public bool ClaudeCompletionMoment { get; set; } = true;
    /// <summary>How much life the Claude Code animations have: "subtle", "standard" or "expressive" (Settings ▸ Claude Code ▸ Animation).</summary>
    public string ClaudeAnimationIntensity { get; set; } = "standard";
    /// <summary>The highlight sweeping along the closed strip's fill while Claude works.</summary>
    public bool ClaudeShimmerEnabled { get; set; } = true;
    /// <summary>The Claude page's "Stop after this step" button (answers the PostToolBatch hook with continue: false).</summary>
    public bool ClaudeStopEnabled { get; set; } = true;
    /// <summary>Permission prompts in the notch: Claude Code's PermissionRequest hook waits for Allow / Deny here.</summary>
    public bool ClaudePromptsEnabled { get; set; } = true;
    /// <summary>Claude's multiple-choice questions (AskUserQuestion) answered in the notch, with options as buttons.</summary>
    public bool ClaudeQuestionsEnabled { get; set; } = true;
    /// <summary>Seconds a prompt waits in the notch before Claude Code's own dialog takes over (15–120).</summary>
    public int ClaudePromptTimeoutSeconds { get; set; } = 45;
    /// <summary>Seconds the prompt's buttons stay disabled after it appears, against accidental clicks (0–2).</summary>
    public double ClaudePromptArmDelay { get; set; } = 0.6;
    /// <summary>Where "Always allow" rules go: "local" (project, .claude\settings.local.json), "project" (.claude\settings.json) or "user".</summary>
    public string ClaudeRuleDestination { get; set; } = "local";
    /// <summary>Set once the person has confirmed their first "Always allow" (later ones apply at once).</summary>
    public bool ClaudeAlwaysAllowConfirmed { get; set; }
    /// <summary>Keyboard shortcuts for Allow / Deny while a prompt shows (off by default).</summary>
    public bool ClaudePromptKeysEnabled { get; set; }
    /// <summary>Allow shortcut: RegisterHotKey-style modifiers (Alt 1, Ctrl 2, Shift 4, Win 8) and a virtual-key code.</summary>
    public uint ClaudeAllowKeyModifiers { get; set; } = 0x0003; // Ctrl+Alt
    public uint ClaudeAllowKey { get; set; } = 0x0D;            // Enter
    public uint ClaudeDenyKeyModifiers { get; set; } = 0x0003;  // Ctrl+Alt
    public uint ClaudeDenyKey { get; set; } = 0x08;             // Backspace
    /// <summary>The Claude page's pixel mascots and orbit Agents panel (off = the plain agent list).</summary>
    public bool ClaudeMascotsEnabled { get; set; } = true;
    /// <summary>Mascot size: "small", "normal" or "large".</summary>
    public string ClaudeMascotSize { get; set; } = "normal";
    /// <summary>How fast agents orbit the main ghost: "slow", "normal" or "fast".</summary>
    public string ClaudeOrbitSpeed { get; set; } = "normal";
    /// <summary>Agents travel round the orbit (off = they stay put, evenly spaced).</summary>
    public bool ClaudeOrbitMotion { get; set; } = true;
    /// <summary>Long agent tags scroll (off = cut with an ellipsis).</summary>
    public bool ClaudeScrollingTags { get; set; } = true;
    /// <summary>Mascot role per subagent name (its type, e.g. "db-migrator" → "Coder"); wins over the automatic mapping.</summary>
    public Dictionary<string, string> ClaudeMascotRoles { get; set; } = new();
    /// <summary>Minutes without any event before an idle main ghost falls asleep (1–60).</summary>
    public int ClaudeMascotSleepMinutes { get; set; } = 5;

    // ---- Notifications + Quick actions page ----
    /// <summary>The notch's own Do Not Disturb: app notification pills are held back (they still go to the history).</summary>
    public bool DoNotDisturb { get; set; }

    // ---- Settings ▸ Customisation (accent, shape, motion, notch look, behaviour, performance) ----
    public CustomSettings Custom { get; set; } = new();

    // ---- Screenshot shelf (Settings ▸ General) ----
    /// <summary>New screenshots (Win+Shift+S, PrtScn) land in the notch's Screenshots page.</summary>
    public bool ScreenshotShelf { get; set; } = true;
    /// <summary>How many screenshots the shelf keeps (older ones drop off; their files stay where they are).</summary>
    public int ScreenshotKeep { get; set; } = 10;
    /// <summary>The notch springs open on a new screenshot (and closes again after a few seconds).</summary>
    public bool ScreenshotAutoOpen { get; set; } = true;
    /// <summary>Where Save puts a copy (null = the Windows Screenshots folder).</summary>
    public string? ScreenshotSaveFolder { get; set; }

    /// <summary>
    /// The notch's layout (Settings ▸ Layout): every feature as a page, a header icon or hidden, in order (see
    /// PageRegistry). It replaced the separate page list (PageOrder / DisabledPages) and header-icon list
    /// (HeaderIconOrder / HiddenHeaderIcons), which are read once to carry old settings over.
    /// </summary>
    public List<LayoutItem> Layout { get; set; } = new();
    public List<string> HeaderIconOrder { get; set; } = new();
    public List<string> HiddenHeaderIcons { get; set; } = new();

    /// <summary>The Clipboard page shows its Shelf strip (closed, the page is as tall as any other).</summary>
    public bool ShelfOpen { get; set; } = true;

    // ---- Lyrics: the panel stays open (or closed) between songs and sessions ----
    public bool LyricsPanelOpen { get; set; }

    // ---- Spotify (Settings ▸ General): your own Spotify app's Client ID, for the Like button and the playlist panel ----
    public string? SpotifyClientId { get; set; }
    /// <summary>What the notch's playlist panel lists: "recent" (recently played), "selected" (your picks) or "both" (picks first).</summary>
    public string SpotifyPlaylistSource { get; set; } = "recent";
    /// <summary>The playlists picked in Settings ▸ General ▸ Notch playlists (name and cover kept so the panel shows them at once).</summary>
    public List<SpotifyPinnedPlaylist> SpotifyPinnedPlaylists { get; set; } = new();

    // ---- Command palette (Settings ▸ Command Palette) ----
    public PaletteSettings Palette { get; set; } = new();

    // ---- Updates (Settings ▸ Updates) ----
    public bool AutoCheckUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    /// <summary>The newest version already announced with a pill (each new version is announced once).</summary>
    public string? LastAnnouncedVersion { get; set; }
}

/// <summary>A playlist picked for the notch's playlist panel.</summary>
public sealed class SpotifyPinnedPlaylist
{
    public string Id { get; set; } = "";
    public string Uri { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ImageUrl { get; set; }
}

/// <summary>Settings and app data live in %LocalAppData%\DynamicNotch (virtualised per-package under MSIX).</summary>
public sealed class SettingsService
{
    public static string DataFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DynamicNotch");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _path = Path.Combine(DataFolder, "settings.json");

    public AppSettings Current { get; private set; } = new();

    public event Action? Changed;

    public void Load()
    {
        bool legacy = false;
        try
        {
            if (File.Exists(_path))
            {
                var text = File.ReadAllText(_path);
                Current = JsonSerializer.Deserialize<AppSettings>(text) ?? new AppSettings();
                legacy = RemovedKeys.Any(k => text.Contains($"\"{k}\"", StringComparison.Ordinal));
            }
        }
        catch { Current = new AppSettings(); }
        Current.FocusRoutine = FocusRoutine.Sanitize(Current.FocusRoutine); // a hand-edited file can't break the timer
        Current.Custom = (Current.Custom ?? new CustomSettings()).Sanitize();
        if (Current.ClaudeClosedPriority is not ("claude" or "balanced" or "content")) Current.ClaudeClosedPriority = "balanced";
        if (Current.ClaudeAnimationIntensity is not ("subtle" or "standard" or "expressive")) Current.ClaudeAnimationIntensity = "standard";
        if (Current.ClaudeRuleDestination is not ("local" or "project" or "user")) Current.ClaudeRuleDestination = "local";
        Current.ClaudePromptTimeoutSeconds = Math.Clamp(Current.ClaudePromptTimeoutSeconds, 15, 120);
        Current.ClaudePromptArmDelay = double.IsFinite(Current.ClaudePromptArmDelay) ? Math.Clamp(Current.ClaudePromptArmDelay, 0, 2) : 0.6;
        Current.ScreenshotKeep = Math.Clamp(Current.ScreenshotKeep, 3, 30);
        Current.Palette ??= new PaletteSettings();
        Current.Palette.Shortcuts ??= new();
        Current.Palette.Disabled ??= new();
        Current.HeaderIconOrder ??= new();
        Current.HiddenHeaderIcons ??= new();
        Current.SpotifyPinnedPlaylists = (Current.SpotifyPinnedPlaylists ?? new()).Where(p => p != null && !string.IsNullOrEmpty(p.Id)).ToList();
        if (Current.SpotifyPlaylistSource is not ("recent" or "selected" or "both")) Current.SpotifyPlaylistSource = "recent";
        // A file from an older version: unknown keys are ignored on load; rewrite it once so they're gone for good.
        if (legacy) Save();
    }

    /// <summary>Keys older versions saved for settings that no longer exist (2.11: Sounds, Looks, Distance from the top).</summary>
    private static readonly string[] RemovedKeys =
        { "SoundsEnabled", "SoundPreset", "SoundVolume", "SoundEvents", "SavedLooks", "TopOffset" };

    public void Update(Action<AppSettings> change)
    {
        change(Current);
        Save();
        Changed?.Invoke();
    }

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _saveTimer;

    /// <summary>
    /// Applies a change now but writes the file once things go quiet (~400 ms): for values that change
    /// continuously, like a slider being dragged. Never writes from the UI thread more than once per burst.
    /// </summary>
    public void UpdateDeferred(Action<AppSettings> change)
    {
        change(Current);
        Changed?.Invoke();
        if (_saveTimer == null)
        {
            _saveTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            _saveTimer.IsRepeating = false;
            _saveTimer.Interval = TimeSpan.FromMilliseconds(400);
            _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); var snapshot = JsonSerializer.Serialize(Current, Json); _ = Task.Run(() => WriteRaw(snapshot)); };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void WriteRaw(string json)
    {
        try { Directory.CreateDirectory(DataFolder); File.WriteAllText(_path, json); } catch { }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(_path, JsonSerializer.Serialize(Current, Json));
        }
        catch { /* settings are best-effort */ }
    }

    public static T? ReadJson<T>(string fileName)
    {
        try
        {
            var p = Path.Combine(DataFolder, fileName);
            return File.Exists(p) ? JsonSerializer.Deserialize<T>(File.ReadAllText(p)) : default;
        }
        catch { return default; }
    }

    public static void WriteJson<T>(string fileName, T value)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(Path.Combine(DataFolder, fileName), JsonSerializer.Serialize(value, Json));
        }
        catch { }
    }
}
