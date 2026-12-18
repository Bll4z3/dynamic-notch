using System.ComponentModel;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Interop;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using DynamicNotch.Views;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WinRT.Interop;

namespace DynamicNotch;

public enum NotchState { Collapsed, Pill, Activity, Expanded }

/// <summary>
/// The overlay window. Owns the notch state machine (collapsed ▸ pill ▸ expanded), same rules as the
/// WPF app. The difference is who draws the frames: every spring is baked into a compositor animation
/// (<see cref="CompSpring"/>) and every visual follows the springs through compositor expressions, so
/// the morph runs at the display's refresh rate and the app does no per-frame work at all. The app
/// still knows where each spring is at any moment (same maths), which it uses to time content reveals
/// and to keep the click-through window region just big enough for the animated shape.
/// The window never takes focus, except when the user deliberately invokes Ask (NotchWindow.Ask.cs).
/// </summary>
public sealed partial class NotchWindow : Window
{
    private const int AskHotkeyId = 0x4E4F; // "NO"

    private IntPtr _hwnd;
    private HiddenWindow? _messages;            // hotkey + display / settings broadcasts
    private Native.WinEventDelegate? _foregroundHook;
    private IntPtr _foregroundHookHandle;
    private KeyboardHookService? _keys;
    private bool _hotkeyRegistered;

    // Window placement (physical pixels) and scale of the monitor it's on.
    private int _winLeft, _winTop;
    private double _scale = 1;

    // Compositor-played springs (pixel springs get a coarser rest precision so they settle promptly).
    private NotchShape _shape = null!;
    private CompSpring _width = null!, _height = null!, _pillContent = null!, _collapsedContent = null!;
    private CompSpring _page = null!; // the pager: fractional page index ("Page")
    private CompSpring _closedWidth = null!; // "CWs": the closed width the shared indicators sit against
    private NotchState _closedWidthState = NotchState.Collapsed; // the state the last ApplyTargets ran in
    private bool _lyricsResize; // the next retarget is the media player switching to / from its lyrics layout

    private NotchState _state = NotchState.Collapsed;
    private bool _hover, _mouseOver, _hoverPill, _pinned, _expandedRevealed;
    private double _morphFullHeight = Theme.ExpandedHeight;
    private bool _fullAppliedOpen; // the last ApplyTargets ran in the Expanded state

    private readonly DispatcherQueueTimer _expandTimer, _collapseTimer, _revealTimer, _regionTimer, _hoverWatch;

    /// <summary>Draws the notch's shadow, click-through, right under this window (see NotchShadowWindow for why).</summary>
    private Views.NotchShadowWindow? _shadowWindow;

    /// <summary>Back on top of other topmost windows, with the shadow window directly underneath.</summary>
    private void ReassertTopmost()
    {
        Native.ReassertTopmost(_hwnd);
        _shadowWindow?.KeepBelow(_hwnd);
    }

