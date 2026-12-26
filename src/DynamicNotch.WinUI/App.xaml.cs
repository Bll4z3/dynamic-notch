using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DynamicNotch;

/// <summary>Composition root: creates services, view models, the notch window and the tray icon.</summary>
public partial class App : Application
{
    private readonly string[] _args;
    private readonly List<IDisposable> _disposables = new();
    private TrayService? _tray;
    private NotchWindow? _window;
    private DispatcherQueueTimer? _devCycle; // held: an unreferenced timer is collected and stops
    private DispatcherQueueTimer? _devOpen, _devSpotify, _devMedia, _devTrack, _devPages, _devClip, _devShelf;
    private SpotifyUpNext? _upNext;
    private DispatcherQueueTimer? _devPreview, _devPerf;
    private DispatcherQueueTimer? _devAsk;
    private DispatcherQueueTimer? _devToggle;
    private DispatcherQueueTimer? _devActivity;
    private DispatcherQueueTimer? _devCharge;
    private Window? _lab;

    public App(string[] args)
    {
        _args = args;
        InitializeComponent();

        // A UI glitch should never take the notch down: log it and keep running.
        UnhandledException += (_, e) =>
        {
            LogError(e.Exception);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { LogError(e.Exception); e.SetObserved(); };
        // Profile mode: every argument / COM / disposed-object exception, where it was thrown (some escape through
        // dispatcher callbacks as a fail-fast that never reaches UnhandledException, so this is the only trace).
        if (Services.MusicReactiveService.Profile)
        {
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
            {
                if (_inFirstChance || e.Exception is not (ArgumentException or System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException or NullReferenceException or IndexOutOfRangeException)) return;
                _inFirstChance = true;
                try { Services.MusicReactiveService.Log($"first-chance {e.Exception.GetType().Name} (0x{e.Exception.HResult:X8}): {e.Exception.Message}{Environment.NewLine}{Environment.StackTrace}"); }
                catch { }
                finally { _inFirstChance = false; }
            };
        }
    }

    [ThreadStatic] private static bool _inFirstChance;

    public static void LogError(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(SettingsService.DataFolder);
            File.AppendAllText(Path.Combine(SettingsService.DataFolder, "error.log"), $"[{DateTime.Now:u}] [WinUI] {ex}\n\n");
        }
        catch { }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs launchArgs)
    {
        Ui.Initialize();
        bool memoryRun = _args.Contains("--perf-memory", StringComparer.OrdinalIgnoreCase);
        if (memoryRun) { PerfLog.Enabled = true; PerfLog.MemoryTimeline(50); } // before anything is built, so the start-up steps are in the log too
        // Dev: `--perf-memory empty`: one blank window and nothing else, the least this kind of app can use.
        if (memoryRun && _args.Contains("empty")) { _lab = new Window { Content = new Microsoft.UI.Xaml.Controls.Grid() }; _lab.Activate(); _ = MemoryRunAsync(null); return; }
        Theme.Initialize();
        // Dev: `--anim-slow 0.25` (or 0.1) slows every animation down to check it frame by frame.
        int slowAt = Array.FindIndex(_args, a => a.Equals("--anim-slow", StringComparison.OrdinalIgnoreCase));
        if (slowAt >= 0 && slowAt + 1 < _args.Length && double.TryParse(_args[slowAt + 1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var slow))
            Design.Motion.DevSlowdown = Math.Clamp(slow, 0.02, 1);
        // Dev: `--blur off|subtle|standard|strong` overrides the Blur effects setting for this run (never saved; for
        // A/B perf runs, since dev builds share the real settings.json); `--blur-debug` tints live blur layers and logs
        // each show / hide to logs\blur.log.
        int blurAt = Array.FindIndex(_args, a => a.Equals("--blur", StringComparison.OrdinalIgnoreCase));
        string? blurMode = blurAt >= 0 && blurAt + 1 < _args.Length ? _args[blurAt + 1].ToLowerInvariant() : null;
        if (blurMode is "off" or "subtle" or "standard" or "strong") MotionBlur.DevOverride = blurMode;
        MotionBlur.Debug = _args.Contains("--blur-debug", StringComparer.OrdinalIgnoreCase);
        // Dev: `--pages depth|slide|smooth` overrides Settings ▸ Customisation ▸ Motion ▸ Page change for this run (never saved).
        int pagesAt = Array.FindIndex(_args, a => a.Equals("--pages", StringComparison.OrdinalIgnoreCase));
        if (pagesAt >= 0 && pagesAt + 1 < _args.Length) Views.PageMotion.DevOverride = Views.PageMotion.Parse(_args[pagesAt + 1].ToLowerInvariant());
        var settings = new SettingsService();
        settings.Load();
        // The chosen UI font goes into Theme before any style or view is built.
        var fonts = new FontService(settings);
        fonts.ApplySaved();
        // Customisation tokens (accent, radii, motion, surface) go into Theme before any view is built too.
        var theme = new ThemeService(settings);
        theme.ApplySaved();
        Styles.Register(Resources);
        Anim.RefreshSystemSetting();
        MotionBlur.Refresh();

        // Dev: `--mascot-lab [tour|stress|three]` opens the mascot lab alone (no notch, no tray; see MascotLabWindow).
        if (_args.Contains("--mascot-lab", StringComparer.OrdinalIgnoreCase))
        {
            Mascots.MascotMotion.Apply(settings.Current);
            Mascots.MascotMotion.DevStatic = _args.Contains("--static", StringComparer.OrdinalIgnoreCase);
            Mascots.MascotMotion.DevLow = _args.Contains("--low", StringComparer.OrdinalIgnoreCase);
            _lab = new Views.MascotLabWindow(settings, _args);
            _lab.Activate();
            return;
        }

        var media = Track(new MediaService());
        var clipboard = Track(new ClipboardService());
        var shelf = new ShelfService();
        shelf.Load();
        var network = Track(new NetworkService());
        var vpn = Track(new VpnService());
        var bluetooth = Track(new BluetoothService());
        var power = Track(new PowerService(() => settings.Current.LowBatteryPercent));
        var notifications = Track(new NotificationService());
        // Sign-in codes from new notifications and (optionally) Gmail; shown as their own activity pill below.
        var signInCodes = Track(new SignInCodeService(settings, SecretStore.Gmail()));
        var notchLink = Track(new NotchLink.NotchLinkService(settings)); // PC ↔ phone link server (Settings ▸ Notch Link)
        var claudeCode = Track(new ClaudeCode.ClaudeCodeService(settings)); // Claude Code hook events (Settings ▸ Claude Code)
        notifications.Codes = signInCodes;
        notifications.Settings = settings;
        var battery = Track(new BatteryService());
        var clock = Track(new ClockService());
        var pages = new PageRegistry(settings);
        var secrets = new SecretStore();
        var claude = new ClaudeService(secrets);
        var focus = new FocusTimerViewModel(settings);
        var audio = Track(new AudioService());
        var hardware = Track(new DeviceWatchService()); // USB drives and displays coming and going (pills)
        var brightness = Track(new BrightnessService());
        var downloads = Track(new DownloadWatcherService());
        var quick = Track(new QuickActionsService());
        var updates = Track(new UpdateService(settings));
        var activity = new ActivityViewModel(settings);
        var devices = new DevicesViewModel(bluetooth);
        var wifi = new WifiService();
        var btDevices = Track(new BluetoothDeviceService());
        var hub = new HubViewModel(settings, quick, audio, brightness, notifications, wifi, btDevices, devices);
        var screenshots = Track(new ScreenshotService());
        var shots = new ScreenshotShelfViewModel(settings, screenshots);
        var quickTimer = new QuickTimerViewModel();
        var clipVm = new ClipboardViewModel(clipboard);
        var spotify = new SpotifyService(settings);
        var musicVm = new MusicViewModel(media);
        var spotifyLike = new SpotifyLikeViewModel(musicVm, spotify);
        var spotifyLibrary = new SpotifyLibraryViewModel(musicVm, spotify, settings);
        _upNext = new SpotifyUpNext(media, musicVm, spotify); // Next shows the queued song at once (Spotify reports skips late)
        spotifyLibrary.ExpectTrack = _upNext.ExpectAsync; // so does playing a song from the queue view
        var lyrics = new LyricsViewModel(media, new Services.Lyrics.LyricsService(), settings);
        // Spotify's own playback clock keeps the lyrics in time (its Windows media position arrives seconds late).
        lyrics.SpotifyClock = () => spotify.HasLibraryScopes && spotify.LimitedUntil == null ? spotify.PlaybackProgressAsync() : Task.FromResult<SpotifyService.PlaybackProgress?>(null);
        var settingsVm = new SettingsViewModel(secrets, claude, pages, settings, focus, updates, fonts, theme);
        settingsVm.General.Spotify = spotify;
        settingsVm.Pills.Codes = new SignInCodesViewModel(settings, signInCodes);
        settingsVm.AddNotchLink(new NotchLinkTabViewModel(settings, notchLink));
        settingsVm.AddClaudeCode(new ClaudeCodeTabViewModel(settings, claudeCode));
        spotifyLike.ConnectRequested += () => Views.SettingsWindow.ShowSingle(settingsVm);
        spotifyLibrary.SettingsRequested += () => Views.SettingsWindow.ShowSingle(settingsVm);

        var vm = new MainViewModel(settings,
            musicVm,
            clipVm,
            new ShelfViewModel(shelf, settings),
            new AskViewModel(claude, secrets),
            new StatusViewModel(clock, battery),
            devices,
            pages,
            notifications,
            new UsageViewModel(new ClaudeUsageService()),
            focus,
            activity,
            hub) { Screenshots = shots, Phone = new PhoneViewModel(notchLink), Claude = new ClaudePageViewModel(settings, claudeCode), QuickTimer = quickTimer, SpotifyLike = spotifyLike, SpotifyLibrary = spotifyLibrary, Lyrics = lyrics, Palette = new CommandPaletteViewModel(settings, clipVm, shots, claude, quickTimer) };

        foreach (var src in new Action<Action<PillRequest>>[]
                 {
                     h => network.Pill += h, h => vpn.Pill += h, h => bluetooth.Pill += h, h => notifications.Pill += h,
                     h => hardware.Pill += h,
                 })
            src(vm.EnqueuePill);

        // Audio output switched (speakers ⇄ headphones…): a pill, unless a Bluetooth device just connected or left and
        // already said so (its pill covers the switch it causes).
        long lastDevicePill = 0;
        bluetooth.Pill += _ => lastDevicePill = Environment.TickCount64;
        audio.OutputChanged += name =>
        {
            if (Environment.TickCount64 - lastDevicePill < 4000) return;
            string lower = name.ToLowerInvariant();
            bool phones = new[] { "headphone", "headset", "earbud", "buds", "airpods", "earphone" }.Any(lower.Contains);
            vm.EnqueuePill(new PillRequest(PillSource.Device, "Audio output", name, phones ? Icons.Headphone : Icons.Speaker, Anim: PillAnim.AudioSwitch));
        };

        // ---- Activity pills: every source feeds the ONE activity host ----
        audio.VolumeChanged += v => activity.Show(new Activity(ActivityKind.Volume, "Volume", v.Level, On: v.Muted, OnSet: audio.SetVolume));
        // Brightness: only when the user pressed a brightness key. Changes Windows makes by itself (adaptive /
        // auto brightness, dimming) also arrive through brightness.Changed, so they are ignored here; the
        // notch's own brightness slider still follows every change (HubViewModel listens separately).
        var brightnessKeys = Track(new BrightnessKeyService());
        void ShowBrightness(int level) => activity.Show(new Activity(ActivityKind.Brightness, "Brightness", level / 100.0,
            OnSet: x => brightness.Set((int)Math.Round(x * 100))));
        bool brightnessShownForKey = false;
        var brightnessAtLimit = DispatcherQueue.GetForCurrentThread().CreateTimer();
        brightnessAtLimit.IsRepeating = false;
        brightnessAtLimit.Interval = TimeSpan.FromMilliseconds(350);
        // A key press that doesn't change the level (already at 0 or 100 %) still shows the pill, like Windows does.
        brightnessAtLimit.Tick += (_, _) => { brightnessAtLimit.Stop(); if (!brightnessShownForKey && brightness.IsSupported) ShowBrightness(brightness.Level); };
        brightnessKeys.Pressed += _ => { brightnessShownForKey = false; brightnessAtLimit.Stop(); brightnessAtLimit.Start(); };
        brightness.Changed += level =>
        {
            if (!brightnessKeys.RecentlyPressed) return;
            brightnessShownForKey = true;
            ShowBrightness(level);
        };
        power.PlugChanged += (plugged, pct, estimate) =>
        {
            string title = plugged ? "Charging" : "On battery";
            activity.Show(new Activity(ActivityKind.Charging, title, pct / 100.0, On: plugged, Subtitle: estimate));
            hub.Record(new PillRequest(PillSource.Power, title, $"{pct}%", plugged ? Icons.Bolt : Icons.Battery));
        };
        power.LowBattery += pct =>
        {
            activity.Show(new Activity(ActivityKind.LowBattery, "Low battery", pct / 100.0, Subtitle: PowerService.Estimate(false) ?? "Plug in soon"));
            hub.Record(new PillRequest(PillSource.Power, "Low battery", $"{pct}% remaining", Icons.BatteryLow));
        };
        downloads.Progress += d => ShowDownload(activity, hub, d);
        downloads.Enabled = settings.Current.ShowDownloadPill;
        settings.Changed += () => downloads.Enabled = settings.Current.ShowDownloadPill;

        // ---- Updates: pill + history entry when found, progress while downloading, "Restart" when ready ----
        updates.UpdateFound += info =>
        {
            string ver = info.Version.ToString(3);
            Action get = () => _ = updates.GetUpdateAsync();
            activity.Show(new Activity(ActivityKind.Update, "Update available", Subtitle: $"Version {ver}",
                Value: UpdateService.CanInstallInPlace ? "Update" : "Get", OnClick: get));
            hub.Record(new PillRequest(PillSource.System, "Update available", $"Dynamic Notch {ver} · click to update", Icons.UpdateArrow, OnClick: get));
        };
        updates.DownloadProgress += d => { if (!d.Done || d.Failed) ShowDownload(activity, hub, d); };
        var lastStatus = updates.Status;
        updates.Changed += () =>
        {
            if (_tray != null) _tray.UpdateReady = updates.Status == UpdateStatus.Ready;
            if (updates.Status == UpdateStatus.Ready && lastStatus != UpdateStatus.Ready)
                activity.Show(new Activity(ActivityKind.Update, "Update ready", Subtitle: "Click to restart and install", Value: "Restart",
                    OnClick: updates.InstallAndRestart));
            lastStatus = updates.Status;
        };
        updates.QuitRequested += Quit;

        PerfLog.Memory("services and view models");
        _window = new NotchWindow(vm);
        PerfLog.Memory("notch window built");
        _window.AttachTheme(theme);
        _window.AttachClaudeCode(claudeCode);
        // Performance mode: Low power when chosen, or (auto) on battery saver and in remote desktop sessions.
        // Dev: `--low-power` forces it for this run without touching the setting (scripts/blur-perf.ps1 -LowPower);
        // `--full-power` keeps it off for this run (e.g. checking motion on battery while Energy Saver is on).
        bool devLowPower = _args.Contains("--low-power", StringComparer.OrdinalIgnoreCase);
        bool devFullPower = _args.Contains("--full-power", StringComparer.OrdinalIgnoreCase);
        void ApplyPower()
        {
            Motion.LowPower = !devFullPower && (devLowPower || theme.ResolveLowPower(quick.EnergySaverOn));
            Views.Visualizer.FrameRate = Motion.LowPower ? 15 : Motion.VisualizerFps;
            Views.ProgressAmbient.Refresh(); // performance mode stops the indicators' breathing and bolt pulse
            MotionBlur.Refresh();            // and turns motion blur off
        }
        ApplyPower();
        quick.Changed += ApplyPower;
        theme.Changed += p => { if (p.HasFlag(ThemeService.Part.Performance)) ApplyPower(); };
        _window.ShowNotch();
        // Hide the notch while another app is fullscreen (Settings ▸ General).
        var fullscreen = Track(new FullscreenService(() => _window?.Handle ?? IntPtr.Zero));
        fullscreen.Changed += hide => _window?.SetFullscreenHidden(hide);
        // Setting off: detection keeps running, but only to put the notch back above a fullscreen window (which often
        // makes itself topmost after it's in front). It never hides the notch then.
        fullscreen.StayOnTopNeeded += () => _window?.StayAboveFullscreen();
        // Dev: `--keep-visible` never hides for fullscreen apps (for testing while another app is fullscreen).
        bool keepVisible = _args.Contains("--keep-visible", StringComparer.OrdinalIgnoreCase);
        fullscreen.HideNotch = settings.Current.HideWhenFullscreen && !keepVisible;
        fullscreen.Enabled = true;
        settings.Changed += () => fullscreen.HideNotch = settings.Current.HideWhenFullscreen && !keepVisible; // at once, no restart

        // Sign-in codes: a 60 s pill with the sender, the code and Copy. Codes never go to the notification history.
        // "Hide codes in full screen" (presentations, screen sharing): a code that arrives during full screen, or is up
        // when it starts, is held back and shown when full screen ends, if it's still fresh.
        (string sender, string code, DateTime at)? heldCode = null;
        void ShowCode(string sender, string code) => activity.Show(new Activity(ActivityKind.SignInCode, sender, Value: code, Key: code,
            On: settings.Current.SignInCodeBlurUntilHover, OnClick: () => signInCodes.CopyCode(code)));
        signInCodes.CodeFound += (sender, code, _) =>
        {
            if (settings.Current.SignInCodeHideInFullscreen && fullscreen.IsFullscreen) { heldCode = (sender, code, DateTime.UtcNow); return; }
            ShowCode(sender, code);
        };
        fullscreen.FullscreenChanged += full =>
        {
            if (full && settings.Current.SignInCodeHideInFullscreen && activity.Current is { Kind: ActivityKind.SignInCode } up)
            {
                heldCode = (up.Title, up.Value, DateTime.UtcNow);
                activity.Dismiss();
            }
            else if (!full && heldCode is { } h)
            {
                heldCode = null;
                if (DateTime.UtcNow - h.at < AppConfig.SignInCodeFullscreenGrace) ShowCode(h.sender, h.code);
            }
        };
        // Notch Link pairing: a phone with a valid pairing code waits for "Allow <phone> to connect?" (Deny / Allow) in the
        // notch. The service gives up after 60 s or when the phone leaves, and takes the prompt away again.
        notchLink.ApprovalRequested += r => activity.Show(new Activity(ActivityKind.ConnectRequest, r.Device.DeviceName,
            Subtitle: r.Device.Model, Key: r.Key, OnDecide: r.Answer));
        notchLink.ApprovalWithdrawn += activity.Withdraw;
        // Notch Link chat: a message from the phone while its thread isn't on screen gets an activity pill (closed notch: the
        // pill itself; open on another page: the slim twin in the header). A click opens the Phone page; more update it in place.
        int phoneBurst = 0;
        vm.Phone.MessageArrived += (m, name) =>
        {
            phoneBurst = activity.Current is { Kind: ActivityKind.PhoneMessage } ? phoneBurst + 1 : 1;
            activity.Show(new Activity(ActivityKind.PhoneMessage, name, Level: phoneBurst, Subtitle: PhoneViewModel.Preview(m),
                Key: "phone-message", OnClick: () => _window?.OpenFeature(PageId.Phone)));
        };
        // A file from the phone was saved to Downloads\Notch Link: it goes on the Shelf too, and (thread not on screen) a pill says so.
        vm.Phone.FileReceived += (t, name, onScreen) =>
        {
            if (t.Path != null) vm.Shelf.AddPaths(new[] { t.Path });
            if (onScreen) return;
            phoneBurst = activity.Current is { Kind: ActivityKind.PhoneMessage } ? phoneBurst + 1 : 1;
            activity.Show(new Activity(ActivityKind.PhoneMessage, name, Level: phoneBurst, Subtitle: "Received " + t.Name,
                Key: "phone-message", OnClick: () => _window?.OpenFeature(PageId.Phone)));
        };
        vm.Phone.OpenSettingsRequested += () => { settingsVm.SelectNotchLink(); Views.SettingsWindow.ShowSingle(settingsVm); };
        // Pages switched off in Settings stop their listeners; switching them back on restarts them.
        clipboard.SetListening(pages.IsEnabled(PageId.Clipboard));
        pages.Changed += () =>
        {
            clipboard.SetListening(pages.IsEnabled(PageId.Clipboard));
            if (pages.IsEnabled(PageId.Music)) _ = media.StartAsync(); else media.Stop();
            vm.Usage.SetEnabled(pages.IsEnabled(PageId.Usage));
            if (!pages.IsEnabled(PageId.Focus) && vm.Focus.Status != TimerStatus.Idle) vm.Focus.Reset(); // page off = timer off
        };
        // Dev: `--usage-demo [error]` feeds the usage page canned JSON through the real parser (no request, no token read).
        int usageDemo = Array.FindIndex(_args, a => a.Equals("--usage-demo", StringComparison.OrdinalIgnoreCase));
        if (usageDemo >= 0)
        {
            bool fail = usageDemo + 1 < _args.Length && _args[usageDemo + 1].Equals("error", StringComparison.OrdinalIgnoreCase);
            vm.Usage.UseFetcher(_ => Task.FromResult(fail
                ? UsageResult.Fail(UsageFailure.NotSignedIn, "Claude Code isn't signed in on this PC")
                : ClaudeUsageService.Parse(DemoUsageJson(), DateTimeOffset.Now)));
        }
        vm.Usage.SetEnabled(pages.IsEnabled(PageId.Usage)); // the one start-up fetch (then only while visible)
        // Dev: `--focus-demo [end]` starts the timer in the second focus session (or 6 s before the first one ends).
        int focusDemo = Array.FindIndex(_args, a => a.Equals("--focus-demo", StringComparison.OrdinalIgnoreCase));
        if (focusDemo >= 0)
        {
            bool end = focusDemo + 1 < _args.Length && _args[focusDemo + 1].Equals("end", StringComparison.OrdinalIgnoreCase);
            vm.Focus.DevJump(end ? 0 : 2, end ? TimeSpan.FromSeconds(6) : TimeSpan.FromSeconds(18 * 60 + 42));
        }

        // Global ← / → / Space / Esc while the notch is open or hovered, without ever taking focus.
        var keys = Track(new KeyboardHookService(DispatcherQueue.GetForCurrentThread()));
        keys.Start();
        keys.PrimeCapsLock(); // only real changes from here on raise the pill
        // Screenshot shelf: new screenshots land on the Screenshots page (see ScreenshotService for how they're told apart).
        screenshots.PrintScreenTick = () => keys.LastPrintScreenTick;
        screenshots.Captured += async (path, owned) =>
        {
            var item = await shots.AddAsync(path, owned);
            _window?.OnScreenshotAdded(item, settings.Current.ScreenshotAutoOpen);
        };
        void SyncScreenshots()
        {
            screenshots.SetRunning(settings.Current.ScreenshotShelf && pages.IsShown(PageId.Screenshots));
            shots.ApplyLimit();
        }
        pages.Changed += SyncScreenshots;
        settings.Changed += SyncScreenshots;
        SyncScreenshots();
        keys.CapsLockChanged += on => activity.Show(new Activity(ActivityKind.CapsLock, on ? "Caps Lock on" : "Caps Lock off", On: on));
        _window.AttachKeyboard(keys);
        // Settings (single window); the hook never intercepts keys while it is in front.
        vm.OpenSettingsRequested += () => Views.SettingsWindow.ShowSingle(settingsVm);
        vm.OpenApiKeyRequested += () => { settingsVm.SelectApiKey(); Views.SettingsWindow.ShowSingle(settingsVm); };
        Views.SettingsWindow.HandleChanged += h => { keys.PassThroughWindow = h; theme.SetSettingsOpen(h != IntPtr.Zero); };
        // A new UI font: every open window refreshes its text with a short cross-fade (no restart).
        fonts.FontChanged += previous =>
        {
            _window?.ApplyFont(previous);
            Views.SettingsWindow.ApplyFont(previous);
        };

        // Tray (Minimal notch and Start with Windows also live in Settings ▸ General; both stay in sync)
        _tray = new TrayService();
        _tray.SetMinimal(settings.Current.MinimalNotch);
        void SetMinimal(bool on) { vm.MinimalNotch = on; _tray?.SetMinimal(on); settingsVm.General.RefreshToggles(); }
        async void SetStartup(bool on)
        {
            bool result = await StartupService.SetEnabledAsync(on);
            settings.Update(s => s.StartWithWindows = result);
            _tray?.SetStartup(result);
            settingsVm.General.RefreshToggles();
        }
        _tray.MinimalToggled += SetMinimal;
        _tray.StartupToggled += SetStartup;
        settingsVm.General.MinimalChanged += SetMinimal;
        settingsVm.General.StartupChanged += SetStartup;
        _tray.NotificationAccessRequested += NotificationService.OpenPermissionSettings;
        _tray.QuitRequested += Quit;
        _tray.SettingsAvailable = true;
        _tray.SettingsRequested += () => Views.SettingsWindow.ShowSingle(settingsVm);
        _tray.UpdatesRequested += () =>
        {
            settingsVm.SelectUpdates();
            Views.SettingsWindow.ShowSingle(settingsVm);
            if (updates.Status is not (UpdateStatus.Ready or UpdateStatus.Downloading)) _ = updates.CheckAsync(manual: true);
        };
        notifications.AccessChanged += a => Ui.Post(() => _tray?.SetNotificationAccess(a));

        // First-use work that would otherwise land on the first open, once start-up has quietened down.
        _ = Task.Delay(3000).ContinueWith(_ => Ui.Post(() => { if (_window is { } w) MotionBlur.Prime(w.Compositor); }, DispatcherQueuePriority.Low), TaskScheduler.Default);

        // Start everything (all event-driven).
        clock.Start();
        battery.Start();
        network.Start();
        vpn.Start();
        bluetooth.Start();
        power.Start();
        audio.Start();
        hardware.Start();
        brightness.Start();
        brightnessKeys.Start();
        brightnessKeys.FallbackKeyTick = () => keys.LastKeyTick; // PCs whose brightness keys aren't HID buttons
        updates.Start();
        signInCodes.Start(); // Gmail, if it's connected
        notchLink.Start(); // only listens if Notch Link is turned on
        _ = quick.StartAsync();
        // Portable zip: add itself to the Start menu and keep the Run value on this exe (off the UI thread; never throws).
        _ = Task.Run(StartMenuService.EnsureRegistered);
        if (pages.IsEnabled(PageId.Music)) await media.StartAsync();
        // The real state wins (Task Manager / Windows Settings can change it while the app is closed), so the
        // switch in Settings ▸ General and the saved value match what Windows will actually do.
        bool startup = await StartupService.IsEnabledAsync();
        _tray.SetStartup(startup);
        if (settings.Current.StartWithWindows != startup) settings.Update(s => s.StartWithWindows = startup);
        settingsVm.General.RefreshToggles();
        await notifications.StartAsync();

        // Dev: `--palette [text]` opens the command palette (with that text typed) a moment after start.
        int palArg = Array.FindIndex(_args, a => a.Equals("--palette", StringComparison.OrdinalIgnoreCase));
        if (palArg >= 0)
        {
            string text = palArg + 1 < _args.Length && !_args[palArg + 1].StartsWith("--") ? _args[palArg + 1] : "";
            var pt = DispatcherQueue.GetForCurrentThread().CreateTimer();
            pt.IsRepeating = false;
            pt.Interval = TimeSpan.FromMilliseconds(3000);
            pt.Tick += (_, _) => { pt.Stop(); _window?.DevPalette(text); };
            pt.Start();
            _devTimers.Add(pt); // kept referenced, or it can be collected before it fires
        }
        if (_args.Contains("--markup", StringComparer.OrdinalIgnoreCase))
        {
            var mt = DispatcherQueue.GetForCurrentThread().CreateTimer();
            mt.IsRepeating = false;
            mt.Interval = TimeSpan.FromMilliseconds(1500);
            mt.Tick += (_, _) => { mt.Stop(); _window?.DevMarkup(); };
            mt.Start();
            _devTimers.Add(mt); // kept referenced, or it can be collected before it fires
        }
        // Dev: `--header notifications|quick` opens the header pop-up a moment after start (use with --open).
        int headerArg = Array.FindIndex(_args, a => a.Equals("--header", StringComparison.OrdinalIgnoreCase));
        if (headerArg >= 0)
        {
            var panel = headerArg + 1 < _args.Length && _args[headerArg + 1].StartsWith("q", StringComparison.OrdinalIgnoreCase)
                ? PageId.QuickActions : PageId.Notifications;
            var ht = DispatcherQueue.GetForCurrentThread().CreateTimer();
            ht.IsRepeating = false;
            ht.Interval = TimeSpan.FromMilliseconds(1500);
            ht.Tick += (_, _) => { ht.Stop(); _window?.DevHeaderPopup(panel); };
            ht.Start();
            _devTimers.Add(ht); // kept referenced, or it can be collected before it fires
        }

        // Dev: `--phone-demo [burst|typing|all]` plays fake incoming messages into the Phone page's thread (not stored, no
        // phone needed; the page shows the paired phone's thread): typing then a message, a burst of 6, then one more.
        // Dev: `--claude-demo [run|notasks|permission|input|error|done|all|page|prompts]` plays fake Claude Code sessions into the closed
        // notch's progress strip and the Claude page ("page": two sessions with tasks, agents and context; with `--open claude`;
        // "prompts": three permission prompts in the card, answers only logged)
        // (private session list: nothing reaches Claude Code or the real sessions).
        int claudeDemo = Array.FindIndex(_args, a => a.Equals("--claude-demo", StringComparison.OrdinalIgnoreCase));
        if (claudeDemo >= 0 && _window != null)
        {
            string which = claudeDemo + 1 < _args.Length && !_args[claudeDemo + 1].StartsWith("--") ? _args[claudeDemo + 1] : "all";
            _ = _window.ClaudeDemoAsync(which == "done" ? "run" : which);
        }

        int phoneDemo = Array.FindIndex(_args, a => a.Equals("--phone-demo", StringComparison.OrdinalIgnoreCase));
        if (phoneDemo >= 0) _ = PhoneDemoAsync(vm.Phone, phoneDemo + 1 < _args.Length ? _args[phoneDemo + 1] : "all");
        int open = Array.FindIndex(_args, a => a.Equals("--open", StringComparison.OrdinalIgnoreCase));
        if (open >= 0)
        {
            // `--open <index|music|clipboard|ask|usage|focus|hub> [delay ms]`: pins the notch open on that page.
            string which = open + 1 < _args.Length ? _args[open + 1] : "0";
            int page = int.TryParse(which, out var pg) ? pg
                : Enum.TryParse<PageId>(which, ignoreCase: true, out var id) ? Math.Max(0, vm.Pages.Enabled.ToList().IndexOf(id)) : 0;
            _window.DevHoldOpen = true;
            int delay = open + 2 < _args.Length && int.TryParse(_args[open + 2], out var dl) ? dl : 0;
            if (delay <= 0) _window.PinOpen(page);
            else
            {
                var t = _devOpen = DispatcherQueue.GetForCurrentThread().CreateTimer();
                t.IsRepeating = false;
                t.Interval = TimeSpan.FromMilliseconds(delay);
                t.Tick += (_, _) => _window?.PinOpen(page);
                t.Start();
            }
        }
        if (_args.Contains("--nav-icons", StringComparer.OrdinalIgnoreCase)) _window.ShowNavigatorIcons();
        // Dev: `--progress-debug` opens a panel that puts the battery / Claude usage indicators into every state (fake data only).
        if (_args.Contains("--progress-debug", StringComparer.OrdinalIgnoreCase)) { _progressDebug = new Views.ProgressDebugWindow(vm, _window); _progressDebug.Activate(); }
        // Dev: `--media-trace` times media commands / events / publishes in media.log; `--media-test` also presses
        // play-pause, play-pause, next and previous on the current player, a few seconds apart.
        if (_args.Contains("--media-trace", StringComparer.OrdinalIgnoreCase) || _args.Contains("--media-test", StringComparer.OrdinalIgnoreCase))
            MediaService.Trace = true;
        if (_args.Contains("--media-test", StringComparer.OrdinalIgnoreCase))
        {
            var steps = new Action[] { () => vm.Music.PlayPauseCommand.Execute(null), () => vm.Music.PlayPauseCommand.Execute(null),
                                       () => vm.Music.NextCommand.Execute(null), () => vm.Music.PreviousCommand.Execute(null) };
            int i = 0;
            var t = _devMedia = DispatcherQueue.GetForCurrentThread().CreateTimer();
            t.Interval = TimeSpan.FromSeconds(4);
            t.Tick += (_, _) => { if (i < steps.Length) steps[i++](); else t.Stop(); };
            t.Start();
        }
        // Dev: `--track-demo` replays the media player's track-change slide every 2.5 s, alternating direction (the motion
        // blur's soft text and cover). It sends no media command: the song is never skipped.
        if (_args.Contains("--track-demo", StringComparer.OrdinalIgnoreCase))
        {
            int dir = +1;
            var t = _devTrack = DispatcherQueue.GetForCurrentThread().CreateTimer();
            t.Interval = TimeSpan.FromMilliseconds(2500);
            t.Tick += (_, _) => { _window?.DevReplayTrackChange(dir); dir = -dir; };
            t.Start();
        }
        // Dev: `--page-demo` (with `--open 0`): changes page on a loop, a plain change then quick ones that interrupt each
        // other (forward, forward again mid-way, back mid-way), to compare Page change: depth / slide and check that a
        // change mid-animation carries on smoothly. Every step: [delay before it in ms, page index].
        // Dev: `--shelf open|closed|demo` (with `--open clipboard`): the Shelf strip open or closed for this run (never saved);
        // demo closes and reopens it on a loop, the last two presses interrupting each other mid-way.
        int shelfAt = Array.FindIndex(_args, a => a.Equals("--shelf", StringComparison.OrdinalIgnoreCase));
        if (shelfAt >= 0 && shelfAt + 1 < _args.Length)
        {
            string how = _args[shelfAt + 1].ToLowerInvariant();
            if (how is "open" or "closed") vm.Shelf.PreviewOpen(how == "open");
            else if (how == "demo")
            {
                var waits = new[] { 2500, 2500, 2500, 90, 2500, 90 };
                int k = 0;
                var t = _devShelf = DispatcherQueue.GetForCurrentThread().CreateTimer();
                t.IsRepeating = false;
                t.Interval = TimeSpan.FromMilliseconds(waits[0]);
                t.Tick += (_, _) =>
                {
                    vm.Shelf.PreviewOpen(!vm.Shelf.IsOpen);
                    t.Interval = TimeSpan.FromMilliseconds(waits[++k % waits.Length]);
                    t.Start();
                };
                t.Start();
            }
        }
        // Dev: `--clip-demo` (with `--open clipboard --demo`): puts a few of the app's own files on the Shelf for this run
        // (never saved), then loops the carousel: next, next, back, "Copied" on the centre card (the real clipboard is
        // never touched), the Text / Images / All filters.
        if (_args.Contains("--clip-demo", StringComparer.OrdinalIgnoreCase))
        {
            var dir = AppContext.BaseDirectory;
            var samples = new[] { "DynamicNotch.dll", "Assets\\AppIcon.ico", "Assets" }.Select(p => System.IO.Path.Combine(dir, p))
                .Where(p => System.IO.File.Exists(p) || System.IO.Directory.Exists(p)).ToList();
            vm.Shelf.AddPreview(samples);
            var steps = new Action<Views.ClipboardShelfPage>[]
            {
                p => p.DevStep(+1), p => p.DevStep(+1), p => p.DevStep(-1), p => p.DevFlashCopied(),
                p => p.DevFilter(1), p => p.DevFilter(3), p => p.DevFilter(0), p => p.DevStep(-1),
            };
            int k = 0;
            var t = _devClip = DispatcherQueue.GetForCurrentThread().CreateTimer();
            t.Interval = TimeSpan.FromMilliseconds(1600);
            t.Tick += (_, _) => { if (_window?.DevShelfPage is { } page) steps[k++ % steps.Length](page); };
            t.Start();
        }
        int pageDemoAt = Array.FindIndex(_args, a => a.Equals("--page-demo", StringComparison.OrdinalIgnoreCase));
        if (pageDemoAt >= 0)
        {
            bool fromEnd = pageDemoAt + 1 < _args.Length && _args[pageDemoAt + 1].Equals("last", StringComparison.OrdinalIgnoreCase);
            var script = new (int ms, int page)[] { (1800, 1), (1800, 0), (1800, 1), (150, 2), (1800, 1), (200, 0), (1800, 2), (120, 1), (120, 2), (1800, 0) };
            int k = 0;
            var t = _devPages = DispatcherQueue.GetForCurrentThread().CreateTimer();
            t.IsRepeating = false;
            void Next()
            {
                var (ms, page) = script[k];
                t.Interval = TimeSpan.FromMilliseconds(ms);
                t.Start();
            }
            t.Tick += (_, _) =>
            {
                int n = vm.Pages.Enabled.Count;
                // `--page-demo last`: the same steps counted from the last page backwards (e.g. the Claude page and back).
                int page = fromEnd ? n - 1 - script[k].page : script[k].page;
                if (n > 1) vm.PageIndex = Math.Clamp(page, 0, n - 1);
                k = (k + 1) % script.Length;
                Next();
            };
            Next();
        }
        // Dev: `--spotify-panel [search:<text> | playlist[:<n>]]` (with `--open music`): opens the media player's Spotify
        // panel, then optionally types a search or opens the n-th playlist. Read-only: nothing is played or queued.
        int spIdx = Array.FindIndex(_args, a => a.Equals("--spotify-panel", StringComparison.OrdinalIgnoreCase));
        if (spIdx >= 0)
        {
            string what = spIdx + 1 < _args.Length && !_args[spIdx + 1].StartsWith("--") ? _args[spIdx + 1] : "";
            var lib = vm.SpotifyLibrary;
            var t = _devSpotify = DispatcherQueue.GetForCurrentThread().CreateTimer();
            int step = 0;
            t.Interval = TimeSpan.FromMilliseconds(2500);
            t.Tick += (_, _) =>
            {
                step++;
                if (step == 1 && what.Equals("queue", StringComparison.OrdinalIgnoreCase)) { lib.OpenQueue(); t.Stop(); return; }
                if (step == 1 && what.Equals("queue-demo", StringComparison.OrdinalIgnoreCase)) { lib.DevQueueDemo(); t.Stop(); return; }
                if (step == 1 && what.Equals("queue-demo-play", StringComparison.OrdinalIgnoreCase)) { lib.DevQueueDemo(playThird: true); t.Stop(); return; }
                if (step == 1) { lib.Open(); if (what.Length == 0) t.Stop(); return; }
                t.Stop();
                if (what.StartsWith("search:", StringComparison.OrdinalIgnoreCase)) { lib.Query = what[7..]; _window?.DevFocusSpotifySearch(); }
                else if (what.Equals("liked", StringComparison.OrdinalIgnoreCase)) lib.OpenPlaylist(SpotifyService.LikedSongs);
                else if (what.StartsWith("playlist", StringComparison.OrdinalIgnoreCase))
                {
                    int n = what.Contains(':') && int.TryParse(what.Split(':')[1], out var k) ? k : 0;
                    var all = lib.Sections.SelectMany(s => s.Items).ToList();
                    if (all.Count > 0) lib.OpenPlaylist(all[Math.Clamp(n, 0, all.Count - 1)]);
                }
            };
            t.Start();
        }
        // Dev: `--preview` opens the clipboard preview card for the first tile (after the demo items arrive).
        if (_args.Contains("--preview", StringComparer.OrdinalIgnoreCase))
        {
            var t = _devPreview = DispatcherQueue.GetForCurrentThread().CreateTimer();
            t.IsRepeating = false;
            t.Interval = TimeSpan.FromMilliseconds(2500);
            t.Tick += (_, _) => _window?.ShowFirstPreview();
            t.Start();
        }
        // Dev: `--perf-all` measures startup, then (after a 25 s idle window for external CPU sampling) the
        // expand, every page switch, both popups, the clipboard preview and the collapse, into perf.log.
        if (_args.Contains("--perf-all", StringComparer.OrdinalIgnoreCase)) StartPerfRun(vm);
        // Dev: `--perf-memory` visits fixed points (start, every page, ten copied screenshots, closed again) and notes the
        // memory at each in perf.log; scripts/memory-check.ps1 runs it.
        if (memoryRun) _ = MemoryRunAsync(vm);
        if (_args.Contains("--perf-overlay", StringComparer.OrdinalIgnoreCase)) Views.PerfOverlay.Show();
        // Dev: `--perf-popovers` opens page 4 and opens/closes the Bluetooth and Wi-Fi popups a few times,
        // writing click → frame → list timings to %LocalAppData%\DynamicNotch\perf.log.
        if (_args.Contains("--perf-popovers", StringComparer.OrdinalIgnoreCase))
        {
            PerfLog.Enabled = true;
            _window.DevHoldOpen = true;
            var t = _devPerf = DispatcherQueue.GetForCurrentThread().CreateTimer();
            int step = 0;
            t.Interval = TimeSpan.FromMilliseconds(1800);
            t.Tick += (_, _) =>
            {
                var quick = _window?.DevQuickActions;
                if (quick == null) return;
                int s = step++;
                if (s == 0) { _window!.PinOpen(0); _window.DevHeaderPopup(PageId.QuickActions); return; }
                if (s > 16) { quick.ClosePopover(); t.Stop(); return; }
                if (s % 2 == 1) quick.DevOpenPopover(bluetooth: s <= 8); else quick.ClosePopover();
            };
            t.Start();
        }
        // Dev: `--settings [pages]` opens the Settings window (on the Pages tab with `pages`).
        int settingsArg = Array.FindIndex(_args, a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase));
        if (settingsArg >= 0)
        {
            string tab = settingsArg + 1 < _args.Length ? _args[settingsArg + 1].ToLowerInvariant() : "";
            object content = tab switch
            {
                "custom" => settingsVm.Customisation, "layout" or "pages" => settingsVm.Layout, "palette" => settingsVm.PaletteTab,
                "pills" => settingsVm.Pills, "focus" => settingsVm.Focus, "updates" => settingsVm.Updates,
                "notchlink" => (object?)settingsVm.NotchLink ?? settingsVm.General,
                "claude" => (object?)settingsVm.ClaudeCode ?? settingsVm.General, _ => settingsVm.General,
            };
            if (tab == "key") settingsVm.SelectApiKey(); // the key lives in General now
            else settingsVm.SelectedTab = settingsVm.Tabs.First(t => ReferenceEquals(t.Content, content));
            Views.SettingsWindow.ShowSingle(settingsVm);
        }
        // Dev: `--ask-demo [error|thinking] [focus|select]` opens Ask (pinned; with `focus`, as the hotkey does) and plays a local, canned
        // conversation: no request is made and the saved key is never read.
        int askDemo = Array.FindIndex(_args, a => a.Equals("--ask-demo", StringComparison.OrdinalIgnoreCase));
        if (askDemo >= 0)
        {
            string mode = askDemo + 1 < _args.Length ? _args[askDemo + 1].ToLowerInvariant() : "";
            vm.Ask.UseStream((history, onText, ct) => DemoStreamAsync(mode, onText, ct));
            _window.DevHoldOpen = true;
            var t = _devAsk = DispatcherQueue.GetForCurrentThread().CreateTimer();
            int step = 0;
            t.Interval = TimeSpan.FromMilliseconds(1200);
            t.Tick += (_, _) =>
            {
                switch (step++)
                {
                    case 0:
                        if (_args.Contains("focus", StringComparer.OrdinalIgnoreCase)) _window?.InvokeAskHotkey(); // takes keyboard focus, like the hotkey
                        else { _window?.PinOpen(0); _window?.InvokeAskHotkey(); }
                        break;
                    case 1:
                        if (_args.Contains("focus", StringComparer.OrdinalIgnoreCase)) { t.Stop(); break; } // focus check: just the open box
                        if (_args.Contains("select", StringComparer.OrdinalIgnoreCase)) { t.Stop(); vm.Ask.SelectAreaCommand.Execute(null); break; } // region selector check
                        vm.Ask.Attach(new Screenshot("", DemoImage(), 320, 200));
                        vm.Ask.InputText = "What does this chart show?";
                        break;
                    case 2: vm.Ask.SendCommand.Execute(null); t.Stop(); break;
                }
            };
            t.Start();
        }
        // Dev: `--toggle` opens and closes the notch every 1.8 s (to measure the morph without moving the mouse).
        if (_args.Contains("--toggle", StringComparer.OrdinalIgnoreCase))
        {
            var tg = _devToggle = DispatcherQueue.GetForCurrentThread().CreateTimer();
            tg.Interval = TimeSpan.FromMilliseconds(1800);
            tg.Tick += (_, _) => _window?.DevToggle();
            tg.Start();
        }
        // Dev: `--cycle` steps through the pages every 1.6 s (to measure page slides without key presses).
        if (_args.Contains("--cycle", StringComparer.OrdinalIgnoreCase))
        {
            var cycle = _devCycle = DispatcherQueue.GetForCurrentThread().CreateTimer();
            cycle.Interval = TimeSpan.FromMilliseconds(1600);
            cycle.Tick += (_, _) => vm.PageIndex = (vm.PageIndex + 1) % Math.Max(1, vm.PageCount);
            cycle.Start();
        }
        // Dev: `--nav-spam` jumps to a random page every 70 ms for 3 s, starting 2 s in (the navigator's jelly pill and
        // the page transition must retarget from wherever they are, never snap).
        if (_args.Contains("--nav-spam", StringComparer.OrdinalIgnoreCase))
        {
            var spam = DispatcherQueue.GetForCurrentThread().CreateTimer();
            var rng = new Random(7);
            long until = Environment.TickCount64 + 5000, from = Environment.TickCount64 + 2000;
            spam.Interval = TimeSpan.FromMilliseconds(70);
            spam.Tick += (t, _) =>
            {
                long now = Environment.TickCount64;
                if (now >= until) { t.Stop(); return; }
                if (now >= from) vm.PageIndex = rng.Next(Math.Max(1, vm.PageCount));
            };
            spam.Start();
            _devTimers.Add(spam);
        }

        // `DynamicNotch.exe --demo` queues one of each pill so the animations can be checked.
        if (_args.Contains("--demo", StringComparer.OrdinalIgnoreCase))
        {
            vm.Devices.AddPreview(new ConnectedDevice("demo-buds", "Demo Buds", DeviceKind.Headphones, 76));
            vm.Devices.AddPreview(new ConnectedDevice("demo-mouse", "Demo Mouse", DeviceKind.Mouse, 34));
            vm.Devices.AddPreview(new ConnectedDevice("demo-pad", "Demo Controller", DeviceKind.Controller, 12));
            vm.Devices.AddPreview(new ConnectedDevice("demo-spk", "Demo Speaker", DeviceKind.Speaker, null));
            // Sample clipboard items (memory only: the real clipboard and the shelf file are untouched).
            vm.Clipboard.AddPreview(new ClipContent { Kind = ClipKind.Text, Text = "Meeting moved to 4pm. Bring the quarterly numbers and the draft for the new onboarding flow.", Fingerprint = "demo:t1" });
            vm.Clipboard.AddPreview(new ClipContent { Kind = ClipKind.Link, Text = "https://learn.microsoft.com/windows/apps/windows-app-sdk/", Fingerprint = "demo:l1" });
            vm.Clipboard.AddPreview(new ClipContent { Kind = ClipKind.Image, Image = await DemoClipAsync(DemoImage()), Fingerprint = "demo:i1" });
            vm.Clipboard.AddPreview(new ClipContent { Kind = ClipKind.Text, Text = "dotnet build -c Release", Fingerprint = "demo:t2" });
            await Task.Delay(1500);
            vm.EnqueuePill(new PillRequest(PillSource.Device, "WH-1000XM5", "Connected", Icons.Headphone, Badge: "80%"));
            vm.EnqueuePill(new PillRequest(PillSource.Network, "Wi-Fi connected", "Home-5G", Icons.Wifi));
            vm.EnqueuePill(new PillRequest(PillSource.Vpn, "VPN connected", "WireGuard", Icons.Vpn));
            vm.EnqueuePill(new PillRequest(PillSource.Power, "Charging", "64%", Icons.Bolt, Badge: "64%"));
            vm.EnqueuePill(new PillRequest(PillSource.App, "Alex", "Are we still on for 7?", Icons.Bell, AppName: "Messages"));
        }

        // Dev: `--charge-demo` flips the notch's own battery between charging and not every 6 s, with the matching pills.
        if (_args.Contains("--charge-demo", StringComparer.OrdinalIgnoreCase))
        {
            bool plugged = false;
            var ct = _devCharge = DispatcherQueue.GetForCurrentThread().CreateTimer();
            ct.Interval = TimeSpan.FromSeconds(6);
            ct.Tick += (_, _) =>
            {
                plugged = !plugged;
                vm.Status.DevSetCharging(plugged);
                double pct = Math.Max(0, vm.Status.BatteryPercent) / 100.0;
                activity.Show(new Activity(ActivityKind.Charging, plugged ? "Charging" : "On battery", pct, On: plugged, Subtitle: plugged ? "1 h 40 min until full" : "2 h 10 min left"));
            };
            ct.Start();
        }

        // Dev: `--activity-demo [kind]` plays each activity pill in turn (or one kind repeatedly), all local and fake:
        // nothing is read from or changed on the PC.
        int actDemo = Array.FindIndex(_args, a => a.Equals("--activity-demo", StringComparison.OrdinalIgnoreCase));
        if (actDemo >= 0)
        {
            string only = actDemo + 1 < _args.Length ? _args[actDemo + 1].ToLowerInvariant() : "";
            var steps = new List<(string kind, Action show)>
            {
                ("volume", () => activity.Show(new Activity(ActivityKind.Volume, "Volume", 0.35, OnSet: _ => { }))),
                ("volume", () => activity.Show(new Activity(ActivityKind.Volume, "Volume", 0.72, OnSet: _ => { }))),
                ("brightness", () => activity.Show(new Activity(ActivityKind.Brightness, "Brightness", 0.6, OnSet: _ => { }))),
                ("caps", () => activity.Show(new Activity(ActivityKind.CapsLock, "Caps Lock on", On: true))),
                ("caps", () => activity.Show(new Activity(ActivityKind.CapsLock, "Caps Lock off", On: false))),
                ("charging", () => activity.Show(new Activity(ActivityKind.Charging, "Charging", 0.64, On: true, Subtitle: "1 h 10 min until full"))),
                ("download", () => activity.Show(new Activity(ActivityKind.Download, "Quarterly report.pdf", null, "12.4 MB", Subtitle: "12.4 MB", Key: "demo"))),
                ("download", () => activity.Show(new Activity(ActivityKind.Download, "Downloaded", null, "", On: true, Subtitle: "Quarterly report.pdf", Key: "demo"))),
                ("update", () => activity.Show(new Activity(ActivityKind.Update, "Update available", Subtitle: "Version 2.2.0", Value: "Update"))),
                ("lowbattery", () => activity.Show(new Activity(ActivityKind.LowBattery, "Low battery", 0.12, Subtitle: "25 min left"))),
                ("nextsong", () => _window?.DevNextSong("Midnight Drive", "The Night Shift")),
                // A made-up code through the real path (duplicate check, full-screen hold); repeats within 2 min are dropped.
                ("signincode", () => signInCodes.Report("Example", "482913", CodeSource.Notification)),
            };
            if (only.Length > 0 && !only.StartsWith("-")) steps = steps.Where(s => s.kind == only).ToList();
            vm.Hub.Record(new PillRequest(PillSource.Device, "WH-1000XM5", "Connected · 80%", Icons.Headphone));
            vm.Hub.Record(new PillRequest(PillSource.Network, "Wi-Fi connected", "Home-5G", Icons.Wifi));
            vm.Hub.Record(new PillRequest(PillSource.App, "Alex", "Are we still on for 7?", Icons.Bell, AppName: "Messages"));
            int i = 0;
            var t = _devActivity = DispatcherQueue.GetForCurrentThread().CreateTimer();
            t.Interval = TimeSpan.FromMilliseconds(2600);
            t.Tick += (_, _) => { if (steps.Count > 0) steps[i++ % steps.Count].show(); };
            t.Start();
        }
    }

