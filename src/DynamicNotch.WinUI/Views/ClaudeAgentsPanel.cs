using System.Numerics;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.Mascots;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using static DynamicNotch.Mascots.MascotEasing;
using M = DynamicNotch.Mascots.MascotMotion;

namespace DynamicNotch.Views;

/// <summary>
/// The Claude page's Agents panel with mascots, ported from section 3 of <c>docs/mascot/nib-mascot-spec.html</c>:
/// the main ghost (its state follows the session, <see cref="MascotStates"/>) in the middle of an orbit area, subagents
/// (role outfits, <see cref="MascotRoles"/>) orbiting it on an ellipse with depth, dashed lines and pulse dots, tags
/// with their live action, and the agent list below. Spawn, finish, "alone" mode (the panel narrows 330 → 180 and the
/// orbit 200 → 150) and their reversals follow the spec's timings and easing and retarget from wherever they are.
/// <para>
/// Motion: the spec's <c>loop()</c> runs on <see cref="CompositionTarget.Rendering"/> (vsync) and writes Composition
/// properties only (plus the list's and panel's heights, which the spec animates through layout too); sprites tick at
/// 8 fps from cached frames. Nothing runs unless the page is on screen (<see cref="SetLive"/>). Performance mode: ~30 fps,
/// no glow, pulse dots, ping or blur. Animations off / Reduced: no loop, instant changes, still sprites.
/// </para>
/// </summary>
public sealed class ClaudeAgentsPanel : Grid
{
    private readonly Grid _root = new();
    private readonly TextBlock _count = new();
    private readonly Grid _orb = new(), _list = new();
    private readonly Border _inWrap = new();
    private readonly ScrollViewer _scroll = new();
    private readonly StackPanel _rows = new();

    private readonly Compositor _c;
    private readonly ContainerVisual _scene, _backAgents, _backTags, _mainLayer, _frontAgents, _frontTags;
    private readonly ShapeVisual _shapes;
    private readonly CompositionEllipseGeometry _ringGeo, _glowGeo, _flashGeo;
    private readonly CompositionSpriteShape _ringShape;
    private readonly CompositionColorBrush _ringBrush, _glowBrush, _flashBrush;
    private readonly MascotVisual _main;
    private CompositionGeometricClip? _clip;
    private CompositionRoundedRectangleGeometry? _clipGeo;

    private readonly List<Agent> _agents = new(), _act = new(), _iter = new();
    private readonly List<ClaudeAgentInfo> _waiting = new();
    private readonly Random _rng = new();
    private readonly DispatcherQueue _q;
    private readonly DispatcherQueueTimer _seconds, _stateTimer, _recheck;
    private const float ShapePad = 150;

    // The spec's frame state.
    private bool _alone;
    private double _mainScale = M.TeamScale, _bumpT = 9, _ringOp = 1, _T;
    private Color _bumpCol = Color.FromArgb(255, 255, 255, 255);
    private int _pending;
    private Agent? _hi;
    private CssTransition _panelW = new(M.PanelTeam, M.PanelDur, MascotEasing.Out), _orbH = new(M.OrbTeam, M.PanelDur, MascotEasing.Out);
    private CssTransition _listFrac = new(1, M.ListDur, MascotEasing.Out), _listOp = new(1, M.ListFadeDur, MascotEasing.Ease);
    private double _lastFinishAt = double.NegativeInfinity;

    private bool _live, _looping;
    private TimeSpan _lastRender = TimeSpan.MinValue;
    private double _lowAccum;
    private string? _sessionId;
    private ClaudeSessionInfo? _session;

    private static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();
    private static double Now => Clock.Elapsed.TotalSeconds;