    public NotchWindow(MainViewModel vm)
    {
        Vm = vm;
        InitializeComponent();

        var q = DispatcherQueue.GetForCurrentThread();
        _expandTimer = OneShot(q, Motion.HoverExpandDelayMs, () => { _hover = true; UpdateState(); });
        _collapseTimer = OneShot(q, Motion.HoverCollapseDelayMs, OnCollapseTimer);
        _revealTimer = OneShot(q, 0, PlanReveal);
        _regionTimer = OneShot(q, 0, UpdateRegion);
        // WinUI misses pointer-exit when the cursor jumps out of the window, so while the pointer is
        // believed to be over the notch (only then) the real cursor position is checked a few times a second.
        _hoverWatch = q.CreateTimer();
        _hoverWatch.Interval = TimeSpan.FromMilliseconds(50);
        _hoverWatch.Tick += (_, _) => { if (!_mouseOver) _hoverWatch.Stop(); else if (!IsPointerOverNotch(margin: 4)) OnPointerLeft(); };

        SetUpWindow();
        ApplyThemeLayout();
        BuildComposition();
        Vm.Lyrics.Attach(_shape.Compositor); // the lyrics clock lives on this window's compositor
        _shadowWindow = new Views.NotchShadowWindow(_shape.Shadow, Anim.VisualOf(Root), Theme.HostWidth, Theme.HostHeight);
        BuildExpanded();
        BuildClipboard();
        BuildAsk();
        BuildFocus();
        BuildActivity();
        BuildHub();
        BuildScreenshots();
        BuildPhone();
        BuildOverlays();
        BuildPermissions();
        BuildLyrics();
        BuildClaude();
        BuildClaudePage();
        BuildBatteryIndicators();
        BuildUsageRings();
        BuildPillIcon();
        BuildNextSong();
        BuildSpotifyPanel();
        UpdateGlowColor(animate: false);
        // Any click on the notch pins it, including clicks that a button inside it handles.
        NotchRoot.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Notch_PointerPressed), handledEventsToo: true);

        Vm.PropertyChanged += OnVmChanged;
        Vm.Music.PropertyChanged += OnMusicChanged;
        Vm.PagesReconfigured += OnPagesReconfigured;
    }

    public MainViewModel Vm { get; }

    /// <summary>The notch moved between states (previous, next): sounds hook in here.</summary>
    public event Action<NotchState, NotchState>? StateChanged;
    public bool IsExpanded => _state == NotchState.Expanded;

    private static DispatcherQueueTimer OneShot(DispatcherQueue q, int ms, Action tick)
    {
        var t = q.CreateTimer();
        t.IsRepeating = false;
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.Tick += (_, _) => { t.Stop(); tick(); };
        return t;
    }

    private static void Restart(DispatcherQueueTimer t, double ms)
    {
        t.Stop();
        t.Interval = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        t.Start();
    }

    // =========================================================================================
    // Window setup: see-through popup, never activated, topmost, position, hotkey
    // =========================================================================================
    private void SetUpWindow()
    {
        _hwnd = WindowNative.GetWindowHandle(this);
        SystemBackdrop = new TransparentBackdrop();
        if (AppWindow.Presenter is OverlappedPresenter p)
        {
            p.SetBorderAndTitleBar(false, false);
            p.IsResizable = p.IsMaximizable = p.IsMinimizable = false;
            p.IsAlwaysOnTop = true;
        }
        AppWindow.IsShownInSwitchers = false;
        Native.MakeSeeThroughPopup(_hwnd);
        // Doesn't activate on click: the user's app keeps keyboard focus.
        Native.SetExStyle(_hwnd, Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST, Native.WS_EX_APPWINDOW);
        // (Not subclassing the WinUI window: that breaks its input. Messages go to a hidden window instead.)
        _messages = new HiddenWindow("DynamicNotch.Messages");
        _messages.Message += OnMessage;

        // Re-assert topmost whenever another window (e.g. a full-screen app) comes to the front.
        _foregroundHook = (_, _, _, _, _, _, _) => ReassertTopmost();
        _foregroundHookHandle = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foregroundHook, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    /// <summary>Shows the notch without activating it.</summary>
    public void ShowNotch()
    {
        Bindings.Update(); // x:Bind in a Window isn't started by a Loading event; start it here
        PositionWindow();
        ApplyTargets(immediate: true);
        AppWindow.Show(activateWindow: false);
        Native.MakeSeeThroughPopup(_hwnd); // again: showing re-applies the presenter frame
        _region = new();
        UpdateRegion();
        ReassertTopmost();
        _shadowWindow?.Show(_hwnd);
        UpdateHotkey();
        UpdatePaletteHotkey();
    }

    public void CloseNotch()
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        if (_foregroundHookHandle != IntPtr.Zero) Native.UnhookWinEvent(_foregroundHookHandle);
        _foregroundHookHandle = IntPtr.Zero;
        if (_hotkeyRegistered && _messages != null) Native.UnregisterHotKey(_messages.Handle, AskHotkeyId);
        _hotkeyRegistered = false;
        if (_paletteHotkeyRegistered && _messages != null) Native.UnregisterHotKey(_messages.Handle, PaletteHotkeyId);
        _paletteHotkeyRegistered = false;
        _messages?.Dispose();
        _messages = null;
        _shadowWindow?.Close();
        _shadowWindow = null;
        _reactor?.Dispose(); // releases the audio capture
        _reactor = null;
        Close();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) => Ui.Post(PositionWindow, DispatcherQueuePriority.Low);

    /// <summary>
    /// Top-centre of the chosen monitor (primary, or the one under the pointer), in physical pixels
    /// (DPI-correct on any monitor setup), flush with the top edge and drawn at the notch scale:
    /// the window grows by the scale and the content is scaled by a render transform, so every DIP→pixel
    /// conversion (region, hit tests, key capture) goes through <see cref="_scale"/> and stays exact.
    /// </summary>
    private void PositionWindow()
    {
        var (bounds, monitorScale) = UseMouseMonitor ? Native.GetMonitorUnderCursor() : Native.GetPrimaryMonitor();
        double scale = monitorScale * NotchScale;
        _scale = scale;
        ApplyNotchScale();
        int w = (int)Math.Round(Theme.HostWidth * scale);
        int h = (int)Math.Round(Theme.HostHeight * scale);
        _winLeft = bounds.Left + (bounds.Width - w) / 2;
        _winTop = bounds.Top; // always flush with the top edge of the screen
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _winLeft, _winTop, w, h, Native.SWP_NOACTIVATE);
        _shadowWindow?.Place(_hwnd, _winLeft, _winTop, w, h, NotchScale);
        _region = new(); // the window itself changed: set it again even if the rectangles are the same
        UpdateRegion();
    }

    private void OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch ((int)msg)
        {
            case Native.WM_DISPLAYCHANGE:
            case Native.WM_DPICHANGED:
                Ui.Post(PositionWindow, DispatcherQueuePriority.Low);
                break;
            case Native.WM_SETTINGCHANGE:
                Anim.RefreshSystemSetting();
                ProgressAmbient.Refresh();
                MotionBlur.Refresh(); // Windows' animation effects turned off: no motion blur either
                break;
            case Native.WM_HOTKEY when wParam.ToInt32() == AskHotkeyId:
                Ui.Post(OnAskHotkey);
                break;
            case Native.WM_HOTKEY when wParam.ToInt32() == PaletteHotkeyId:
                Ui.Post(OnPaletteHotkey);
                break;
        }
    }

    // =========================================================================================
    // Layout from Theme (XAML has no x:Static) and the compositor tree
    // =========================================================================================
    private void ApplyThemeLayout()
    {
        Root.Width = Theme.HostWidth;
        Root.Height = Theme.HostHeight;
        HitStrip.Height = Theme.HoverStripHeight;

        CollapsedLayer.Width = Theme.CollapsedPlayingWidth;
        CollapsedLayer.Height = Theme.CollapsedHeight;
        NotchRing.RingSize = Theme.NotchRingSize;
        NotchRing.Thickness = Theme.NotchRingThickness;
        NotchRing.Margin = Theme.CollapsedPadding;
        NotchRing.ChargeHalo = true; // the closed notch breathes a soft green halo while charging
        NotchRing.GreenWhileCharging = true;
        CollapsedTime.SetStyle(t => t.Style = (Style)Application.Current.Resources["ClockTimeText"]);
        CollapsedRight.Margin = Theme.CollapsedPadding;
        Bars.Margin = Theme.GapRightS2;
        MiniArt.Width = MiniArt.Height = Theme.MiniArtSize;
        MiniArt.CornerRadius = MiniArtImage.CornerRadius = Theme.Radius;
        MiniArt.Background = Theme.TileBrush;
        MiniArtIcon.Size = 10;
        MiniArtIcon.Foreground = Theme.SecondaryText;
        MiniArtIcon.Data = Icons.Music;

        PillLayer.Width = Theme.PillWidth;
        PillLayer.Height = Theme.PillHeight;
        PillContent.Padding = Theme.PillPadding;
        PillGapColumn.Width = Theme.GapS3;
        PillIconBox.Width = PillIconBox.Height = Theme.PillIconSize;
        PillIconBox.CornerRadius = PillLogo.CornerRadius = Theme.Radius;
        PillIconBox.Background = Theme.TileBrush;
        PillIconBox.BorderBrush = Theme.TileBorderBrush;
        PillGlyph.Size = Theme.IconMedium;
        PillGlyph.Foreground = Theme.PrimaryText;
        PillBody.Margin = Theme.GapTopS1;
        PillBadge.Margin = Theme.GapLeftS2;
        // Pills (badges) take a radius of exactly half their height.
        PillBadge.SizeChanged += (_, e) => PillBadge.CornerRadius = new CornerRadius(e.NewSize.Height / 2);

        ExpandedLayer.Width = Theme.ExpandedWidth;
        ExpandedLayer.Height = Theme.ExpandedMaxHeight;
    }

    private void BuildComposition()
    {
        _shape = new NotchShape(ShapeHost, Theme.HostWidth, Theme.HostHeight);
        var c = _shape.Compositor;
        var n = _shape.Props;
        _width = new CompSpring(n, "W", Motion.Notch, Theme.CollapsedWidth, precision: 100);
        _height = new CompSpring(n, "H", Motion.Notch, Theme.CollapsedHeight, precision: 100);
        _shape.Follow(_width, _height); // the body path (continuous corners) follows both springs
        _pillContent = new CompSpring(n, "Pill", Motion.Pop, 0);
        _collapsedContent = new CompSpring(n, "Collapsed", Motion.FadeIn, 0);
        _page = new CompSpring(n, "Page", Motion.Page, Vm.PageIndex, precision: 0.5);
        // The closed notch's width as the shared indicators see it ("CWs"): it jumps to the closed target when the notch
        // closes (flights land on the final spot) and follows the shell's width spring while the notch stays closed.
        _closedWidth = new CompSpring(n, "CWs", Motion.Notch, Theme.CollapsedWidth, precision: 100);
        n.InsertScalar("QuickFly", 0); // the indicators' quick plain flight (performance mode / animations off)
        n.InsertScalar("Plain", 0);
        n.InsertScalar("Full", (float)_morphFullHeight);
        MotionBlur.Warm(c); // the blur effects compile now, not on the first animation that blurs

        // All content is clipped to the live body shape, so nothing ever overflows the morph.
        Anim.VisualOf(ContentRoot).Clip = _shape.CreateBodyClip();

        // Collapsed layer: fades with its spring (and gives way to the lyric line); the side groups hug the body edges.
        float cpw = (float)Theme.CollapsedPlayingWidth;
        _lyricShow = new CompSpring(n, "Lyric", Motion.LyricSwap, 0);
        n.InsertScalar("Claude", 0); // the Claude Code strip instead of the usual content (NotchWindow.Claude.cs)
        Anim.VisualOf(CollapsedLayer).StartAnimation("Opacity", Anim.Expr(c, "Clamp(N.Collapsed, 0, 1) * (1 - Clamp(N.Lyric, 0, 1)) * (1 - Clamp(N.Claude, 0, 1))", ("N", n)));
        var right = Anim.Expr(c, "Vector3((N.W - CPW) / 2, 0, 0)", ("N", n));
        right.SetScalarParameter("CPW", cpw);
        Anim.VisualOf(CollapsedRight, translation: true).StartAnimation("Translation", right);
        // (The battery ring and clock follow the edges through their shared-element flights: see NotchWindow.Expanded.cs.)

        // Pill: pops in from 90% scale, anchored at the top centre.
        var pill = Anim.VisualOf(PillLayer);
        pill.CenterPoint = new Vector3((float)Theme.PillWidth / 2, 0, 0);
        pill.StartAnimation("Opacity", Anim.Expr(c, "Clamp(N.Pill, 0, 1)", ("N", n)));
        var pillScale = Anim.Expr(c, "Vector3(S + (1 - S) * N.Pill, S + (1 - S) * N.Pill, 1)", ("N", n));
        pillScale.SetScalarParameter("S", (float)Motion.PillStartScale);
        pill.StartAnimation("Scale", pillScale);
        // Motion blur (docs/BLUR-PLAN.md Phase B): a layer riding on the pill (it scales and fades with it), blurred
        // while it pops in or out, sharp once up. Only reads the pill spring.
        var pillBlur = new BlurLayer(c, "notif");
        var pillBlurHost = c.CreateContainerVisual();
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(PillLayer, pillBlurHost);
        pillBlur.Attach(pillBlurHost);
        pillBlur.SetBounds(Vector3.Zero, new Vector2((float)Theme.PillWidth, (float)Theme.PillHeight));
        PillLayer.SizeChanged += (_, e) => pillBlur.SetBounds(Vector3.Zero, new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height));
        pillBlur.Drive(BlurExpr.Appear("N.Pill"), BlurTuning.Pill, ("N", n));
        pillBlur.Follow(_pillContent);

        // Any retarget may move a reveal threshold or change how much room the shape needs.
        _width.Changed += OnMorphChanged;
        _height.Changed += OnMorphChanged;
    }


    private void OnMorphChanged()
    {
        PlanReveal();
        UpdateRegion();
    }

    /// <summary>Connects the global keyboard hook (arrow keys / Space / Esc without focus).</summary>
    public void AttachKeyboard(KeyboardHookService keys)
    {
        _keys = keys;
        keys.KeyPressed += OnHookKey;
        keys.DigitPressed += GoToPageNumber;
        keys.PromptKeyPressed += OnPromptKey;
        keys.OutsideClick += () =>
        {
            if (!_pinned || Vm.Ask.IsBusy || _selecting || DevHoldOpen) return; // keep an in-flight answer on screen
            Unpin();
            ScheduleCollapseCheck();
        };
        UpdateKeyCapture();
    }

    // =========================================================================================
    // State machine (same rules as the WPF app)
    // =========================================================================================
    private NotchState DesiredState()
    {
        if (_hint) return NotchState.Pill;
        if (_hover || _pinned || _dragIn || _dragToPhone || _pickingFiles || _outgoingDrag) return NotchState.Expanded;
        if (Vm.Activity.HasActivity) return NotchState.Activity;
        if (Vm.HasPill) return NotchState.Pill;
        return NotchState.Collapsed;
    }

    private void UpdateState()
    {
        var next = DesiredState();
        if (next == _state) { ApplyTargets(); return; }

        var prev = _state;
        _state = next;
        StateChanged?.Invoke(prev, next);
        if (next != NotchState.Collapsed) ClearClosedPointer();
        if (next != NotchState.Expanded) ClearHeaderHover();

        // Pills wait while the notch is open or an activity pill is up; they resume (with a fresh timer) after.
        Vm.HoldPill(next is NotchState.Expanded or NotchState.Activity || _hint);
        if (next == NotchState.Expanded && Vm.IsShelfPage) Vm.Shelf.RefreshExistence();
        if (next == NotchState.Expanded) _frame.Stagger.Prime(); // the album art shows from the first frame of its flight
        if (next == NotchState.Expanded && IsNextSongActivity) Ui.Post(() => { if (IsNextSongActivity) Vm.Activity.Dismiss(); }); // the open player shows the song itself
        // An activity pill that ended under the pointer: carry on as a normal hover (open after the usual delay).
        if (prev == NotchState.Activity && next != NotchState.Expanded && _mouseOver) { _hoverActivity = false; if (!ClickToOpen) Restart(_expandTimer, HoverDelayMs); }
        if (prev == NotchState.Expanded && next != NotchState.Expanded)
        {
            Unpin();
            Vm.SpotifyLibrary.Close(); // the notch opens at its usual height next time
            _frame.Shelf.ClosePreview();
            _frame.Preview.SetShown(false);
            _frame.Popup.CloseAll();
            ResetOverlayOnCollapse();
            if (!_selecting)
            {
                Vm.Ask.CancelIfBusy();     // collapsing with a request in flight cancels it
                ReleaseFocus(restore: true); // and hands focus back to where the user was
            }
        }
        ApplyTargets();
    }

    /// <summary>Expanded size for the current page: Ask sizes itself to its state and content.</summary>
    private (double Width, double Height) ExpandedTarget() => _permShowing ? _frame.Permission.DesiredNotchSize
        : Vm.IsAskPage ? _frame.Ask.DesiredNotchSize
        : Vm.IsPaletteOpen ? _frame.Palette.DesiredNotchSize
        : (Theme.ExpandedWidth, Vm.IsMusicPage && !_frame.Popup.IsOpen
            ? (_frame.Music.IsLyricsLayout ? Theme.LyricsExpandedHeight : Theme.MusicExpandedHeight + (Vm.SpotifyLibrary.IsOpen ? Theme.SpotifyPanelHeight : 0))
            : ClaudePageTall ? ClaudePageHeight
            : Vm.IsShelfPage && !_frame.Popup.IsOpen ? Theme.ExpandedHeight + Views.ClipLayout.PageExtraHeight(Vm.Shelf.IsOpen) // taller for the Shelf strip
            : Theme.ExpandedHeight);

    private void ApplyTargets(bool immediate = false)
    {
        bool minimal = Vm.MinimalNotch;
        bool playing = Vm.Music.IsPlaying;
        bool timer = CompactTimerShown; // the focus timer takes the collapsed right side over the music bits
        UpdateClaudeLayout(); // before the lyric line: the Claude strip takes the closed notch over it
        double? lyricWidth = ApplyCollapsedLyric();

        var expanded = ExpandedTarget();
        // "Full" is the height the closed → open morph measures its progress against (the header clock / ring
        // flights and the glow ride it). Once the notch is open, a resize between pages (music ⇄ taller pages,
        // Ask / palette content) is not part of that morph: growing must not raise "Full" ahead of the height,
        // or the progress dips below 1 and the clock slides toward its collapsed spot mid-transition.
        _morphFullHeight = _state == NotchState.Expanded && _fullAppliedOpen
            ? Math.Min(expanded.Height, _morphFullHeight)
            : expanded.Height;
        _fullAppliedOpen = _state == NotchState.Expanded;
        _shape.Props.InsertScalar("Full", (float)_morphFullHeight);

        double w, h, heightDelay = 0;
        SpringPreset preset = Motion.Notch;
        switch (_state)
        {
            case NotchState.Expanded:
                (w, h) = expanded;
                if (_permShowing && _expandedRevealed) preset = Motion.AskResize;
                else if (Vm.IsPaletteOpen && _expandedRevealed) preset = Motion.PaletteResize;
                else if (Vm.IsAskPage && _expandedRevealed) preset = Motion.AskResize;
                else if (_spotifyResize && _expandedRevealed) preset = _frame.Music.SpringyResize ? Motion.SpotifyQueueResize : Motion.SpotifyPanelResize; // one glide down / up (springier for the queue)
                else if (_lyricsResize && _expandedRevealed && Math.Abs(h - _height.Target) > 0.5)
                {
                    // The media player's lyrics layout: the notch grows with the blocks' downward move (lead) and, when
                    // lyrics close, shrinks only once they've moved back up (follow), so nothing is cut off at the edge.
                    bool grow = h > _height.Target;
                    preset = grow ? Motion.LyricsLead : Motion.LyricsFollow;
                    if (!grow) heightDelay = Motion.LyricsAxisDelay * Motion.FeelTime / Math.Max(0.5, Motion.Speed);
                }
                break;
            case NotchState.Pill:
                w = Theme.PillWidth; h = Theme.PillHeight; preset = Motion.Pop; // pop with a little overshoot
                break;
            case NotchState.Activity:
                w = ActivityWidth(); h = ActivityHeight(); preset = Motion.ActivityMorph;
                break;
            default:
                w = minimal ? Theme.MinimalWidth : playing || timer ? Theme.CollapsedPlayingWidth : Theme.CollapsedWidth;
                h = minimal ? Theme.MinimalHeight : Theme.CollapsedHeight;
                if (ClaudeStripShown && !minimal) w = ClaudeMotion.StripWidth; // the Claude Code progress strip
                else if (lyricWidth is { } lw) w = lw; // the line being sung: the notch fits it
                else w += 2 * (ClosedUsageExtra + ClosedHoverExtra + ClaudeCompactExtra); // the battery + usage indicators (and a widened one): widen both sides (the clock stays centred)
                // Click to open: hovering swells the closed notch a touch, so it reads as clickable.
                if (ClickToOpen && _mouseOver) { w += Theme.ClickHoverGrowWidth; h += Theme.ClickHoverGrowHeight; }
                break;
        }

        // The header's shared elements (battery, usage indicators) ride the shell's own progress, like the clock. In
        // performance mode or with Windows animations off they take a quick plain move instead ("QuickFly", ~150 ms).
        UpdateQuickFly(_state == NotchState.Expanded ? 1 : 0, immediate);

        if (immediate) { _width.Snap(w); _height.Snap(h); }
        else if (preset == Motion.Notch && (h != _height.Target || w != _width.Target))
        {
            // One continuous expansion: both axes on the same spring, so width, height and position move as one shape
            // (a lead / follow pair here read as two separate jumps). Closing is the same, a little quicker. Performance
            // mode: critically damped, no overshoot.
            var morph = Motion.NotchResize(grow: h > _height.Target + 0.5);
            _width.SetTarget(w, morph);
            _height.SetTarget(h, morph);
            preset = morph;
        }
        else { _width.SetTarget(w, preset); _height.SetTarget(h, preset, heightDelay); }

        // "CWs" (see BuildComposition): fixed while the notch is open; snaps to the closed target when the notch closes,
        // so the indicators land on their final spot and don't drift while the shell's width settles; while the notch stays
        // closed it resizes on the very same spring as the shell, so the indicators keep hugging its edge.
        if (_state == NotchState.Collapsed)
        {
            if (immediate || _closedWidthState != NotchState.Collapsed) _closedWidth.Snap(w);
            else _closedWidth.SetTarget(w, preset);
        }
        _closedWidthState = _state;

        // Content leaving the stage fades out right away (faster than it arrives); incoming content
        // waits for the container (see PlanReveal).
        if (_state != NotchState.Expanded && _expandedRevealed)
        {
            _expandedRevealed = false;
            _frame.Stagger.Hide();
        }
        _frame.SetOverlaysOpen(_state == NotchState.Expanded);
        if (_state != NotchState.Pill) _pillContent.SetTarget(0, Motion.FadeOut);
        if (_state != NotchState.Activity) _activityContent.SetTarget(0, Motion.FadeOut);
        // Toward the expanded notch the collapsed bits fade a little slower; toward a pill they get out of the way quickly.
        if (_state != NotchState.Collapsed || minimal)
            _collapsedContent.SetTarget(0, _state == NotchState.Expanded ? Motion.FadeIn : Motion.FadeOut);
        CollapsedMusic.Visibility = playing && !timer ? Visibility.Visible : Visibility.Collapsed;

        ExpandedLayer.IsHitTestVisible = _state == NotchState.Expanded;
        PillLayer.IsHitTestVisible = _state == NotchState.Pill && !_hint;
        ActivityLayer.IsHitTestVisible = _state == NotchState.Activity;
        UpdateCompactActivity();
        _frame.SetSurfaces(_state == NotchState.Expanded && Vm.IsAskPage, _state == NotchState.Expanded && Vm.IsPaletteOpen, _state == NotchState.Expanded && _permShowing);
        TrackPermissionVisible();

        Bars.IsPlaying = _state == NotchState.Collapsed && playing && !minimal && !timer && lyricWidth == null;
        _theme?.SetAlbumColor(_albumColor, _state == NotchState.Expanded && Vm.IsMusicPage, Vm.Music.IsPlaying);
        TrackOpenSettle(immediate);
        Vm.Music.IsVisible = OpenAndSettled && Vm.IsMusicPage;
        Vm.Usage.IsVisible = OpenAndSettled && Vm.CurrentPage == PageId.Usage;
        UpdatePhoneVisible();
        UpdateCompactTimer();
        _frame.Shelf.SetDropActive(_dragIn);
        UpdateMatchedFlags();
        UpdateGlowLevel();
        UpdateUsageDemand();

        UpdateHitArea();
        UpdateKeyCapture();
        PlanReveal();
        UpdateRegion();
    }

    // ---- Content reveal: at the same morph thresholds as the WPF app, timed from the spring model ----
    private static double Progress(double v, double from, double to) => to == from ? 1 : (v - from) / (to - from);

    /// <summary>0 = collapsed height, 1 = fully expanded for the current page.</summary>
    private double MorphProgress(double h) => Math.Clamp(Progress(h, Theme.CollapsedHeight, _morphFullHeight), 0, 1);

    /// <summary>
    /// Starts incoming content once the container is far enough through its morph. Instead of checking
    /// every frame, it asks the height spring when the threshold will be crossed and sets one timer.
    /// </summary>
    private void PlanReveal()
    {
        _revealTimer.Stop();
        Func<double, bool>? ready = null;
        Action? reveal = null;
        switch (_state)
        {
            case NotchState.Expanded when !_expandedRevealed:
                ready = h => MorphProgress(h) >= Motion.ExpandedRevealThreshold;
                reveal = () => { _expandedRevealed = true; _frame.Stagger.Show(); LogMusicCentres(); };
                break;
            case NotchState.Pill when _pillContent.Target < 1:
                ready = h => Progress(h, Theme.CollapsedHeight, Theme.PillHeight) >= Motion.ContentRevealThreshold;
                reveal = () => _pillContent.SetTarget(1, Motion.Pop);
                break;
            case NotchState.Activity when _activityContent.Target < 1:
                double ah = ActivityHeight();
                ready = h => Progress(h, Theme.CollapsedHeight, ah) >= Motion.ContentRevealThreshold;
                reveal = () =>
                {
                    _activityContent.SetTarget(1, Motion.Pop);
                    if (IsNextSongActivity) _nextSongView.Enter();
                    else if (IsSignInCodeActivity) _signInCodeView.Enter();
                    else if (IsConnectRequestActivity) _connectPromptView.Enter();
                    else if (IsPhoneMessageActivity) _phoneMessageView.Enter();
                    else _activityView.Enter();
                };
                break;
            case NotchState.Collapsed when !Vm.MinimalNotch && _collapsedContent.Target < 1:
                ready = h => MorphProgress(h) < 0.3 && h > Theme.CollapsedHeight * 0.6;
                reveal = () => _collapsedContent.SetTarget(1, Motion.FadeIn);
                break;
        }
        if (ready == null) return;
        double now = SpringModel.Now;
        double? at = _height.Model.TimeWhen(ready, now);
        if (at is not { } t) return;
        if (t <= now + 0.004) reveal!();
        else Restart(_revealTimer, (t - now) * 1000);
    }

    // ---- Hit testing and the click-through region ---------------------------------------------------
    private (double W, double H) TargetBody() => (_width.Target, _height.Target);

    /// <summary>Hover targets follow the state's target size (one layout change per state change, never per frame).</summary>
    private void UpdateHitArea()
    {
        var (w, h) = TargetBody();
        double s = Math.Min(Theme.CornerRadius, h / 2); // shoulders
        HitBody.Width = w + 2 * s;
        HitBody.Height = h;
        HitStrip.Width = (Vm.MinimalNotch ? Theme.MinimalWidth : Theme.CollapsedWidth) + Theme.HoverStripExtra;
    }

    /// <summary>
    /// The window region is the only part of the window that is drawn and takes the mouse; everything
    /// else is click-through. It covers the hover targets plus the largest the animated shape will get
    /// before it settles (springs overshoot), and shrinks again when the morph is done.
    /// </summary>
    /// <remarks>One change of state asks for it several times (each spring, then the layout): it runs once, right after them.</remarks>
    private void UpdateRegion()
    {
        if (_regionQueued || _hwnd == IntPtr.Zero) return;
        _regionQueued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, () => { _regionQueued = false; ApplyRegion(); });
    }

    private bool _regionQueued;
    private List<Native.RECT> _region = new();

    private void ApplyRegion()
    {
        if (_hwnd == IntPtr.Zero) return;
        _regionTimer.Stop();
        double now = SpringModel.Now;
        var (tw, th) = TargetBody();
        double maxW = Math.Max(tw, _width.Model.MaxFrom(now));
        double maxH = Math.Max(th, _height.Model.MaxFrom(now));

        var rects = new List<Native.RECT>();
        // Body + shoulders at the largest size still to come. (The shadow is drawn by the click-through shadow
        // window, so no room is kept for it here: the region is also where this window takes the mouse.)
        double s = Math.Min(Theme.CornerRadius, maxH / 2);
        rects.Add(Centered(maxW + 2 * s, maxH));
        // Hover strip along the top edge.
        rects.Add(Centered(HitStrip.Width, Theme.HoverStripHeight));
        if (!rects.SequenceEqual(_region)) Native.SetRegion(_hwnd, rects); // each set makes Windows redraw what's around it
        _region = rects;

        double settle = Math.Max(_width.Model.SettleDuration() - _width.Model.Elapsed,
                                 _height.Model.SettleDuration() - _height.Model.Elapsed);
        if (settle > 0) Restart(_regionTimer, settle * 1000 + 30);
    }

    private Native.RECT Centered(double widthDip, double heightDip)
    {
        int w = (int)Math.Ceiling(widthDip * _scale), h = (int)Math.Ceiling(heightDip * _scale);
        int hostW = (int)Math.Round(Theme.HostWidth * _scale);
        int l = (hostW - w) / 2;
        return new Native.RECT(Math.Max(0, l), 0, Math.Min(hostW, l + w), h);
    }

    /// <summary>Hit-tests the real cursor position against the notch's target body.</summary>
    private bool IsPointerOverNotch(double margin = 2)
    {
        if (!Native.GetCursorPos(out var pt)) return false;
        double x = (pt.X - _winLeft) / _scale, y = (pt.Y - _winTop) / _scale;
        var (w, h) = TargetBody();
        double r = Theme.CornerRadius;
        double left = (Theme.HostWidth - w) / 2 - r, right = (Theme.HostWidth + w) / 2 + r;
        return x >= left - margin && x <= right + margin && y >= 0 && y <= Math.Max(h, Theme.HoverStripHeight) + margin;
    }

    // =========================================================================================
    // View-model reactions
    // =========================================================================================
    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.PageIndex):
                _page.SetTarget(Vm.PageIndex, Views.PageMotion.PagerSpring);
                _frame.SelectPage(Vm.PageIndex); // the navigators' jelly pill follows
                if (Vm.IsShelfPage) Vm.Shelf.RefreshExistence();
                else _frame.Shelf.ClosePreview();
                if (!Vm.IsAskPage) _frame.Preview.SetShown(false);
                if (!Vm.IsMusicPage) Vm.SpotifyLibrary.Close();
                if (!Vm.IsAskPage && !Vm.IsPaletteOpen && _hasFocus) ReleaseFocus(restore: true); // no text boxes on the other pages
                Vm.Music.IsVisible = OpenAndSettled && Vm.IsMusicPage;
                _frame.Popup.CloseAll(); // the pop-up belongs to the header of the page you were on
                if (Vm.Overlay != NotchOverlay.None) SetOverlay(NotchOverlay.None);
                if (_state == NotchState.Expanded) _frame.OnPageShown(Vm.CurrentPage);
                // The palette as a page: a fresh box when you arrive, its glow fading when you leave.
                if (Vm.CurrentPage == PageId.Palette) _frame.Palette.Reset(focus: false);
                else if (Vm.Overlay != NotchOverlay.Palette) { _frame.Palette.Hidden(); Vm.Palette.Closed(); }
                if (Vm.CurrentPage == PageId.Screenshots) _frame.Screenshots.OnShown();
                ApplyTargets(); // the notch height differs per page
                break;
            case nameof(MainViewModel.CurrentPill):
                if (!_hint) ShowPill(Vm.CurrentPill);
                UpdateState();
                break;
            case nameof(MainViewModel.MinimalNotch):
                ApplyUsageRings(animate: true); // the closed notch's usage rings hide in minimal mode (re-applies the targets)
                break;
        }
    }

    private async void OnMusicChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not ("" or null or nameof(MusicViewModel.Artwork) or nameof(MusicViewModel.IsPlaying))) return;
        UpdateGlowColor(animate: true);
        ApplyTargets(); // collapsed width, glow level, shared-element flags
        var art = Vm.Music.Artwork;
        var source = await ImageLoader.ToSourceAsync(art);
        if (ReferenceEquals(art, Vm.Music.Artwork)) MiniArtBrush.ImageSource = source;
    }

    private void OnPagesReconfigured(double from, bool currentRemoved)
    {
        _frame.SetPages();
        ApplyDropTarget();
        _page.Snap(from); // same visual spot in the new layout; PageIndex then springs on from here
        UpdateHotkey();
        ApplyTargets();
    }

    private async void ShowPill(PillRequest? p)
    {
        if (p == null) return;
        bool isApp = p.Source == PillSource.App;
        PillGlyph.Data = p.Logo != null ? null : p.Glyph ?? Icons.Bell;
        PillLogo.Visibility = p.Logo != null ? Visibility.Visible : Visibility.Collapsed;
        PillLogoBrush.ImageSource = null;

        PillApp.Text = isApp ? p.AppName ?? "" : "";
        PillApp.Visibility = isApp && !string.IsNullOrEmpty(p.AppName) ? Visibility.Visible : Visibility.Collapsed;
        PillTitle.Text = p.Title;
        PillBody.Text = p.Subtitle;
        PillBody.Visibility = string.IsNullOrEmpty(p.Subtitle) ? Visibility.Collapsed : Visibility.Visible;

        PillBadge.Visibility = string.IsNullOrEmpty(p.Badge) ? Visibility.Collapsed : Visibility.Visible;
        PillBadgeText.Text = p.Badge == "off" ? "Off" : p.Badge ?? "";
        PillBadgeText.Foreground = p.Badge == "off" ? Theme.SecondaryText : Theme.PrimaryText;
        ApplyPillIcon(p);

        // Re-trigger the pop even if a pill is already showing.
        if (_state == NotchState.Pill)
        {
            _pillContent.Snap(0.6);
            _height.Impulse(-90);
        }

        if (p.Logo != null)
        {
            var source = await ImageLoader.ToSourceAsync(p.Logo);
            if (ReferenceEquals(p, Vm.CurrentPill)) PillLogoBrush.ImageSource = source;
        }
    }

    // =========================================================================================
    // Hover / pin / keyboard
    // =========================================================================================
    private void Notch_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _mouseOver = true;
        _hoverWatch.Start();
        _collapseTimer.Stop();
        UpdateKeyCapture();
        if (_state == NotchState.Pill)
        {
            _hoverPill = true;
            Vm.HoldPill(true);
            return;
        }
        if (OnActivityPointerEntered()) return; // hovering an activity pill holds it instead of opening the notch
        if (ClickToOpen) { if (_state == NotchState.Collapsed) ApplyTargets(); return; } // click to open: just the hover lift
        if (!_hover) Restart(_expandTimer, HoverDelayMs);
    }

    private void Notch_PointerExited(object sender, PointerRoutedEventArgs e) => OnPointerLeft();

    /// <summary>After a missed exit XAML won't raise "entered" again, so movement over the notch counts as entering.</summary>
    private void Notch_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_mouseOver) Notch_PointerEntered(sender, e);
        UpdateClosedHover(e); // the closed notch's indicators widen on hover (they aren't hit-testable themselves)
    }

    private void OnPointerLeft()
    {
        if (!_mouseOver) return;
        _hoverWatch.Stop();
        ClearClosedPointer();
        _mouseOver = false;
        _expandTimer.Stop();
        UpdateKeyCapture();
        if (_hoverPill)
        {
            _hoverPill = false;
            Vm.HoldPill(false);
        }
        OnActivityPointerLeft();
        if (ClickToOpen && _state == NotchState.Collapsed) ApplyTargets(); // drop the hover lift
        ScheduleCollapseCheck();
    }

    private void Pill_PointerEntered(object sender, PointerRoutedEventArgs e) => Vm.HoldPill(true);
    private void Pill_PointerExited(object sender, PointerRoutedEventArgs e) { if (_state == NotchState.Pill) Vm.HoldPill(false); }

    private void Pill_Tapped(object sender, TappedRoutedEventArgs e)
    {
        Vm.DismissPillCommand.Execute(null);
        e.Handled = true;
    }

    private void ScheduleCollapseCheck() => Restart(_collapseTimer, CollapseDelayMs);

    private void OnCollapseTimer()
    {
        if (_pinned || _dragIn || _dragToPhone || _pickingFiles || _outgoingDrag || _selecting) return;
        // Typing into Ask, or waiting on an answer: stay open even if the mouse wandered off.
        if (_hasFocus || Vm.Ask.IsBusy) return;
        // A permission prompt waits for an answer: the notch stays open on it (Esc closes it and leaves it waiting).
        if (_permShowing && _state == NotchState.Expanded) return;
        if (IsPointerOverNotch()) { ScheduleCollapseCheck(); return; } // still there
        _hover = false;
        UpdateState();
    }

    private void Notch_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_state is NotchState.Pill or NotchState.Activity) return; // pills handle their own click (dismiss)
        if (ClosedPressStart(e)) return; // a press on a closed indicator is its own click (battery settings, Claude Usage)
        ClaudeClosedPress(); // the closed Claude strip opens on the Claude page
        if (ClickToOpen && _state != NotchState.Expanded)
        {
            // Click to open: the click opens it exactly as a hover would (not pinned), so moving away, clicking
            // outside or Esc close it as usual. Later clicks inside the open notch pin it, as they always have.
            _expandTimer.Stop();
            _collapseTimer.Stop();
            _hover = true;
            UpdateState();
            return;
        }
        if (!_pinned) Pin();
    }

    /// <summary>Dev: `--open [page]` pins the notch open on start (for screenshots without driving the mouse).</summary>
    public void PinOpen(int page)
    {
        DevHoldOpen = true; // outside clicks don't unpin a dev-opened notch (measurements aren't interrupted)
        Vm.PageIndex = page;
        Pin();
    }

    /// <summary>Keeps the notch open (until Esc or a click elsewhere) without taking focus.</summary>
    private void Pin()
    {
        _pinned = true;
        _hover = true;
        UpdatePinnedRect();
        UpdateState();
    }

    private void Unpin()
    {
        if (!_pinned) return;
        _pinned = false;
        _keys?.SetPinned(false, 0, 0, 0, 0);
        UpdateKeyCapture();
        ScheduleCollapseCheck();
    }

    /// <summary>Tells the hook which keys to take. Everything else always passes through untouched.</summary>
    private void UpdateKeyCapture()
    {
        if (_keys == null) return;
        bool open = _state == NotchState.Expanded;
        // While the user types in the notch, the hook stays completely out of the way.
        _keys.TypingActive = _hasFocus;
        _keys.ArrowsActive = !_hasFocus && (open || _mouseOver);
        // 1..N only while you're on the open notch (never while typing, and never swallowed for other apps otherwise).
        _keys.DigitsActive = !_hasFocus && open && _mouseOver;
        _keys.PlayPauseActive = !_hasFocus && _mouseOver && open && Vm.IsMusicPage && Vm.Music.HasMedia;
        _keys.EscapeActive = !_hasFocus && (_pinned || open && _permShowing);
        UpdatePromptKeys();
    }

    /// <summary>Number keys 1..N jump to that page (from the hook while the open notch is hovered, or while it has focus).</summary>
    private void GoToPageNumber(int number)
    {
        if (_state != NotchState.Expanded || number < 1 || number > Vm.PageCount) return;
        Vm.PageIndex = number - 1;
    }

    private void OnHookKey(NotchKey key)
    {
        switch (key)
        {
            case NotchKey.Left:
                if (_state != NotchState.Expanded) { _hover = true; UpdateState(); }
                Vm.PageIndex -= 1;
                break;
            case NotchKey.Right:
                if (_state != NotchState.Expanded) { _hover = true; UpdateState(); }
                Vm.PageIndex += 1;
                break;
            case NotchKey.PlayPause:
                if (Vm.Music.PlayPauseCommand.CanExecute(null)) Vm.Music.PlayPauseCommand.Execute(null);
                break;
            case NotchKey.Escape:
                if (!EscapeClosesPopover() && !EscapeClosesSpotify()) CollapseAsk();
                break;
        }
    }

    // =========================================================================================
    // Ask hotkey (Ctrl+Shift+Space): registered only while the Ask page is on
    // =========================================================================================
    /// <summary>Ctrl+Shift+Space exists only while the Ask page is switched on.</summary>
    private void UpdateHotkey()
    {
        if (_messages == null) return;
        bool want = true; // Ask is always available (its header icon can be hidden, the hotkey stays)
        if (want && !_hotkeyRegistered)
        {
            _hotkeyRegistered = Native.RegisterHotKey(_messages.Handle, AskHotkeyId, AppConfig.AskHotkeyModifiers, AppConfig.AskHotkeyVirtualKey);
            if (!_hotkeyRegistered) System.Diagnostics.Debug.WriteLine($"{AppConfig.AskHotkeyLabel} is already used by another app.");
        }
        else if (!want && _hotkeyRegistered)
        {
            Native.UnregisterHotKey(_messages.Handle, AskHotkeyId);
            _hotkeyRegistered = false;
        }
    }
    // (The hotkey itself, focus ownership and Select area: NotchWindow.Ask.cs.)
}