    private DispatcherQueueTimer? _devPerfAll;
    private Window? _progressDebug; // dev: `--progress-debug`

    /// <summary>Dev (`--perf-memory`): the notch at rest, after every page, after ten copied screenshots, and closed again.
    /// Each "MEM-POINT" is held for a few seconds so the script can read the system's own counters too.</summary>
    private async Task MemoryRunAsync(MainViewModel? vm)
    {
        async Task Point(string name, int settleSeconds)
        {
            await Task.Delay(TimeSpan.FromSeconds(settleSeconds));
            PerfLog.Memory("at " + name);
            PerfLog.Note("MEM-POINT " + name);
            await Task.Delay(TimeSpan.FromSeconds(8));
        }
        await Point("start", 45);
        if (vm == null || _args.Contains("start")) { PerfLog.Note("MEM-DONE"); return; } // `--perf-memory start`: at rest only
        _window!.PinOpen(0);
        for (int p = 0; p < vm.Pages.Enabled.Count; p++)
        {
            vm.PageIndex = p;
            await Task.Delay(1800);
            PerfLog.Memory("page " + vm.Pages.Enabled[p]);
        }
        await Point("pages", 2);
        int clip = vm.Pages.Enabled.ToList().IndexOf(PageId.Clipboard);
        if (clip >= 0) vm.PageIndex = clip;
        var pixels = new byte[2256 * 1504 * 4]; // one buffer for them all, so the test's own garbage isn't measured
        for (int i = 0; i < 10; i++)
        {
            vm.Clipboard.AddPreview(new ClipContent { Kind = ClipKind.Image, Image = await DemoClipAsync(DemoImage(2256, 1504, seed: i, pixels)), Fingerprint = $"mem:{i}" });
            await Task.Delay(400);
        }
        await Point("images", 5);
        _window.DevToggle();
        await Point("closed", 60);
        PerfLog.Note("MEM-DONE");
    }