    public ClaudeAgentsPanel()
    {
        _q = DispatcherQueue.GetForCurrentThread();
        Background = Theme.CardBrush;
        BorderBrush = Theme.CardBorderBrush;
        BorderThickness = new Thickness(1);
        CornerRadius = Theme.Radius;
        Padding = new Thickness(M.PanelPadX, M.PanelPadTop, M.PanelPadX, M.PanelPadBottom);
        VerticalAlignment = VerticalAlignment.Top;
        HorizontalAlignment = HorizontalAlignment.Right;
        Width = OuterWidth(M.PanelTeam);
        Children.Add(_root);
        for (int i = 0; i < 3; i++) _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // ---- Header (.ph): "Agents" · "N running" ----
        var header = new Grid { Height = M.HeaderHeight, Margin = new Thickness(0, 0, 0, M.HeaderGap) };
        header.Children.Add(Label("Agents", M.Muted));
        _count.Text = "none running";
        StyleText(_count, M.Muted);
        _count.HorizontalAlignment = HorizontalAlignment.Right;
        header.Children.Add(_count);
        _root.Children.Add(header);

        // ---- Orbit area: everything inside is Composition ----
        _orb.Height = M.OrbTeam;
        _orb.Margin = new Thickness(-M.OrbBleed, 0, -M.OrbBleed, 0);
        _orb.IsHitTestVisible = false;
        Grid.SetRow(_orb, 1);
        _root.Children.Add(_orb);
        _c = ElementCompositionPreview.GetElementVisual(_orb).Compositor;
        _scene = _c.CreateContainerVisual();
        _shapes = _c.CreateShapeVisual();
        _shapes.Size = new Vector2(600, 520);
        _shapes.Offset = new Vector3(-ShapePad, -ShapePad, 0);
        (_ringGeo, _ringShape, _ringBrush) = MakeEllipse(stroke: M.Ring, thickness: 1);
        _ringShape.StrokeDashArray.Add(3);
        _ringShape.StrokeDashArray.Add(5);
        _ringGeo.Radius = new Vector2((float)M.RX, (float)M.RY);
        (_glowGeo, _, _glowBrush) = MakeEllipse(stroke: M.Glow, thickness: (float)M.GlowStroke);
        (_flashGeo, _, _flashBrush) = MakeEllipse(stroke: Color.FromArgb(0, 255, 255, 255), thickness: (float)M.FlashStroke);
        _backAgents = _c.CreateContainerVisual();
        _backTags = _c.CreateContainerVisual();
        _mainLayer = _c.CreateContainerVisual();
        _frontAgents = _c.CreateContainerVisual();
        _frontTags = _c.CreateContainerVisual();
        foreach (var v in new Visual[] { _shapes, _backAgents, _backTags, _mainLayer, _frontAgents, _frontTags }) _scene.Children.InsertAtTop(v);
        BuildHalo();
        // Every sprite the panel can show is baked ahead, at idle priority (opening the page never bakes while it animates).
        var warm = new List<(byte, byte, byte)>();
        for (int s = 0; s < 8; s++) warm.Add(((byte)(MascotFrameKey.StateBase + s), (byte)MascotPainter.MainW, (byte)MascotPainter.MainH));
        for (int r = 0; r < 7; r++) warm.Add(((byte)r, (byte)MascotPainter.AgentW, (byte)MascotPainter.AgentH));
        MascotFrameCache.For(_c).Prewarm(warm);
        ClaudeAgentTag.Warm(_c); // the tags' blur effect compiles now, not the first time the page opens
        _main = new MascotVisual(_c, MascotPainter.MainW, MascotPainter.MainH, M.MainS);
        _main.Centered = true; // placed and scaled at the ghost's own middle (the Coding laptop keeps the spec's placement)
        _mainLayer.Children.InsertAtTop(_main.Root);
        ElementCompositionPreview.SetElementChildVisual(_orb, _scene);

        // ---- Agent list (#alist > .in-wrap) ----
        _list.VerticalAlignment = VerticalAlignment.Top;
        _inWrap.BorderBrush = new SolidColorBrush(M.ListBorder);
        _inWrap.BorderThickness = new Thickness(0, M.ListTopBorder, 0, 0);
        _inWrap.Padding = new Thickness(0, M.ListTopPad, 0, 0);
        _inWrap.Margin = new Thickness(0, M.ListTopMargin, 0, 0);
        _inWrap.VerticalAlignment = VerticalAlignment.Top;
        _scroll.Content = _rows;
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _scroll.HorizontalScrollMode = ScrollMode.Disabled;
        _scroll.MaxHeight = M.ListMaxRows * M.RowHeight;
        _inWrap.Child = _scroll;
        _list.Children.Add(_inWrap);
        Grid.SetRow(_list, 2);
        _root.Children.Add(_list);

        // overflow: hidden, with the card's rounded corners.
        SizeChanged += (_, e) => UpdateClip(e.NewSize);

        _seconds = _q.CreateTimer();
        _seconds.Interval = TimeSpan.FromSeconds(1);
        _seconds.Tick += (_, _) => UpdateClocks();
        _stateTimer = _q.CreateTimer();
        _stateTimer.IsRepeating = false;
        _stateTimer.Tick += (_, _) => { _stateTimer.Stop(); FlushState(); };
        _recheck = _q.CreateTimer();
        _recheck.IsRepeating = false;
        _recheck.Tick += (_, _) => { _recheck.Stop(); UpdateMainState(animate: _live && !M.Static); };
        _main.SetState(MascotState.Idle);
        _shownState = MascotState.Idle;
        M.Changed += () => { if (_session != null) Layout(); };
        Unloaded += (_, _) => SetLive(false);
    }

    // ---- Public ----------------------------------------------------------------------------------------------------
    /// <summary>Minutes of silence before the idle ghost sleeps, and the role overrides (Settings).</summary>
    public TimeSpan SleepAfter { get; set; } = TimeSpan.FromMinutes(5);
    public IReadOnlyDictionary<string, string>? RoleOverrides { get; set; }

    /// <summary>The panel's height now (it changes during transitions) and where it's heading.</summary>
    public double CurrentHeight { get; private set; }
    public double TargetHeight { get; private set; }
    /// <summary>Raised when <see cref="CurrentHeight"/> changes (each frame of a transition) / when <see cref="TargetHeight"/> changes.</summary>
    public event Action? HeightChanged, TargetHeightChanged;

    /// <summary>The main ghost's shown state (for tests).</summary>
    public MascotState MainState => _shownState;

    /// <summary>Shows a session: its agents (diffed against what's on screen) and the main ghost's state.</summary>
    public void Show(ClaudeSessionInfo s, bool animate)
    {
        _session = s;
        animate &= _live && !M.Static;
        bool switched = s.Id != _sessionId;
        _sessionId = s.Id;
        var running = new List<ClaudeAgentInfo>();
        if (s.Agents != null) foreach (var a in s.Agents) if (a.Running) running.Add(a);

        if (switched)
        {
            // Another session: no transitions, its agents are simply there.
            ClearAll();
            foreach (var a in running) Spawn(a, instant: true);
            SetMode(alone: running.Count == 0, instant: true);
            _mainSet = false;
        }
        else
        {
            foreach (var a in running)
                if (Find(a.Id) == null && !_waiting.Exists(w => w.Id == a.Id)) AddAgent(a, animate);
            _waiting.RemoveAll(w => !running.Exists(r => r.Id == w.Id));
            double now = Now;
            foreach (var ag in _agents.ToList())
            {
                if (ag.Leave >= 0 || ag.Finishing || running.Exists(r => r.Id == ag.Id)) continue;
                if (!animate) { FinishNow(ag); continue; }
                // Several finishing together leave 260 ms apart (the spec's "Finish all").
                double at = Math.Max(now, _lastFinishAt + M.FinishStaggerMs / 1000.0);
                _lastFinishAt = at;
                ag.Finishing = true;
                var target = ag;
                After((int)Math.Round((at - now) * 1000), () => Finish(target));
            }
            if (!animate && ActiveCount() == 0 && _waiting.Count == 0 && !_alone) SetMode(alone: true, instant: true);
        }
        foreach (var ag in _agents)
            if (ag.Leave < 0 && running.Find(r => r.Id == ag.Id) is { } info) ag.Info = info;
        UpdateTexts(animate);
        UpdateCount();
        UpdateMainState(animate);
        UpdateTarget();
        if (!animate) Layout();
    }

