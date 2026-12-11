using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.Views;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace DynamicNotch;

/// <summary>
/// Stage 2 of the notch window: the open notch (header, pages, footer, glow) and the shared-element
/// flights between the collapsed notch and the open one (battery ring, clock, album art). The flights
/// are compositor expressions over the morph progress, the page spring and each pair's measured layout
/// rectangles, so the elements glide with the shape at the display's refresh rate.
/// </summary>
public sealed partial class NotchWindow
{
    private ExpandedFrame _frame = null!;
    private readonly List<Matched> _matched = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _centresTimer;

    /// <summary>A collapsed element and its expanded twin that fly between each other as the notch morphs.</summary>
    private sealed class Matched
    {
        public required FrameworkElement Collapsed, Expanded;
        /// <summary>Layout rectangles (window DIPs) and flags the expressions read: ax/ay/aw/ah, bx/by/bw/bh,
        /// Active (state allows it), Near (page index, -1 none), Want (1 = only near that page, 0 = except near it).</summary>
        public required CompositionPropertySet M;
        public Func<bool> Allowed = () => true;
        public Func<int> PageIndex = () => -1;
        /// <summary>When the collapsed twin isn't on the closed notch: another closed element to fly out of instead (the
        /// weekly usage pill comes out of the 5-hour one), or null. The open element then fades in early in the move
        /// rather than handing over.</summary>
        public Func<FrameworkElement?>? Borrow;
        /// <summary>Where the flight starts now: <see cref="Collapsed"/>, or the borrowed element.</summary>
        public FrameworkElement? Source;
        /// <summary>The last measured layout rectangles (to skip unchanged re-measures).</summary>
        public Rect A = Rect.Empty, B = Rect.Empty;
        public bool Ok;

        /// <summary>Dev: one line of this pair's state.</summary>
        public string Describe() => $"{Collapsed.Name}{Collapsed.GetType().Name}: A={A} B={B} ok={Ok} allowed={Allowed()} collVis={Collapsed.Visibility} expVis={Expanded.Visibility}";
    }

    /// <summary>Dev: the navigator's icon state without a hover.</summary>
    public void ShowNavigatorIcons() => _frame.Navigator.ShowIcons();

    private void BuildExpanded()
    {
        _frame = new ExpandedFrame(Vm, _shape.Props) { HorizontalAlignment = HorizontalAlignment.Center };
        ExpandedLayer.Children.Add(_frame);
        _frame.BindBlur(_page); // blur: the pager blur reads the page spring (never drives it)

        // The header ring/time only exist on pages 1-2 (the Ask page gets its own header in stage 4).
        AddMatched(NotchRing, _frame.HeaderRing, edge: +1, parentShifted: false, want: 0,
            page: () => -1, allowed: () => Vm.Overlay == ViewModels.NotchOverlay.None && !ClaudeHoldsClosed);
        // The clock is ONE element shared by both states (NotchWindow.Clock.cs), not a pair.
        BuildSharedClock();
        HookMatchedRemeasure();
        // The album art doesn't fly: it sits at its final spot and has its own entrance (MusicPage.RegisterEntrance); the
        // closed notch's mini art just fades out quickly as the notch opens (BuildSharedClock binds it).
        UpdateMatchedFlags();
    }