    /// <summary>Dev (`--perf-all`): startup time, a quiet idle window, then each animation traced in perf.log.</summary>
    private void StartPerfRun(MainViewModel vm)
    {
        PerfLog.Enabled = true;
        _window!.DevHoldOpen = true;
        EventHandler<object>? first = null;
        first = (_, _) =>
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= first;
            double ms = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
            PerfLog.Note($"startup: first frame {ms:0} ms after process start");
        };
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += first;

        var steps = new List<(string name, Action act)>();
        steps.Add(("#IDLE-START (collapsed, 25 s)", () => { }));
        for (int k = 0; k < 16; k++) steps.Add(("", () => { })); // 16 × 1.6 s ≈ 25 s of idle
        steps.Add(("#IDLE-END", () => { }));
        steps.Add(("Expand (collapsed → open)", () => _window?.PinOpen(0)));
        steps.Add(("#MUSIC-START (expanded music page, 10 s)", () => { }));
        for (int k = 0; k < 6; k++) steps.Add(("", () => { }));
        steps.Add(("#MUSIC-END", () => { }));
        // The media page's own motions (Phase C blur): the track slide replayed (no media command), and the lyrics layout
        // opened and closed again (two toggles: the saved LyricsPanelOpen ends as it was).
        steps.Add(("Track change (replay)", () => _window?.DevReplayTrackChange(+1)));
        steps.Add(("-hover", () => _window?.DevHoverLyricsButton())); // as the pointer does on its way to a click
        steps.Add(("Lyrics open", () => vm.Lyrics.TogglePanel()));
        steps.Add(("Lyrics close", () => vm.Lyrics.TogglePanel()));
        int n = vm.Pages.Enabled.Count;
        for (int p = 1; p < n; p++)
        {
            int to = p;
            steps.Add(($"Page switch {vm.Pages.Enabled[to - 1]} → {vm.Pages.Enabled[to]}", () => vm.PageIndex = to));
        }
        steps.Add(("Quick actions pop-up", () => _window?.DevHeaderPopup(PageId.QuickActions)));
        steps.Add(("!Bluetooth", () => _window?.DevQuickActions.DevOpenPopover(true)));
        steps.Add(("-close", () => _window?.DevQuickActions.ClosePopover()));
        steps.Add(("!Wi-Fi", () => _window?.DevQuickActions.DevOpenPopover(false)));
        steps.Add(("-close", () => _window?.DevQuickActions.ClosePopover()));
        steps.Add(("Notifications pop-up", () => _window?.DevHeaderPopup(PageId.Notifications)));
        steps.Add(("-close", () => _window?.DevHeaderPopup(null)));
        // Ask and the palette as they open from their header icons (slide in over the pages, then back).
        steps.Add(("Ask overlay", () => _window?.DevHeaderPopup(PageId.Ask)));
        steps.Add(("-close", () => _window?.DevCloseOverlay()));
        steps.Add(("Palette overlay", () => _window?.DevHeaderPopup(PageId.Palette)));
        steps.Add(("-close", () => _window?.DevCloseOverlay()));
        int clip = vm.Pages.Enabled.ToList().IndexOf(PageId.Clipboard);
        if (clip >= 0)
        {
            steps.Add(($"Page switch → Clipboard", () => vm.PageIndex = clip));
            steps.Add(("Clipboard hover preview", () => _window?.ShowFirstPreview()));
        }
        steps.Add(("Collapse (open → collapsed)", () => _window?.DevToggle()));
        // `--perf-all quick`: without the idle and music waits (those are for sampling CPU from outside).
        if (_args.Contains("quick", StringComparer.OrdinalIgnoreCase)) steps.RemoveAll(s => s.name.Length == 0);
        // `--perf-all twice`: everything again in the same run, since the first time of each thing includes one-off work.
        if (_args.Contains("twice", StringComparer.OrdinalIgnoreCase))
            foreach (var (name, act) in steps.Skip(steps.FindIndex(s => s.name.StartsWith("Expand"))).ToList())
                steps.Add((name.Length == 0 || "#-!".Contains(name[0]) ? name : name + " (2nd)", act));
        steps.Add(("#DONE", () => { }));