    /// <summary>On screen (the page is visible) or not: the loop, the sprite tick and the clocks run only while live.</summary>
    public void SetLive(bool live)
    {
        _live = live;
        bool run = live && !M.Static;
        if (run && !_looping) { _looping = true; _lastRender = TimeSpan.MinValue; CompositionTarget.Rendering += OnRendering; }
        else if (!run && _looping) { _looping = false; CompositionTarget.Rendering -= OnRendering; }
        if (live) { MascotClock.Add(TickSprites); _seconds.Start(); } else { MascotClock.Remove(TickSprites); _seconds.Stop(); }
        MascotClock.Update();
        foreach (var a in _agents) { a.Tag.SetPing(run && !M.Low); a.Tag.SetBlur(live && !M.Low); }
        if (!run) Layout();
    }

    // ---- Agents ----------------------------------------------------------------------------------------------------
    private sealed class Agent
    {
        public string Id = "";
        public ClaudeAgentInfo Info = null!;
        public int Pi;
        public MascotRole Role;
        public Color Col;
        public MascotVisual Sprite = null!;
        public ClaudeAgentTag Tag = null!;
        public CompositionLineGeometry LineGeo = null!;
        public CompositionSpriteShape LineShape = null!;
        public CompositionColorBrush LineBrush = null!;
        public CompositionEllipseGeometry PulseGeo = null!;
        public CompositionSpriteShape PulseShape = null!;
        public CompositionColorBrush PulseBrush = null!;
        public RowView Row = null!;
        public double Spawn, Leave = -1, Ang = double.NaN, Hl, Dm;
        public int Layer = -1; // 0 back, 1 front
        public bool Finishing;
        public string? PendingText;
        public double TextAt;
    }

    private Agent? Find(string id) { foreach (var a in _agents) if (a.Id == id) return a; return null; }

    private int ActiveCount() { int n = 0; foreach (var a in _agents) if (a.Leave < 0) n++; return n; }

    /// <summary>The spec's addAgent: from alone mode, open the panel first and spawn 650 ms later.</summary>
    private void AddAgent(ClaudeAgentInfo info, bool animate)
    {
        if (!animate)
        {
            Spawn(info, instant: true);
            if (_alone) SetMode(alone: false, instant: true);
            return;
        }
        if (_pending > 0) { _waiting.Add(info); return; } // joins the batch already waiting for the panel to open
        if (ActiveCount() == 0 && _alone)
        {
            SetMode(alone: false, instant: false);
            _pending++;
            _waiting.Add(info);
            After(M.SpawnAfterTeamMs, () =>
            {
                _pending--;
                var batch = _waiting.ToList();
                _waiting.Clear();
                foreach (var w in batch) Spawn(w, instant: false);
                if (batch.Count == 0) AloneCheckLater();
                UpdateTarget();
            });
            return;
        }
        Spawn(info, instant: false);
    }

    private void Spawn(ClaudeAgentInfo info, bool instant)
    {
        int pi = 0;
        while (_agents.Exists(a => a.Pi == pi)) pi++;
        var role = MascotRoles.For(info.Type, info.Description, RoleOverrides);
        var rc = MascotData.Roles[(int)role];
        var col = M.FromArgb(rc.Col0);
        var a = new Agent { Id = info.Id, Info = info, Pi = pi, Role = role, Col = col, Spawn = instant ? 1 : 0 };
        a.Sprite = new MascotVisual(_c, MascotPainter.AgentW, MascotPainter.AgentH, M.AgentS);
        a.Sprite.SetRole(role, MascotPattern.Orbit, pi);
        a.Sprite.Centered = true;
        a.Sprite.Root.Opacity = 0;
        a.Tag = new ClaudeAgentTag(_c, col, -_rng.NextDouble() * 1.5);
        a.Tag.SetText(TagTextFor(info), DpiScale, animate: false);
        a.Tag.Root.Opacity = 0;
        a.Tag.SetPing(_live && !M.Static && !M.Low);
        a.Tag.SetBlur(_live && !M.Low);
        a.TextAt = Now;
        // The SVG's line (2 4 dashes, flowing) and pulse dot, appended after the ring, glow and flash.
        a.LineGeo = _c.CreateLineGeometry();
        a.LineBrush = _c.CreateColorBrush(WithAlpha(col, 0));
        a.LineShape = _c.CreateSpriteShape(a.LineGeo);
        a.LineShape.StrokeBrush = a.LineBrush;
        a.LineShape.StrokeThickness = 1;
        a.LineShape.StrokeDashArray.Add(2);
        a.LineShape.StrokeDashArray.Add(4);
        a.PulseGeo = _c.CreateEllipseGeometry();
        a.PulseGeo.Radius = new Vector2((float)M.PulseR);
        a.PulseBrush = _c.CreateColorBrush(WithAlpha(col, 0));
        a.PulseShape = _c.CreateSpriteShape(a.PulseGeo);
        a.PulseShape.FillBrush = a.PulseBrush;
        _shapes.Shapes.Add(a.LineShape);
        _shapes.Shapes.Add(a.PulseShape);
        a.Row = new RowView(col);
        a.Row.Hover += on =>
        {
            _hi = on ? a : _hi == a ? null : _hi;
            if (!_looping) Layout(); // animations off: the highlight applies at once
        };
        a.Row.Set(AgentName(info), TagTextFor(info), info.StartedAt);
        AddRow(a.Row);
        if (instant) a.Row.SetIn(true, Now, instant: true);
        else After(M.RowDelayMs, () => { if (a.Leave < 0) a.Row.SetIn(true, Now, instant: false); });
        _agents.Add(a);
        PlaceLayer(a, front: false);
        UpdateCount();
    }