/// <summary>
/// A fully transparent system backdrop: with the DWM frame extended over the whole window
/// (Native.MakeSeeThroughPopup), the WinUI content is composited over the desktop with per-pixel alpha.
/// </summary>
internal sealed class TransparentBackdrop : Microsoft.UI.Xaml.Media.SystemBackdrop
{
    private static Windows.UI.Composition.Compositor? _systemCompositor;
    private static IntPtr _dispatcherQueueController;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(target, xamlRoot);
        EnsureSystemDispatcherQueue();
        _systemCompositor ??= new Windows.UI.Composition.Compositor();
        target.SystemBackdrop = _systemCompositor.CreateColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        target.SystemBackdrop = null;
    }

    /// <summary>The backdrop brush comes from the system compositor, which needs a Windows.System dispatcher queue.</summary>
    private static void EnsureSystemDispatcherQueue()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() != null) return;
        var options = new DispatcherQueueOptions { dwSize = System.Runtime.InteropServices.Marshal.SizeOf<DispatcherQueueOptions>(), threadType = 2, apartmentType = 2 };
        CreateDispatcherQueueController(options, out _dispatcherQueueController);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct DispatcherQueueOptions { public int dwSize, threadType, apartmentType; }

    [System.Runtime.InteropServices.DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr controller);
}