    /// <param name="edge">+1 = the collapsed element hugs the left body edge, -1 = right edge, 0 = centred.</param>
    /// <param name="parentShifted">True when the collapsed element's parent already carries the right-edge shift.</param>
    /// <param name="want">1 = the pair flies only near <paramref name="page"/>; 0 = it flies except near it.</param>
    /// <param name="pageScrolled">True when the expanded element sits in the pager (moves with the page spring).</param>
    /// <remarks>
    /// The motion is the clock's (NotchWindow.Clock.cs): the pair rides the shell's own open / close progress (the
    /// height's), on a straight path, scaling from one size to the other, so the battery, the usage indicators and the
    /// clock move as one. Interrupting retargets the shell's spring, so they turn around from wherever they are. The two
    /// cross-fade within the first moment of the move (a true shared element): the open element carries the whole flight
    /// drawn smaller (never enlarged, so its text stays sharp) and lands at scale 1. In performance mode or with Windows
    /// animations off ("Plain") they make a quick plain move instead ("QuickFly", <see cref="Motion.QuickFlyMs"/>).
    /// </remarks>
    private Matched AddMatched(FrameworkElement collapsed, FrameworkElement expanded, int edge, bool parentShifted, int want,
                            Func<int> page, Func<bool> allowed, bool pageScrolled = false, Func<FrameworkElement?>? borrow = null)
    {
        var c = _shape.Compositor;
        var m = c.CreatePropertySet();
        m.InsertScalar("bor", 0); // 1 while flying out of a borrowed closed element (see Matched.Borrow)
        foreach (var k in new[] { "ax", "ay", "bx", "by" }) m.InsertScalar(k, 0);
        foreach (var k in new[] { "aw", "ah", "bw", "bh" }) m.InsertScalar(k, 1);
        m.InsertScalar("ok", 0); // 1 once both ends have been measured: until then the pair never flies (nor shows its twin)
        m.InsertScalar("Active", 0);
        m.InsertScalar("Near", -1);
        m.InsertScalar("Want", want);
        var pair = new Matched { Collapsed = collapsed, Expanded = expanded, M = m, Allowed = allowed, PageIndex = page, Borrow = borrow };
        _matched.Add(pair);

        // Intermediate values, each a chained expression on the pair's own property set (one long
        // inline expression is more than the compositor accepts).
        string CH = Anim.F(Theme.CollapsedHeight), CPW = Anim.F(Theme.CollapsedPlayingWidth);
        foreach (var k in new[] { "p", "fly", "es", "onPage", "act", "t", "acx", "acf", "acy", "bcx", "bcy", "ch", "ccx", "ccy", "co", "eo" }) m.InsertScalar(k, 0);
        // The clock's own progress (NotchWindow.Clock.cs): the shell height's, so they arrive together on the same curve.
        Chain(m, "p", $"Clamp((N.H - {CH}) / Max(1, N.Full - {CH}), 0, 1)");
        // Windows animations off ("Plain": the shell snaps): a quick ~150 ms move instead.
        Chain(m, "fly", "N.Plain * Clamp(N.QuickFly, 0, 1) + (1 - N.Plain) * M.p");
        Chain(m, "es", $"({CPW} - N.W) / 2");
        Chain(m, "onPage", "M.Near >= 0 ? (Abs(N.Page - M.Near) < 0.5 ? 1 : 0) : 0");
        Chain(m, "act", "M.ok * M.Active * (M.Want * M.onPage + (1 - M.Want) * (1 - M.onPage))");
        Chain(m, "t", "M.act * M.fly + (1 - M.act)"); // inactive: the expanded element rests in place
        // Inactive (a pill / activity has the notch): the closed element hugs the live body edge.
        Chain(m, "acx", $"M.ax + M.aw / 2 + {edge} * M.es");
        // Active: the closed spot is taken from "CWs", the closed notch's width that jumps to the closed target when the
        // notch closes and follows the shell's width spring while it stays closed. So a flight always starts / lands on
        // the final resting spot, and nothing drifts afterwards while the shell's width settles its last pixels.
        Chain(m, "acf", $"M.ax + M.aw / 2 + {edge} * ({CPW} - N.CWs) / 2");
        Chain(m, "acy", "M.ay + M.ah / 2");
        Chain(m, "bcx", pageScrolled ? "M.bx + M.bw / 2 - N.Page * N.Slot" : "M.bx + M.bw / 2");
        Chain(m, "bcy", "M.by + M.bh / 2");
        Chain(m, "ch", "M.ah + (M.bh - M.ah) * M.t");
        Chain(m, "ccx", "M.acf + (M.bcx - M.acf) * M.t");
        Chain(m, "ccy", "M.acy + (M.bcy - M.acy) * M.t");
        string parent = parentShifted ? " + M.es" : ""; // undo the right group's own shift (-es)

        // Who shows. At rest the real element of that end shows (pixel-identical, sharp). The moment the move starts
        // (t ≥ Handover) the open twin takes over IN THE SAME FRAME, at the same spot and size, and carries the whole
        // flight; it gives back the same way at the end. No cross-fade (no double image) and no gap. One exception: at the
        // very end of a close the closed layer may still be fading back in (N.Collapsed < 1); the twin then covers the
        // difference, at the same spot, so the indicator never dims or blinks. Windows animations off ("Plain"): a quick
        // ~150 ms move with a cross-fade (the shell snaps, so there is nothing to ride).
        string H = Anim.F(Motion.MatchedHandover);
        Chain(m, "co", $"M.act * (N.Plain * (1 - M.fly) + (1 - N.Plain) * (M.t < {H} ? 1 : 0)) + (1 - M.act)");
        // Flying out of a borrowed element ("bor"), there's no twin to hand over from: the open element fades in over the
        // start of the move as it separates from the closed pill (and back out at the end of a close).
        Chain(m, "eo", $"M.act * (N.Plain * M.fly + (1 - N.Plain) * (M.bor * {Anim.SmoothStep(Motion.MatchedHandover, BorrowFadeTo, "M.t")}"
                     + $" + (1 - M.bor) * (M.t >= {H} ? 1 : (M.t > 0 ? 1 - Clamp(N.Collapsed, 0, 1) : 0))))"
                     + $" + (1 - M.act) * {Anim.SmoothStep(Motion.MatchedFadeFrom, Motion.MatchedFadeTo, "M.p")}");

        // Collapsed element: rests on its spot, hands over to its open twin as the move starts (and takes back at the end).
        Motions.CentreOrigin(collapsed);
        string cs = "(M.act * M.ch / M.ah + (1 - M.act))";
        Bind(collapsed, "Scale", $"Vector3({cs}, {cs}, 1)", m, translation: false);
        Bind(collapsed, "Translation", $"Vector3(M.act * M.ccx + (1 - M.act) * M.acx - (M.ax + M.aw / 2){parent}, M.act * (M.ccy - M.acy), 0)", m, translation: true);
        Bind(collapsed, "Opacity", "M.co", m, translation: false);

        // Expanded element: the single visual that travels. Laid out at the open (larger) size and drawn smaller on the
        // way (never enlarged, so its text stays sharp): it starts at the collapsed element's spot and size and lands at
        // scale 1 in place, on a straight path, on the same curve and timeline as the clock.
        Motions.CentreOrigin(expanded);
        string bs = "(M.act * M.ch / M.bh + (1 - M.act))";
        Bind(expanded, "Scale", $"Vector3({bs}, {bs}, 1)", m, translation: false);
        Bind(expanded, "Translation", "Vector3(M.act * (M.ccx - M.bcx), M.act * (M.ccy - M.bcy), 0)", m, translation: true);
        Bind(expanded, "Opacity", "M.eo", m, translation: false);

        // The charging glow travels with the indicator: the twin carries the closed one's glow (same breathing phase, see
        // ProgressIndicator) and lets it go over the second half of the open, so the open header looks as it always has.
        if (collapsed is ProgressIndicator { ChargeHalo: true } && expanded is ProgressIndicator twin)
        {
            twin.ChargeHalo = true;
            Bind(twin.HaloLayer, "Opacity", $"M.act * (1 - {Anim.SmoothStep(0.5, 1, "M.t")})", m, translation: false);
        }

        // Re-measure whenever either side's layout changes (e.g. the clock text width), and on any layout pass of the
        // notch (an ancestor moving: notch scale, monitor / DPI, the header re-flowing), like the clock's slots.
        collapsed.SizeChanged += (_, _) => Measure(pair);
        expanded.SizeChanged += (_, _) => Measure(pair);
        collapsed.Loaded += (_, _) => Measure(pair);
        expanded.Loaded += (_, _) => Measure(pair);
        return pair;
    }