    /// <summary>The spec's finish(): the agent spirals into the main ghost; the last one sends the panel alone.</summary>
    private void Finish(Agent a)
    {
        a.Finishing = false;
        if (a.Leave >= 0 || !_agents.Contains(a)) return;
        if (!_live || M.Static) { FinishNow(a); if (ActiveCount() == 0 && _pending == 0) SetMode(alone: true, instant: true); UpdateTarget(); Layout(); return; }
        a.Leave = 0;
        a.Row.SetIn(false, Now, instant: false);
        UpdateCount();
        UpdateTarget();
        if (ActiveCount() == 0) AloneCheckLater();
    }

    private void AloneCheckLater() => After(M.AloneAfterMs, () =>
    {
        if (ActiveCount() == 0 && _pending == 0 && _waiting.Count == 0) { SetMode(alone: true, instant: !_live || M.Static); UpdateTarget(); }
    });

    /// <summary>Gone at once (not on screen, or animations off).</summary>
    private void FinishNow(Agent a)
    {
        RemoveVisuals(a);
        RemoveRow(a.Row);
        _agents.Remove(a);
        if (_hi == a) _hi = null;
        UpdateCount();
    }

    private void RemoveVisuals(Agent a)
    {
        (a.Layer == 1 ? _frontAgents : _backAgents).Children.Remove(a.Sprite.Root);
        (a.Layer == 1 ? _frontTags : _backTags).Children.Remove(a.Tag.Root);
        _shapes.Shapes.Remove(a.LineShape);
        _shapes.Shapes.Remove(a.PulseShape);
        a.Tag.SetPing(false);
        a.Tag.Dispose();
        a.Sprite.Root.Dispose();
    }

    private void ClearAll()
    {
        foreach (var a in _agents.ToList()) FinishNow(a);
        _rows.Children.Clear(); _rowList.Clear();
        _waiting.Clear();
        _pending = 0;
        _hi = null;
        _bumpT = 9;
    }

    /// <summary>The spec's setMode: alone (no agents) or team.</summary>
    private void SetMode(bool alone, bool instant)
    {
        _alone = alone;
        double now = Now;
        _orbH.Set(alone ? M.OrbAlone : M.OrbTeam, now, instant);
        _panelW.Set(alone ? M.PanelAlone : M.PanelTeam, now, instant);
        _listFrac.Set(alone ? 0 : 1, now, instant);
        _listOp.Set(alone ? 0 : 1, now, instant);
        if (instant)
        {
            _ringOp = alone ? 0 : 1;
            _mainScale = alone ? M.AloneScale : M.TeamScale;
        }
        UpdateTarget();
    }

    private void PlaceLayer(Agent a, bool front)
    {
        int want = front ? 1 : 0;
        if (a.Layer == want) return;
        if (a.Layer >= 0)
        {
            (a.Layer == 1 ? _frontAgents : _backAgents).Children.Remove(a.Sprite.Root);
            (a.Layer == 1 ? _frontTags : _backTags).Children.Remove(a.Tag.Root);
        }
        a.Layer = want;
        (front ? _frontAgents : _backAgents).Children.InsertAtTop(a.Sprite.Root);
        (front ? _frontTags : _backTags).Children.InsertAtTop(a.Tag.Root);
    }

    // ---- Text -------------------------------------------------------------------------------------------------------
    private static string AgentName(ClaudeAgentInfo a) => a.Description is { Length: > 0 } d ? d : a.Type is { Length: > 0 } t ? t : "Agent";
    private static string TagTextFor(ClaudeAgentInfo a) => a.Action ?? a.Description ?? a.Type ?? "Working";

    /// <summary>New actions reach the tag and row at most every 1.2 s per agent (quick tools don't flicker).</summary>
    private void UpdateTexts(bool animate)
    {
        double now = Now;
        foreach (var a in _agents)
        {
            if (a.Leave >= 0) continue;
            string want = TagTextFor(a.Info);
            a.Row.SetName(AgentName(a.Info));
            if (want == (a.PendingText ?? a.Tag.Text)) continue;
            if (!animate || now - a.TextAt >= M.TagDwellMs / 1000.0) ApplyText(a, want, animate, now);
            else a.PendingText = want;
        }
    }

    private void ApplyText(Agent a, string text, bool animate, double now)
    {
        a.PendingText = null;
        a.TextAt = now;
        a.Tag.SetText(text, DpiScale, animate);
        a.Row.SetAction(text);
    }

    private double DpiScale => XamlRoot?.RasterizationScale ?? 1;

    private void UpdateCount()
    {
        int n = ActiveCount();
        _count.Text = n > 0 ? $"{n} running" : "none running";
    }

    private void UpdateClocks()
    {
        var now = DateTime.UtcNow;
        foreach (var a in _agents) a.Row.UpdateClock(now);
    }

    // ---- Main ghost state (≥ 600 ms per state, 150 ms cross-fade) ---------------------------------------------------
    private MascotState _shownState;
    private MascotState? _wantState;
    private long _shownAt;
    private bool _mainSet;

    private void UpdateMainState(bool animate)
    {
        var (state, recheck) = MascotStates.Resolve(_session, DateTime.UtcNow, SleepAfter);
        _recheck.Stop();
        if (recheck is { } at)
        {
            _recheck.Interval = TimeSpan.FromMilliseconds(Math.Max(50, (at - DateTime.UtcNow).TotalMilliseconds + 30));
            _recheck.Start();
        }
        if (!_mainSet || !animate)
        {
            _mainSet = true;
            _stateTimer.Stop();
            _wantState = null;
            _main.SetState(state, animate: false);
            _shownState = state;
            _shownAt = Environment.TickCount64;
            return;
        }
        if (state == _shownState) { _wantState = null; _stateTimer.Stop(); return; }
        _wantState = state;
        FlushState();
    }