        int i = 0;
        var t = _devPerfAll = DispatcherQueue.GetForCurrentThread().CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(1600);
        t.Tick += (_, _) =>
        {
            if (i >= steps.Count) { t.Stop(); return; }
            var (name, act) = steps[i++];
            if (name.StartsWith("#")) { PerfLog.End(); PerfLog.Note(name[1..]); act(); return; }
            if (name == "") return;
            if (name.StartsWith("-")) { act(); return; }        // popup traces end on their own Closed
            if (!name.StartsWith("!")) PerfLog.Begin(name);    // popup opens begin their own trace
            act();
        };
        t.Start();
    }

    /// <summary>A download's progress / result as an activity pill (and a history entry when it finishes).</summary>
    private static void ShowDownload(ActivityViewModel activity, HubViewModel hub, DownloadInfo d)
    {
        string value = d.Done ? "" : d.Fraction is { } f ? $"{f * 100:0}%" : FormatBytes(d.Received);
        Action? open = d.FinalPath is { } path ? () => RevealInExplorer(path) : null;
        string title = d.Done ? d.Failed ? "Download failed" : "Downloaded" : d.Name;
        activity.Show(new Activity(ActivityKind.Download, title, d.Fraction, value, On: d.Done, Subtitle: d.Done ? d.Name : FormatBytes(d.Received),
            Failed: d.Failed, OnClick: open, Key: d.Key));
        if (d.Done && !d.Failed && d.FinalPath != null) hub.Record(new PillRequest(PillSource.System, "Downloaded", d.Name, Icons.Download, OnClick: open));
    }

    private static string FormatBytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };

    private static void RevealInExplorer(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); } catch { }
    }

    /// <summary>Dev: a canned streamed answer (or a canned failure), chunk by chunk, entirely local.</summary>
    private static async Task DemoStreamAsync(string mode, Action<string> onText, CancellationToken ct)
    {
        await Task.Delay(mode == "thinking" ? 600_000 : 1400, ct);
        if (mode == "error") throw new ClaudeException(ClaudeErrorKind.NoKey, "Add your Claude API key in Settings to use Ask");
        const string answer =
            "## Quarterly revenue\n\nThe chart shows **revenue by quarter**, rising steadily from Q1 to Q4.\n\n" +
            "- Q1 starts lowest, around `1.2M`\n- Q3 has the **biggest jump** (+28%)\n- Q4 ends at roughly `2.1M`\n\n" +
            "1. Growth is consistent\n2. No quarter declined\n\n```\nq4 / q1 = 1.75x\n```\n\n" +
            "Overall it's a healthy upward trend; the Q3 jump is worth a closer look.";
        for (int i = 0; i < answer.Length; i += 6)
        {
            onText(answer.Substring(i, Math.Min(6, answer.Length - i)));
            await Task.Delay(30, ct);
        }
    }

    /// <summary>Dev: a usage response in the expected (unofficial) shape, with resets relative to now.</summary>
    /// <summary>`--phone-demo`: fake incoming Notch Link traffic for checking the Phone page's motion (see the flag's comment).</summary>
    private static async Task PhoneDemoAsync(PhoneViewModel phone, string which)
    {
        bool all = which.Equals("all", StringComparison.OrdinalIgnoreCase);
        await Task.Delay(3000);
        if (all || which.Equals("typing", StringComparison.OrdinalIgnoreCase))
        {
            phone.DemoTyping(true);
            await Task.Delay(2200);
            phone.DemoIncoming("Typed this one, so you saw the dots first");
            await Task.Delay(2500);
        }
        if (all || which.Equals("burst", StringComparison.OrdinalIgnoreCase))
        {
            // Back to back, like the phone's queue arriving after it reconnects: the thread staggers them.
            foreach (var text in new[] { "Burst 1 of 6", "Burst 2: same group, tight spacing", "Burst 3", "Burst 4, a longer one to check how wrapping looks in the middle of a group", "Burst 5", "Burst 6, the last one gets the tail" })
                phone.DemoIncoming(text);
            await Task.Delay(3000);
        }
        if (all) phone.DemoIncoming("And a single one after a pause");
    }

    private static string DemoUsageJson()
    {
        string At(TimeSpan t) => DateTimeOffset.UtcNow.Add(t).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        return $$"""
        { "five_hour": { "utilization": 42.0, "resets_at": "{{At(TimeSpan.FromMinutes(134))}}" },
          "seven_day": { "utilization": 71.0, "resets_at": "{{At(TimeSpan.FromHours(77))}}" },
          "seven_day_oauth_apps": null,
          "seven_day_opus": null,
          "seven_day_sonnet": { "utilization": 88.0, "resets_at": "{{At(TimeSpan.FromHours(77))}}" } }
        """;
    }

    /// <summary>A colourful gradient (320×200 for the `--demo` image tile; <paramref name="seed"/> shifts its colours).</summary>
    private static Windows.Graphics.Imaging.SoftwareBitmap DemoImage(int w = 320, int h = 200, int seed = 0, byte[]? into = null)
    {
        var px = into ?? new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int i = (y * w + x) * 4;
            px[i] = (byte)(255 * y / h + seed * 20); px[i + 1] = (byte)(120 + 100 * x / w); px[i + 2] = (byte)(255 - 255 * x / w); px[i + 3] = 255;
        }
        return Windows.Graphics.Imaging.SoftwareBitmap.CreateCopyFromBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(px),
            Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8, w, h, Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied);
    }

    /// <summary>Dev: an image as the clipboard would hand it over (a stream, decoded by <see cref="ClipImage"/>).</summary>
    private static async Task<ClipImage?> DemoClipAsync(Windows.Graphics.Imaging.SoftwareBitmap bitmap)
    {
        using var full = bitmap;
        using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.BmpEncoderId, stream);
        encoder.SetSoftwareBitmap(full);
        await encoder.FlushAsync();
        stream.Seek(0);
        return await ClipImage.LoadAsync(stream);
    }

    private readonly List<object> _devTimers = new();

    private T Track<T>(T disposable) where T : IDisposable
    {
        _disposables.Add(disposable);
        return disposable;
    }

    private void Quit()
    {
        foreach (var d in _disposables)
        {
            try { d.Dispose(); } catch { }
        }
        _disposables.Clear();
        _tray?.Dispose();
        _tray = null;
        _window?.CloseNotch();
        Exit();
    }
}