    private bool _matchedLayoutHooked;

    /// <summary>Every flight re-measures both ends after each layout pass (cheap: values only change when layout did).</summary>
    private void HookMatchedRemeasure()
    {
        if (_matchedLayoutHooked) return;
        _matchedLayoutHooked = true;
        ContentRoot.LayoutUpdated += (_, _) => { foreach (var pair in _matched) Measure(pair); };
    }


    private float _quickFlyTarget;

    /// <summary>
    /// Windows animations off: the shell snaps, so the shared indicators make a quick plain move (~150 ms, ease-out) with a
    /// cross-fade instead. Performance mode keeps riding the shell's progress like the clock: the shell still morphs there
    /// (a plain critically damped spring, ~0.5 s), and a 150 ms move would outrun it into the clip and vanish until the
    /// shell caught up (the bug this replaced). Otherwise this only keeps "QuickFly" at the right end.
    /// </summary>
    private void UpdateQuickFly(float target, bool immediate)
    {
        var n = _shape.Props;
        bool plain = !Anim.Enabled;
        n.InsertScalar("Plain", plain ? 1 : 0);
        if (target == _quickFlyTarget && !immediate) return;
        _quickFlyTarget = target;
        if (immediate || !plain) { n.StopAnimation("QuickFly"); n.InsertScalar("QuickFly", target); return; }
        var c = n.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, target, c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.215f, 0.61f), new System.Numerics.Vector2(0.355f, 1f)));
        a.Duration = TimeSpan.FromMilliseconds(Motion.QuickFlyMs);
        n.StartAnimation("QuickFly", a); // from wherever it is: a quick reversal turns around smoothly
    }

    private void Chain(CompositionPropertySet m, string name, string expression)
    {
        var e = _shape.Compositor.CreateExpressionAnimation(expression);
        e.SetReferenceParameter("N", _shape.Props);
        e.SetReferenceParameter("M", m);
        m.StartAnimation(name, e);
    }

    private void Bind(UIElement el, string property, string expression, CompositionPropertySet m, bool translation)
    {
        var e = _shape.Compositor.CreateExpressionAnimation(expression);
        e.SetReferenceParameter("N", _shape.Props);
        e.SetReferenceParameter("M", m);
        try { Anim.VisualOf(el, translation).StartAnimation(property, e); }
        catch (Exception ex) { App.LogError(new InvalidOperationException($"{property}: {expression}", ex)); }
    }

    /// <summary>Layout rectangles in window DIPs, ignoring compositor transforms (they aren't part of XAML layout).</summary>
    private void Measure(Matched pair)
    {
        Rect Put(FrameworkElement el, Rect last, string x, string y, string w, string h)
        {
            if (el.ActualWidth <= 0 || el.ActualHeight <= 0 || el.XamlRoot == null) return last;
            // The layout slot only. TransformToVisual on the element itself includes its own Translation / Scale (the
            // flight's), which would feed the moving position back into the flight; its parent's transform plus its
            // layout offset (ActualOffset) never does.
            if (VisualTreeHelper.GetParent(el) is not UIElement parent) return last;
            Point o;
            try
            {
                var off = el.ActualOffset;
                o = parent.TransformToVisual(Root).TransformPoint(new Point(off.X, off.Y));
            }
            catch { return last; }
            var r = new Rect(o.X, o.Y, el.ActualWidth, el.ActualHeight);
            if (r == last) return last; // unchanged: leave the compositor alone
            pair.M.InsertScalar(x, (float)r.X);
            pair.M.InsertScalar(y, (float)r.Y);
            pair.M.InsertScalar(w, (float)r.Width);
            pair.M.InsertScalar(h, (float)r.Height);
            return r;
        }
        pair.A = Put(pair.Source ?? pair.Collapsed, pair.A, "ax", "ay", "aw", "ah");
        pair.B = Put(pair.Expanded, pair.B, "bx", "by", "bw", "bh");
        bool ok = !pair.A.IsEmpty && !pair.B.IsEmpty;
        if (ok != pair.Ok) { pair.Ok = ok; pair.M.InsertScalar("ok", ok ? 1 : 0); }
    }

    /// <summary>Shared elements only travel between collapsed and expanded (never to a pill), on the right pages.</summary>
    private void UpdateMatchedFlags()
    {
        UpdateClockActive();
        // While the Claude strip has the closed notch, the clock rests at its header spot and only fades in with the open.
        _clockK?.InsertScalar("hold", ClaudeHoldsClosed ? 1 : 0);
        foreach (var pair in _matched)
        {
            // Where the flight starts: the closed twin, or the closed element it borrows while the twin isn't shown.
            var borrowed = pair.Borrow?.Invoke();
            var source = borrowed ?? pair.Collapsed;
            if (!ReferenceEquals(source, pair.Source ?? pair.Collapsed))
            {
                pair.Source = source;
                pair.A = Rect.Empty; // re-measure from the new start
                pair.M.InsertScalar("bor", borrowed != null ? 1 : 0);
                Measure(pair);
            }
            pair.M.InsertScalar("Active", _state is not (NotchState.Pill or NotchState.Activity) && pair.Allowed() ? 1 : 0);
            pair.M.InsertScalar("Near", pair.PageIndex());
        }
    }

    /// <summary>A borrowed flight's open element is fully faded in by this much of the move.</summary>
    private const double BorrowFadeTo = 0.35;

    /// <summary>
    /// The Claude Code strip has the closed notch: the closed clock, battery and usage pills are hidden under it, so
    /// nothing flies out of their spots (it would appear on top of the strip). The header's own copies just fade in.
    /// </summary>
    private bool ClaudeHoldsClosed => _claudeStripOn && !Vm.MinimalNotch;

    // ---- Album glow ------------------------------------------------------------------------------
    /// <summary>The current song's extracted colour (null without artwork), for "Follow album colour".</summary>
    private Windows.UI.Color? _albumColor;

    private void UpdateGlowColor(bool animate)
    {
        var album = AlbumColorService.Extract(Vm.Music.Artwork);
        _albumColor = Vm.Music.Artwork != null ? album : null;
        _frame.Glow.SetColor(GlowColorFor(album), animate);
        // The reactive glow: the cover itself (blurred) and its palette; with "Glow colour: Accent" (or no cover) the
        // accent's palette and no cover layer.
        bool accent = _theme?.Current.GlowSource == "accent";
        var art = accent ? null : Vm.Music.Artwork;
        var palette = (art != null ? AlbumColorService.ExtractGlowPalette(art) : null)
            ?? AlbumColorService.PaletteAround(accent || art == null ? _theme?.ChosenAccent() ?? Theme.AccentColor : album);
        _frame.Glow.SetArtwork(art, palette, animate);
        // The lyrics light up in the cover's colours too (the album's palette, even when the glow follows the accent).
        var lyricPalette = Vm.Music.Artwork != null ? AlbumColorService.ExtractGlowPalette(Vm.Music.Artwork) ?? AlbumColorService.PaletteAround(album) : null;
        _frame.Music.LyricsView.SetPalette(lyricPalette);
        _collapsedLyric?.SetPalette(lyricPalette);
        _theme?.SetAlbumColor(_albumColor, _state == NotchState.Expanded && Vm.IsMusicPage, Vm.Music.IsPlaying);
    }

    /// <summary>Brighter while playing, dimmed while paused; the breathing pulse only while open and playing (never in Low power).</summary>
    // ---- Heavy work waits for the open to settle ------------------------------------------------------------
    private bool _wasOpen, _openSettling;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _openSettleTimer;

    /// <summary>The notch is open and its open animation has finished (immediately true for an instant open).</summary>
    private bool OpenAndSettled => _state == NotchState.Expanded && !_openSettling;

    /// <summary>
    /// While the notch opens, nothing heavy starts: the player's clock and lyrics panel, the Spotify checks, the usage
    /// fetch, the album glow and its audio analysis all wait until the shell's spring has landed (its remaining time is
    /// known from the spring model, so one timer replaces a completion callback), then the glow fades in. Closing or
    /// reopening mid-way re-plans it from where the spring is.
    /// </summary>
    private void TrackOpenSettle(bool immediate)
    {
        bool open = _state == NotchState.Expanded;
        bool entering = open && !_wasOpen;
        _wasOpen = open;
        if (!open) { _openSettling = false; _openSettleTimer?.Stop(); return; }
        _frame.Glow.SetArtBump(false);
        if (!entering) return;
        double remaining = Math.Max(_height.Model.RemainingDuration, _width.Model.RemainingDuration);
        if (immediate || !Anim.Enabled || remaining < 0.05) { _openSettling = false; _frame.Glow.SetArtBump(true); return; }
        _openSettling = true;
        if (_openSettleTimer == null)
        {
            _openSettleTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            _openSettleTimer.IsRepeating = false;
            _openSettleTimer.Tick += (_, _) =>
            {
                _openSettleTimer.Stop();
                if (!_openSettling) return;
                _frame.Glow.SetArtBump(true);
                _openSettling = false;
                Vm.Music.IsVisible = OpenAndSettled && Vm.IsMusicPage;
                Vm.Usage.IsVisible = OpenAndSettled && Vm.CurrentPage == PageId.Usage;
                UpdatePhoneVisible();
                UpdateGlowLevel();
            };
        }
        _openSettleTimer.Stop();
        // The shell is mostly there well before the spring's last fraction of a pixel: start a little before the end.
        _openSettleTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(remaining * 0.8, 0.05, 1.2));
        _openSettleTimer.Start();
    }

    private void UpdateGlowLevel()
    {
        // The glow visual ramps in with the shell (its level springs up in parallel); only the audio analysis behind the
        // music-reactive motion waits for the open to settle (it's the heavy part: audio capture and FFT).
        bool open = _state == NotchState.Expanded;
        bool playing = Vm.Music.IsPlaying;
        double level = !open || Vm.Pages.IndexOf(PageId.Music) < 0 ? 0 : playing ? Theme.GlowMaxOpacity : Theme.GlowPausedOpacity;
        _frame.Glow.SetLevel(level * GlowScale);
        _frame.Glow.SetPulsing(open && playing && GlowScale > 0 && !Motion.LowPower);
        if (_theme?.Current is { } s)
        {
            _frame.Glow.Configure(s.GlowStyle, s.GlowKick, s.GlowBass, s.GlowSnare, s.GlowVocal, s.GlowSparkles, s.GlowDrops, s.GlowDebug);
            if (_reactor != null) _reactor.Sensitivity = (float)s.BeatSensitivity;
        }
        UpdateMusicReactive(open && Vm.IsMusicPage && GlowScale > 0, playing, captureAllowed: !_openSettling);
    }

    // ---- Music-reactive glow ---------------------------------------------------------------------------------
    private Services.MusicReactiveService? _reactor;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _reactorStop;
    private bool _reactWanted;

    /// <summary>
    /// The reactive scene shows while the media player page is open with the glow and the setting on (not in Low power
    /// or with animations off); it breathes on its own while paused. Audio is only captured while music also plays.
    /// Capture stops a moment after that ends (a quick page flick doesn't restart the device), and the scene fades back
    /// to the static glow when it's no longer wanted.
    /// </summary>
    private void UpdateMusicReactive(bool visible, bool playing, bool captureAllowed = true)
    {
        bool scene = visible && MusicReactiveGlow && !Motion.LowPower && Anim.Enabled;
        // The scene (the glow you see) shows with the open; audio capture waits until the open has settled.
        bool want = scene && playing && captureAllowed;
        // Lyrics on screen also listen (sung syllables refine estimated word timings, held notes pulse), with the same
        // switch as the music glow's capture.
        bool lyrics = _collapsedLyric != null && LyricsOnScreen && playing && MusicReactiveGlow && !Motion.LowPower;
        bool capture = want || lyrics;
        if (capture != _reactWanted)
            Services.MusicReactiveService.Log($"reactive {(capture ? "ON" : "off")}: scene={scene} lyrics={lyrics} state={_state} musicPage={Vm.IsMusicPage} playing={Vm.Music.IsPlaying} glowScale={GlowScale} setting={MusicReactiveGlow} lowPower={Motion.LowPower} animations={Anim.Enabled}");
        _reactWanted = capture;
        _frame.Glow.SetReactive(scene, want);
        if (capture)
        {
            _reactorStop?.Stop();
            _reactor ??= new Services.MusicReactiveService();
            _reactor.Sensitivity = (float)(_theme?.Current.BeatSensitivity ?? 0.5);
            _reactor.Start();
            _frame.Glow.Analyser = _reactor; // the glow reads its latest frame on each displayed frame
            Vm.Lyrics.Analyser = _reactor;
        }
        else if (_reactor?.IsRunning == true)
        {
            _reactorStop ??= OneShot(DispatcherQueue, 1500, () => { _reactor?.Stop(); Vm.Lyrics.Analyser = null; });
            if (!_reactorStop.IsRunning) _reactorStop.Start();
        }
    }

    /// <summary>Profile mode: confirm the music details column is centred on the cover (logged to frames.log).</summary>
    private void LogMusicCentres()
    {
        if (Environment.GetEnvironmentVariable("DYNAMICNOTCH_PROFILE") != "1") return;
        var t = _centresTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        t.IsRepeating = false;
        t.Interval = TimeSpan.FromMilliseconds(1500);
        t.Tick += (_, _) =>
        {
            t.Stop();
            if (_state != NotchState.Expanded || !Vm.IsMusicPage) return;
            var (cover, details) = _frame.Music.MeasureCentres();
            try
            {
                File.AppendAllText(Path.Combine(SettingsService.DataFolder, "frames.log"),
                    $"[{DateTime.Now:HH:mm:ss}] [WinUI] music centres: cover={cover:F2} details={details:F2} diff={details - cover:F2} DIP{Environment.NewLine}");
            }
            catch { }
        };
        t.Start();
    }
}