    private void FlushState()
    {
        if (_wantState is not { } want) return;
        long held = Environment.TickCount64 - _shownAt;
        if (held < M.MinStateMs)
        {
            _stateTimer.Interval = TimeSpan.FromMilliseconds(M.MinStateMs - held);
            _stateTimer.Start();
            return;
        }
        _wantState = null;
        _main.SetState(want, animate: _live && !M.Static);
        _shownState = want;
        _shownAt = Environment.TickCount64;
    }

    private void TickSprites()
    {
        _main.Tick();
        foreach (var a in _agents) a.Sprite.Tick();
    }

    // ---- Heights ------------------------------------------------------------------------------------------------------
    private static double OuterWidth(double content) => content + 2 * M.PanelPadX + 2;
    private const double Chrome = 1 + M.PanelPadTop + M.HeaderHeight + M.HeaderGap + M.PanelPadBottom + 1;
    private const double ListOverhead = M.ListTopMargin + M.ListTopBorder + M.ListTopPad;

    /// <summary>Where the panel is heading: the orbit area plus the list with every row that's in (or about to be).</summary>
    private void UpdateTarget()
    {
        int rows = Math.Min(M.ListMaxRows, ActiveCount() + _waiting.Count);
        double list = _alone ? 0 : ListOverhead + rows * M.RowHeight;
        double h = Chrome + (_alone ? M.OrbAlone : M.OrbTeam) + list;
        if (Math.Abs(h - TargetHeight) < 0.5) return;
        TargetHeight = h;
        TargetHeightChanged?.Invoke();
    }

    // ---- Frame loop ---------------------------------------------------------------------------------------------------
    private void OnRendering(object? sender, object e)
    {
        var time = ((RenderingEventArgs)e).RenderingTime;
        if (_lastRender == TimeSpan.MinValue) { _lastRender = time; return; }
        double dt = (time - _lastRender).TotalSeconds;
        if (dt <= 0) return;
        _lastRender = time;
        if (M.Low)
        {
            // Performance mode: ~30 fps, time-based so fast screens behave the same.
            _lowAccum += dt;
            if (_lowAccum < 1 / 30.0) return;
            dt = _lowAccum;
            _lowAccum = 0;
        }
        try
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!AllocProbe) { Frame(Math.Min(0.05, dt), instant: false); ProbeTime(t0); return; }
            long before = GC.GetAllocatedBytesForCurrentThread();
            Frame(Math.Min(0.05, dt), instant: false);
            _probeBytes += GC.GetAllocatedBytesForCurrentThread() - before;
            if (++_probeFrames % 600 == 0)
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mascot-alloc.txt"),
                    $"{DateTime.Now:HH:mm:ss} {_agents.Count} agents: {_probeBytes / 600.0:0.0} bytes/frame over 600 frames\n");
                _probeBytes = 0;
            }
        }
        catch (Exception ex) { App.LogError(ex); SetLive(false); }
    }

    /// <summary>Dev (the lab's openclose probe): time spent in the frame loop (ms) since <see cref="ResetProbe"/>.</summary>
    public static double ProbeMaxMs { get; private set; }
    public static double ProbeTotalMs { get; private set; }
    public static int ProbeFrames { get; private set; }
    public static void ResetProbe() { ProbeMaxMs = ProbeTotalMs = 0; ProbeFrames = 0; }

    private static void ProbeTime(long start)
    {
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        ProbeTotalMs += ms;
        ProbeFrames++;
        if (ms > ProbeMaxMs) ProbeMaxMs = ms;
    }

    /// <summary>Dev (<c>--mascot-lab alloc</c>): measures the frame loop's allocations (mascot-alloc.txt in %TEMP%).</summary>
    public static bool AllocProbe { get; set; }
    private long _probeBytes, _probeFrames;

    /// <summary>Lays the scene out once with transitions finished (not on screen, or animations off).</summary>
    private void Layout()
    {
        try { Frame(0, instant: true); }
        catch (Exception ex) { App.LogError(ex); }
    }

    /// <summary>The spec's loop(), one frame.</summary>
    private void Frame(double dt, bool instant)
    {
        double now = Now;
        _T += dt;
        double T = _T;
        // Layout transitions (panel width, orbit height, list, rows).
        double pw = instant ? _panelW.Target : _panelW.Value(now);
        double oh = instant ? _orbH.Target : _orbH.Value(now);
        if (instant) { _panelW.Set(pw, now, true); _orbH.Set(oh, now, true); _listFrac.Set(_listFrac.Target, now, true); _listOp.Set(_listOp.Target, now, true); }
        double ow = OuterWidth(pw);
        if (Math.Abs(Width - ow) > 0.01) Width = ow;
        if (Math.Abs(_orb.Height - oh) > 0.01) _orb.Height = oh;
        double rowsH = 0;
        for (int i = 0; i < _rowList.Count; i++) rowsH += _rowList[i].Apply(now, instant);
        double natural = ListOverhead + Math.Min(rowsH, M.ListMaxRows * M.RowHeight);
        double listH = natural * Cl(instant ? _listFrac.Target : _listFrac.Value(now));
        if (Math.Abs(_list.Height - listH) > 0.01 || double.IsNaN(_list.Height)) _list.Height = listH;
        double lo = instant ? _listOp.Target : _listOp.Value(now);
        if (Math.Abs(_list.Opacity - lo) > 0.001) _list.Opacity = lo;
        double h = Chrome + oh + listH;
        if (Math.Abs(h - CurrentHeight) > 0.01) { CurrentHeight = h; HeightChanged?.Invoke(); }

        double H = oh, W = pw + 2 * M.OrbBleed, CX = W / 2, CY = H / 2 - M.CentreLift;
        double size = M.SizeScale;
        bool low = M.Low;
        _ringGeo.Center = new Vector2((float)CX + ShapePad, (float)CY + ShapePad);
        double ringTarget = _alone ? 0 : 1;
        _ringOp = instant ? ringTarget : _ringOp + (ringTarget - _ringOp) * (1 - Math.Exp(-dt * M.RingRate));
        _ringShape.StrokeDashOffset = (float)(-T * M.RingDashFlow);
        _ringBrush.Color = WithAlpha(M.Ring, _ringOp);
        double mainTarget = _alone ? M.AloneScale : M.TeamScale;
        _mainScale = instant ? mainTarget : _mainScale + (mainTarget - _mainScale) * (1 - Math.Exp(-dt * M.MainRate));
        _bumpT += dt;
        double bump = _bumpT < M.BumpDur ? Math.Sin(_bumpT / M.BumpDur * Math.PI) * M.BumpAmount : 0;
        double ms = _mainScale * (1 + bump) * size;
        _main.Root.Offset = new Vector3((float)CX, (float)CY, 0);
        _main.Root.Scale = new Vector3((float)ms, (float)ms, 1);
        double gp = (T % M.GlowPeriod) / M.GlowPeriod;
        _glowGeo.Center = _ringGeo.Center;
        _glowGeo.Radius = new Vector2((float)((M.GlowR0 + M.GlowRGrow * gp) * ms / M.TeamScale));
        // The glow takes the main ghost's colour (its state's), easing to a new one with the state's cross-fade.
        var want = M.FromArgb(MascotData.States[(int)_shownState].Col0);
        double ck = instant ? 1 : 1 - Math.Exp(-dt * M.GlowColourRate);
        _glowR += (want.R - _glowR) * ck; _glowG += (want.G - _glowG) * ck; _glowB += (want.B - _glowB) * ck;
        var glowCol = Color.FromArgb(255, (byte)Math.Round(_glowR), (byte)Math.Round(_glowG), (byte)Math.Round(_glowB));
        _glowBrush.Color = WithAlpha(glowCol, low ? 0 : M.GlowOpacity * (1 - gp) * (_alone ? M.GlowAloneOpacity : 1));
        double fp = Cl(_bumpT / M.FlashDur);
        _flashGeo.Center = _ringGeo.Center;
        _flashGeo.Radius = new Vector2((float)(M.FlashR0 + M.FlashRGrow * OutCubic(fp)));
        _flashBrush.Color = WithAlpha(_bumpCol, M.FlashOpacity * (1 - fp));
        if (_halo != null)
        {
            // The rings' soft glow follows their own colour and fade (same geometry), a little stronger before the blur.
            _halo.IsVisible = !low;
            _glowHaloBrush!.Color = WithAlpha(glowCol, Math.Min(1, _glowBrush.Color.A / 255.0 * M.HaloGain));
            // Only the area the rings can reach is blurred (not the whole orbit).
            _halo.Offset = new Vector3((float)(CX - HaloR), (float)(CY - HaloR), 0);
            _haloShapes!.Offset = new Vector3((float)(HaloR - CX) - ShapePad, (float)(HaloR - CY) - ShapePad, 0);
            _flashHaloBrush!.Color = WithAlpha(_bumpCol, Math.Min(1, M.FlashOpacity * (1 - fp) * M.HaloGain));
        }

        _act.Clear();
        foreach (var a in _agents) if (a.Leave < 0) _act.Add(a);
        int n = _act.Count;
        _iter.Clear();
        _iter.AddRange(_agents);
        double speed = M.OrbitMotion ? M.Speed : 0;
        for (int k = 0; k < _iter.Count; k++)
        {
            var a = _iter[k];
            if (instant) { if (a.Leave < 0) a.Spawn = 1; }
            else if (a.Spawn < 1) a.Spawn = Math.Min(1, a.Spawn + dt / M.SpawnDur);
            int idx = _act.IndexOf(a);
            if (idx >= 0)
            {
                double tgt = T * speed + idx * 2 * Math.PI / n;
                if (double.IsNaN(a.Ang) || instant) a.Ang = tgt;
                double df = (((tgt - a.Ang + Math.PI) % (2 * Math.PI)) + 2 * Math.PI) % (2 * Math.PI) - Math.PI;
                a.Ang += df * (1 - Math.Exp(-dt * M.RespaceRate));
            }
            else
            {
                if (instant) a.Leave = 1;
                a.Leave = Math.Min(1, a.Leave + dt / M.LeaveDur);
                a.Ang += dt * (speed + M.LeaveSpin * InOutCubic(a.Leave));
            }
            double rf, sc0, op0, tagO;
            if (a.Leave >= 0)
            {
                double L = a.Leave;
                rf = 1 - InOutCubic(L); sc0 = 1 - Smooth(Cl((L - 0.35) / 0.65)); op0 = 1 - Smooth(Cl((L - 0.55) / 0.45)); tagO = 1 - Smooth(Cl(L / 0.35));
            }
            else
            {
                double S = a.Spawn;
                rf = OutCubic(S); sc0 = OutQuint(Cl(S * 1.15)); op0 = Smooth(Cl(S * 1.6)); tagO = Smooth(Cl((S - 0.45) / 0.55));
            }
            double bob = Math.Sin(T * M.BobFreq + a.Pi * M.BobPhase) * M.BobAmp * rf;
            double x = CX + M.RX * rf * Math.Cos(a.Ang), y = CY + M.RY * rf * Math.Sin(a.Ang) + bob;
            double depth = (Math.Sin(a.Ang) + 1) / 2;
            double hlT = _hi == a ? 1 : 0, dmT = _hi != null && _hi != a ? 1 : 0;
            if (instant) { a.Hl = hlT; a.Dm = dmT; }
            else { a.Hl += (hlT - a.Hl) * (1 - Math.Exp(-dt * M.HoverRate)); a.Dm += (dmT - a.Dm) * (1 - Math.Exp(-dt * M.HoverRate)); }
            double scl = Math.Max(0.001, (M.DepthScale0 + M.DepthScaleRange * depth) * sc0 * (1 + M.HoverGrow * a.Hl)) * size;
            double op = (M.DepthOpacity0 + M.DepthOpacityRange * depth) * (1 - M.HoverDim * a.Dm) * op0;
            PlaceLayer(a, Math.Sin(a.Ang) > 0);
            var root = a.Sprite.Root;
            root.Offset = new Vector3((float)x, (float)y, 0);
            root.Scale = new Vector3((float)scl, (float)scl, 1);
            root.Opacity = (float)op;
            var tag = a.Tag;
            tag.Root.Offset = new Vector3((float)(x - tag.Width / 2), (float)(y + M.TagDrop * scl + (1 - tagO) * M.TagSlide), 0);
            tag.Root.Opacity = (float)(tagO * (1 - M.HoverDim * a.Dm) * (0.75 + 0.25 * depth) * op0);
            if (tagO > 0.01) tag.Marquee(dt, M.ScrollingTags);
            if (a.PendingText != null && !instant && now - a.TextAt >= M.TagDwellMs / 1000.0) ApplyText(a, a.PendingText, true, now);
            a.LineGeo.Start = new Vector2((float)CX + ShapePad, (float)CY + ShapePad);
            a.LineGeo.End = new Vector2((float)x + ShapePad, (float)y + ShapePad);
            a.LineShape.StrokeDashOffset = (float)(T * M.LineDashFlow);
            a.LineBrush.Color = WithAlpha(a.Col, (M.LineOpacity + M.LineHoverOpacity * a.Hl) * op0 * Smooth(rf));
            double p = ((T / M.PulsePeriod) + a.Pi * M.PulsePhase) % 1;
            a.PulseGeo.Center = new Vector2((float)(x + (CX - x) * p) + ShapePad, (float)(y + (CY - y) * p) + ShapePad);
            double pulseO = low ? 0 : Math.Sin(p * Math.PI) * (a.Leave >= 0 ? 1 - Cl(a.Leave * 3) : Smooth(Cl((a.Spawn - 0.7) / 0.3)));
            a.PulseBrush.Color = WithAlpha(a.Col, pulseO);
            if (a.Leave >= 1)
            {
                RemoveVisuals(a);
                var row = a.Row;
                if (instant) RemoveRow(row); else After(M.RowRemoveMs, () => RemoveRow(row));
                _agents.Remove(a);
                if (!instant) { _bumpT = 0; _bumpCol = a.Col; }
                if (_hi == a) _hi = null;
            }
        }
    }

    // ---- The expanding rings' glow --------------------------------------------------------------------------------------
    private LayerVisual? _halo;
    private ShapeVisual? _haloShapes;
    private double _glowR = 0x1D, _glowG = 0x9E, _glowB = 0x75;
    /// <summary>Half the blurred square: the glow ring at its widest (alone, swelling, large size) plus the halo and its blur.</summary>
    private static readonly double HaloR = (M.GlowR0 + M.GlowRGrow) * M.AloneScale * (1 + M.BumpAmount) * 1.25 / M.TeamScale + M.HaloWidth + 3 * M.HaloBlur;
    private CompositionColorBrush? _glowHaloBrush, _flashHaloBrush;

    /// <summary>
    /// A soft glow under the pulsing glow ring and the arrival flash: wider strokes on the same geometry, blurred as one
    /// layer, beneath the crisp 1.5 px lines. Not in performance mode.
    /// </summary>
    private void BuildHalo()
    {
        try
        {
            var shapes = _haloShapes = _c.CreateShapeVisual();
            shapes.Size = _shapes.Size;
            _glowHaloBrush = _c.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
            _flashHaloBrush = _c.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
            foreach (var (geo, brush) in new[] { (_glowGeo, _glowHaloBrush), (_flashGeo, _flashHaloBrush) })
            {
                var s = _c.CreateSpriteShape(geo);
                s.StrokeBrush = brush;
                s.StrokeThickness = (float)M.HaloWidth;
                shapes.Shapes.Add(s);
            }
            var blur = new Microsoft.Graphics.Canvas.Effects.GaussianBlurEffect
            {
                BlurAmount = (float)M.HaloBlur, BorderMode = Microsoft.Graphics.Canvas.Effects.EffectBorderMode.Soft,
                Source = new CompositionEffectSourceParameter("source"),
            };
            var layer = _c.CreateLayerVisual();
            layer.Size = new Vector2((float)(2 * HaloR));

            layer.Effect = _c.CreateEffectFactory(blur).CreateBrush();
            layer.Children.InsertAtTop(shapes);
            _scene.Children.InsertAtBottom(layer);
            _halo = layer;
        }
        catch (Exception ex) { App.LogError(new InvalidOperationException("Ring glow unavailable", ex)); _halo = null; }
    }

    // ---- Helpers ------------------------------------------------------------------------------------------------------
    /// <summary>The rows, also kept in a managed list so the frame loop never reads the XAML collection (no interop or
    /// allocation per frame).</summary>
    private readonly List<RowView> _rowList = new();

    private void AddRow(RowView row) { _rows.Children.Add(row); _rowList.Add(row); }

    private void RemoveRow(RowView row) { _rows.Children.Remove(row); _rowList.Remove(row); }

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Round(Math.Clamp(a, 0, 1) * c.A), c.R, c.G, c.B);

    private (CompositionEllipseGeometry, CompositionSpriteShape, CompositionColorBrush) MakeEllipse(Color stroke, float thickness)
    {
        var geo = _c.CreateEllipseGeometry();
        var brush = _c.CreateColorBrush(stroke);
        var shape = _c.CreateSpriteShape(geo);
        shape.StrokeBrush = brush;
        shape.StrokeThickness = thickness;
        _shapes.Shapes.Add(shape);
        return (geo, shape, brush);
    }

    private void UpdateClip(Windows.Foundation.Size size)
    {
        var v = ElementCompositionPreview.GetElementVisual(this);
        if (_clipGeo == null)
        {
            _clipGeo = _c.CreateRoundedRectangleGeometry();
            _clip = _c.CreateGeometricClip(_clipGeo);
            v.Clip = _clip;
        }
        _clipGeo.Size = new Vector2((float)size.Width, (float)size.Height);
        _clipGeo.CornerRadius = new Vector2((float)CornerRadius.TopLeft);
    }

    private void After(int ms, Action a)
    {
        if (ms <= 0) { a(); return; }
        var t = _q.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (_, _) => { t.Stop(); try { a(); } catch (Exception ex) { App.LogError(ex); } };
        t.Start();
    }

    private static TextBlock Label(string text, Color colour)
    {
        var t = new TextBlock { Text = text };
        StyleText(t, colour);
        return t;
    }

    private static void StyleText(TextBlock t, Color colour)
    {
        t.FontFamily = Theme.Font;
        t.FontSize = M.HeaderFont;
        t.Foreground = new SolidColorBrush(colour);
        t.VerticalAlignment = VerticalAlignment.Center;
        t.TextWrapping = TextWrapping.NoWrap;
    }

    /// <summary>
    /// One agent row (.ar / .ari): dot, name, "· action" (ellipsis) and timer. It opens and closes like the spec's grid
    /// rows (height 0 ↔ 21 over .55 s cubic-bezier(.22,1,.36,1), opacity .45 s ease, rising 4 px). Hover tints it at once.
    /// </summary>
    private sealed class RowView : Grid
    {
        private readonly Grid _ari = new();
        private readonly TextBlock _name = new(), _action = new(), _time = new();
        private CssTransition _frac = new(0, M.RowDur, MascotEasing.Out), _op = new(0, M.RowFadeDur, MascotEasing.Ease), _ty = new(-M.RowRise, M.RowDur, MascotEasing.Out);
        private DateTime _started;
        private static readonly SolidColorBrush HoverBrush = new(M.RowHover), Clear = new(Color.FromArgb(0, 0, 0, 0));

        public event Action<bool>? Hover;

        public RowView(Color dot)
        {
            Height = 0;
            Opacity = 0;
            VerticalAlignment = VerticalAlignment.Top;
            _ari.Height = M.RowHeight;
            _ari.VerticalAlignment = VerticalAlignment.Top;
            _ari.Padding = new Thickness(M.RowPadX, 0, M.RowPadX, 0);
            _ari.CornerRadius = new CornerRadius(M.RowRadius);
            _ari.Background = Clear;
            _ari.ColumnSpacing = M.RowGap;
            _ari.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _ari.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _ari.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _ari.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _ari.Children.Add(new Ellipse { Width = M.RowDot, Height = M.RowDot, Fill = new SolidColorBrush(dot), VerticalAlignment = VerticalAlignment.Center });
            Text(_name, M.RowText, 1);
            Text(_action, M.Muted, 2);
            _action.TextTrimming = TextTrimming.CharacterEllipsis;
            Text(_time, M.Muted, 3);
            Children.Add(_ari);
            PointerEntered += (_, _) => { _ari.Background = HoverBrush; Hover?.Invoke(true); };
            PointerExited += (_, _) => { _ari.Background = Clear; Hover?.Invoke(false); };
            PointerCanceled += (_, _) => { _ari.Background = Clear; Hover?.Invoke(false); };
        }

        private void Text(TextBlock t, Color c, int column)
        {
            t.FontFamily = Theme.Font;
            t.FontSize = M.RowFont;
            t.Foreground = new SolidColorBrush(c);
            t.VerticalAlignment = VerticalAlignment.Center;
            t.TextWrapping = TextWrapping.NoWrap;
            SetColumn(t, column);
            _ari.Children.Add(t);
        }

        public void Set(string name, string action, DateTime started)
        {
            _name.Text = name;
            _action.Text = "· " + action;
            _started = started;
            UpdateClock(DateTime.UtcNow);
        }

        public void SetName(string name) { if (_name.Text != name) _name.Text = name; }
        public void SetAction(string action) => _action.Text = "· " + action;

        public void UpdateClock(DateTime now)
        {
            int s = Math.Max(0, (int)(now - _started).TotalSeconds);
            string text = $"{s / 60}:{s % 60:00}";
            if (_time.Text != text) _time.Text = text;
        }

        public void SetIn(bool on, double now, bool instant)
        {
            _frac.Set(on ? 1 : 0, now, instant);
            _op.Set(on ? 1 : 0, now, instant);
            _ty.Set(on ? 0 : -M.RowRise, now, instant);
            IsHitTestVisible = on;
        }

        /// <summary>Applies this frame's height, opacity and rise; returns the height.</summary>
        public double Apply(double now, bool instant)
        {
            double f = instant ? _frac.Target : _frac.Value(now);
            double h = f * M.RowHeight;
            if (Math.Abs(Height - h) > 0.01) Height = h;
            double o = instant ? _op.Target : _op.Value(now);
            if (Math.Abs(Opacity - o) > 0.001) Opacity = o;
            float ty = (float)(instant ? _ty.Target : _ty.Value(now));
            if (Math.Abs(Translation.Y - ty) > 0.01) Translation = new Vector3(0, ty, 0);
            return h;
        }
    }
}
