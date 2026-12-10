using System.Globalization;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>What the strip is showing: each has its own colour and motion.</summary>
public enum ClaudeStripState { Working, Compacting, Permission, Input, Error, Done }

/// <summary>
/// One frame of the strip. <see cref="Fraction"/> is null when the session keeps no task list: the bar then shimmers and
/// the number shows the time since <see cref="Since"/> instead of a percentage.
/// </summary>
public sealed record ClaudeStripModel(ClaudeStripState State, string Text, double? Fraction, int Done, int Total,
    int Others, DateTime? Since);

/// <summary>
/// The Claude Code progress strip on the closed notch: <c>[spark] [stage line] [bar] [3/7 +1] [43%]</c>.
/// <list type="bullet">
/// <item>Pill style (Customise ▸ Progress style): a slim capsule bar, and the number in a tinted capsule like the other
/// pill indicators. Ring style: a ring around the spark is the progress, and the number is plain.</item>
/// <item>The fill is a compositor spring (it never jumps); a highlight sweeps along it while Claude works; without a task
/// list the whole track shimmers instead.</item>
/// <item>States: working (Claude orange, the spark turning and breathing), permission (amber, pulsing), input (lavender,
/// breathing), error (red, one shake), done (green: the fill flashes, a glow pulses and the spark turns into a tick).</item>
/// <item>The compact form (<c>compact: true</c>) is just the spark in its ring (Ring style) or the spark and number in a
/// tinted capsule (Pill style), for when something else has the closed notch.</item>
/// </list>
/// Everything that loops runs on the compositor and stops while the strip is hidden (<see cref="SetActive"/>) or in
/// performance mode / with animations off (<see cref="ClaudeMotion.Plain"/>).
/// </summary>
public sealed class ClaudeProgressView : Grid
{
    private readonly bool _compact;
    private readonly Compositor _c;
    // v: fill 0..1 · ind: indeterminate 0..1 · rgb: state colour · s / s2 / spin / ph: loop clocks · shim: highlight on
    // fl: done flash · gb / ga: glow base and breathing amount · gp: glow pulse · on: loops allowed
    private readonly CompositionPropertySet _p;
    private readonly CompSpring _level, _ind;

    private readonly Grid _sparkBox = new();
    private readonly Border _ringHost = new(), _glowHost = new(), _barHost = new();
    private readonly VectorIcon _tick = new(), _alert = new();
    /// <summary>The Claude logo (<see cref="ClaudeLogo"/>: Assets/claude-logo.svg or .png, else the sparkle), tinted with the state colour.</summary>
    private readonly Grid _spark = new();
    private double _logoSize;
    private readonly SolidColorBrush _stateBrush = new(ClaudeMotion.Working), _tintBrush = new(ClaudeMotion.Working);
    private readonly MarqueeText _text = new();
    private readonly TextBlock _count = new(), _others = new();
    private readonly Border _numberBox = new();
    private readonly RollingNumber _number;
    private readonly StackPanel _countPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly ShapeVisual _ring;
    private readonly ContainerVisual _bar;

    private ClaudeStripModel? _model;
    private ClaudeStripState? _shownState;
    private Color _color = ClaudeMotion.Working;
    private bool _active, _loaded;
    private ProgressStyle _style = ProgressIndicator.GlobalStyle;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _clock;

    public ClaudeProgressView(bool compact = false)
    {
        _compact = compact;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        _c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _p = _c.CreatePropertySet();
        foreach (var name in new[] { "s", "s2", "spin", "ph", "shim", "fl", "gb", "ga", "gp", "on", "rich", "pg", "tp" }) _p.InsertScalar(name, 0);
        _p.InsertVector3("rgb", Rgb(ClaudeMotion.Working));
        _level = new CompSpring(_p, "v", ClaudeMotion.Fill, 0, precision: 0.25);
        _ind = new CompSpring(_p, "ind", Motion.FadeIn, 0, precision: 0.25);
        _number = new RollingNumber(_stateBrush);
        _number.SetFontSize(ClaudeMotion.NumberSize);

        _ring = BuildRing();
        _bar = BuildBar();
        BuildGlow();
        BuildSpark();

        _text.Height = 18;
        _text.VerticalAlignment = VerticalAlignment.Center;
        _text.SetStyle(t =>
        {
            t.FontFamily = Theme.FontMedium;
            t.FontWeight = FontWeights.Medium;
            t.FontSize = ClaudeMotion.TextSize;
            t.Foreground = Theme.PrimaryText;
        });
        foreach (var t in new[] { _count, _others })
        {
            t.FontFamily = Theme.NumberFontFor(FontWeights.Medium);
            t.FontSize = Theme.FontCaption;
            t.VerticalAlignment = VerticalAlignment.Center;
            Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        }
        _count.Foreground = Theme.SecondaryText;
        _others.Foreground = Theme.TertiaryText;
        _others.Margin = new Thickness(4, 0, 0, 0);
        _countPanel.Children.Add(_count);
        _countPanel.Children.Add(_others);
        _numberBox.Child = _number;
        _numberBox.VerticalAlignment = VerticalAlignment.Center;
        _numberBox.MinWidth = 0;

        Layout();

        _clock = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(1);
        _clock.Tick += (_, _) => UpdateNumber(animate: false);
        // The percentage follows the fill spring while it moves (stops as soon as it settles).
        _countTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _countTimer.Interval = TimeSpan.FromMilliseconds(16);
        _countTimer.Tick += (_, _) => StepCount();
        _nudge = new CompSpring(_p, "nx", ClaudeMotion.Nudge, 0, precision: 10);
        Anim.VisualOf(this, translation: true).StartAnimation("Translation", Anim.Expr(_c, "Vector3(p.nx, 0, 0)", ("p", _p)));

        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            ProgressIndicator.GlobalStyleChanged += OnStyleChanged;
            ClaudeMotion.Changed += OnIntensityChanged;
            _style = ProgressIndicator.GlobalStyle;
            ApplyStyle(animate: false);
        };
        Unloaded += (_, _) =>
        {
            _loaded = false;
            ProgressIndicator.GlobalStyleChanged -= OnStyleChanged;
            ClaudeMotion.Changed -= OnIntensityChanged;
            SetActive(false);
        };
    }

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _countTimer;
    private readonly CompSpring _nudge;
    private double _countFrom, _countTo;

    private void OnIntensityChanged() => UpdateLoops();

    /// <summary>The width this view needs on the closed notch.</summary>
    public double LayoutWidth => _compact
        ? (_style == ProgressStyle.Ring ? ClaudeMotion.CompactRing : CompactPillWidth)
        : ClaudeMotion.StripWidth;

    private const double CompactPillWidth = 54;

    /// <summary>Raised when the style switch changes <see cref="LayoutWidth"/>.</summary>
    public event Action? LayoutWidthChanged;

    public ClaudeStripModel? Model => _model;

    // ---- Building -----------------------------------------------------------------------------------------------
    private void Layout()
    {
        Children.Clear();
        ColumnDefinitions.Clear();
        if (_compact)
        {
            Height = Theme.CollapsedHeight;
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            SetColumnSpan(_glowHost, 2);
            Children.Add(_glowHost);
            Children.Add(_sparkBox);
            SetColumn(_numberBox, 1);
            Children.Add(_numberBox);
            return;
        }
        Width = ClaudeMotion.StripWidth;
        Height = Theme.CollapsedHeight;
        Padding = new Thickness(Theme.S3 + 2, 0, Theme.S3 + 2, 0);
        foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto, GridLength.Auto })
            ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        // The glow spans every column, so its bloom is never cut square by the narrow first column's layout clip.
        SetColumnSpan(_glowHost, 5);
        Children.Add(_glowHost);
        Children.Add(_sparkBox);
        _text.Margin = new Thickness(ClaudeMotion.Gap, 0, ClaudeMotion.Gap, 0);
        SetColumn(_text, 1);
        Children.Add(_text);
        _barHost.Margin = new Thickness(0, 0, ClaudeMotion.Gap, 0);
        SetColumn(_barHost, 2);
        Children.Add(_barHost);
        _countPanel.Margin = new Thickness(0, 0, ClaudeMotion.Gap - 2, 0);
        SetColumn(_countPanel, 3);
        Children.Add(_countPanel);
        SetColumn(_numberBox, 4);
        Children.Add(_numberBox);
    }

    private double RingSize => _compact ? ClaudeMotion.CompactRing : ClaudeMotion.RingSize;
    private double SparkSize => _compact ? (_style == ProgressStyle.Ring ? 9 : 11) : ClaudeMotion.SparkSize;

    private ShapeVisual BuildRing()
    {
        float size = (float)RingSize, th = (float)(_compact ? ClaudeMotion.CompactThickness : ClaudeMotion.RingThickness);
        float r = (size - th) / 2;
        var shapes = _c.CreateShapeVisual();
        shapes.Size = new Vector2(size);
        shapes.CenterPoint = new Vector3(size / 2, size / 2, 0);
        var track = _c.CreateEllipseGeometry();
        var arc = _c.CreateEllipseGeometry();
        foreach (var g in new[] { track, arc }) { g.Center = new Vector2(size / 2); g.Radius = new Vector2(r); }
        var trackShape = _c.CreateSpriteShape(track);
        trackShape.StrokeBrush = _c.CreateColorBrush(Theme.TrackColor);
        trackShape.StrokeThickness = th;
        var arcShape = _c.CreateSpriteShape(arc);
        arcShape.StrokeBrush = StateBrush();
        arcShape.StrokeThickness = th;
        arcShape.StrokeStartCap = arcShape.StrokeEndCap = CompositionStrokeCap.Round;
        shapes.Shapes.Add(trackShape);
        shapes.Shapes.Add(arcShape);
        // Determinate: the arc is the fill. Indeterminate: a third of the ring, spinning.
        arc.StartAnimation("TrimEnd", Anim.Expr(_c, "Clamp(Lerp(Clamp(p.v, 0, 1), 0.3, Clamp(p.ind, 0, 1)), 0, 1)", ("p", _p)));
        shapes.StartAnimation("RotationAngleInDegrees", Anim.Expr(_c, "-90 + Clamp(p.ind, 0, 1) * p.spin * 360", ("p", _p)));
        _ringHost.Width = _ringHost.Height = size;
        ElementCompositionPreview.SetElementChildVisual(_ringHost, shapes);
        return shapes;
    }

    private ContainerVisual BuildBar()
    {
        float w = (float)ClaudeMotion.BarWidth, h = (float)ClaudeMotion.BarHeight, sw = 28;
        _barHost.Width = w;
        _barHost.Height = h;
        _barHost.VerticalAlignment = VerticalAlignment.Center;
        var bar = _c.CreateContainerVisual();
        bar.Size = new Vector2(w, h);
        var geo = _c.CreateRoundedRectangleGeometry();
        geo.Size = new Vector2(w, h);
        geo.CornerRadius = new Vector2(h / 2);
        bar.Clip = _c.CreateGeometricClip(geo);

        var track = _c.CreateSpriteVisual();
        track.RelativeSizeAdjustment = Vector2.One;
        track.Brush = _c.CreateColorBrush(Theme.TrackColor);
        bar.Children.InsertAtTop(track);

        // The fill: a full-length rounded bar slid into place (never a width change, so its end stays round).
        var fillGeo = _c.CreateRoundedRectangleGeometry();
        fillGeo.Size = new Vector2(w, h);
        fillGeo.CornerRadius = new Vector2(h / 2);
        var fill = _c.CreateSpriteVisual();
        fill.Size = new Vector2(w, h);
        fill.Brush = StateBrush();
        fill.Clip = _c.CreateGeometricClip(fillGeo);
        var move = Anim.Expr(_c, "Vector3((Clamp(p.v, 0, 1) - 1) * W, 0, 0)", ("p", _p));
        move.SetScalarParameter("W", w);
        fill.StartAnimation("Offset", move);
        fill.StartAnimation("Opacity", Anim.Expr(_c, "1 - Clamp(p.ind, 0, 1)", ("p", _p)));
        bar.Children.InsertAtTop(fill);

        // The highlight sweeping the filled part (inside the fill, so it's clipped to it): a soft five-stop band.
        var shimmer = _c.CreateSpriteVisual();
        shimmer.Size = new Vector2(sw, h);
        shimmer.Brush = SoftHighlight(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
        var sweep = Anim.Expr(_c, "Vector3(W * (1 - Clamp(p.v, 0, 1)) + (W * Clamp(p.v, 0, 1) + SW) * p.s - SW, 0, 0)", ("p", _p));
        sweep.SetScalarParameter("W", w);
        sweep.SetScalarParameter("SW", sw);
        shimmer.StartAnimation("Offset", sweep);
        shimmer.StartAnimation("Opacity", Anim.Expr(_c, "p.shim", ("p", _p)));
        fill.Children.InsertAtTop(shimmer);

        // The done flash: white over the fill.
        var flash = _c.CreateSpriteVisual();
        flash.RelativeSizeAdjustment = Vector2.One;
        flash.Brush = _c.CreateColorBrush(Colors.White);
        flash.StartAnimation("Opacity", Anim.Expr(_c, "p.fl", ("p", _p)));
        fill.Children.InsertAtTop(flash);

        // Indeterminate: a soft band of the state colour gliding across the whole track.
        var band = _c.CreateSpriteVisual();
        band.Size = new Vector2(w * 0.45f, h);
        band.Brush = Highlight(_color, fromState: true);
        var bandMove = Anim.Expr(_c, "Vector3((p.s2 * 1.45 - 0.45) * W, 0, 0)", ("p", _p));
        bandMove.SetScalarParameter("W", w);
        band.StartAnimation("Offset", bandMove);
        band.StartAnimation("Opacity", Anim.Expr(_c, "Clamp(p.ind, 0, 1)", ("p", _p)));
        bar.Children.InsertAtTop(band);

        // A soft glow riding the fill's leading edge (outside the bar's clip, so it can spill a little past the bar).
        // Only with the richer intensities, and never at 0 % / 100 % or while indeterminate.
        var root = _c.CreateContainerVisual();
        root.Size = new Vector2(w, h);
        root.Children.InsertAtTop(bar);
        float hg = (float)ClaudeMotion.HeadGlowSize;
        var head = _c.CreateSpriteVisual();
        head.Size = new Vector2(hg);
        var hb = _c.CreateRadialGradientBrush();
        var hi = _c.CreateColorGradientStop(0, _color);
        var ho = _c.CreateColorGradientStop(1, Color.FromArgb(0, _color.R, _color.G, _color.B));
        hi.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(255, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
        ho.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(0, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
        hb.ColorStops.Add(hi);
        hb.ColorStops.Add(ho);
        head.Brush = hb;
        var headMove = Anim.Expr(_c, "Vector3(Clamp(p.v, 0, 1) * W - HG / 2, (H - HG) / 2, 0)", ("p", _p));
        headMove.SetScalarParameter("W", w);
        headMove.SetScalarParameter("H", h);
        headMove.SetScalarParameter("HG", hg);
        head.StartAnimation("Offset", headMove);
        head.StartAnimation("Opacity", Anim.Expr(_c,
            $"p.rich * {Anim.F(ClaudeMotion.HeadGlowOpacity)} * (1 - Clamp(p.ind, 0, 1)) * {Anim.Ramp(0.02, 0.08, "p.v")} * (1 - {Anim.Ramp(0.96, 1, "p.v")})", ("p", _p)));
        root.Children.InsertAtTop(head);

        ElementCompositionPreview.SetElementChildVisual(_barHost, root);
        return bar;
    }

    /// <summary>A soft horizontal band (transparent → colour → transparent with eased shoulders): the shimmer.</summary>
    private CompositionLinearGradientBrush SoftHighlight(Color color)
    {
        var b = _c.CreateLinearGradientBrush();
        b.StartPoint = new Vector2(0, 0.5f);
        b.EndPoint = new Vector2(1, 0.5f);
        foreach (var (at, a) in new[] { (0f, 0.0), (0.28f, 0.35), (0.5f, 1.0), (0.72f, 0.35), (1f, 0.0) })
            b.ColorStops.Add(_c.CreateColorGradientStop(at, Color.FromArgb((byte)(color.A * a), color.R, color.G, color.B)));
        return b;
    }

    private void BuildGlow()
    {
        double size = _compact ? 30 : Theme.ActivityGlowSize;
        // The host is twice as wide as the glow, with the glow centred in it: the done bloom scales the glow up ~1.8×
        // and anything past the host's own bounds is cut off square.
        double pad = size / 2;
        _glowHost.Width = size + 2 * pad;
        _glowHost.Height = size;
        double over = (size - RingSize) / 2 + pad;
        _glowHost.Margin = new Thickness(-over, 0, 0, 0);
        _glowHost.HorizontalAlignment = HorizontalAlignment.Left;
        _glowHost.VerticalAlignment = VerticalAlignment.Center;
        _glowHost.IsHitTestVisible = false;
        var glow = _c.CreateSpriteVisual();
        glow.Size = new Vector2((float)size);
        var brush = _c.CreateRadialGradientBrush();
        var inner = _c.CreateColorGradientStop(0, _color);
        var outer = _c.CreateColorGradientStop(1, Color.FromArgb(0, _color.R, _color.G, _color.B));
        inner.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(150, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
        outer.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(0, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
        brush.ColorStops.Add(inner);
        brush.ColorStops.Add(outer);
        glow.Brush = brush;
        glow.CenterPoint = new Vector3((float)size / 2, (float)size / 2, 0);
        glow.StartAnimation("Opacity", Anim.Expr(_c, $"Clamp(p.gb + p.ga * p.on * {ProgressAmbient.Breath("p.ph")} + p.gp, 0, 1)", ("p", _p)));
        glow.StartAnimation("Scale", Anim.Expr(_c, "Vector3(1 + p.gp * 0.8, 1 + p.gp * 0.8, 1)", ("p", _p)));

        // The ping: a soft ring of the state colour that spreads out and fades once when the strip starts asking for the
        // person (permission, a question, an error). "pg" runs 0 → 1 once; at 0 the ring is invisible.
        var ring = _c.CreateSpriteVisual();
        ring.Size = new Vector2((float)size);
        ring.CenterPoint = glow.CenterPoint;
        var rb = _c.CreateRadialGradientBrush();
        foreach (var (at, a) in new[] { (0f, 0), (0.5f, 0), (0.72f, 170), (0.86f, 60), (1f, 0) })
        {
            var stop = _c.CreateColorGradientStop(at, Color.FromArgb((byte)a, _color.R, _color.G, _color.B));
            stop.StartAnimation("Color", Anim.Expr(_c, $"ColorRGB({a}, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
            rb.ColorStops.Add(stop);
        }
        ring.Brush = rb;
        ring.StartAnimation("Scale", Anim.Expr(_c, "Vector3(0.45 + p.pg * 0.75, 0.45 + p.pg * 0.75, 1)", ("p", _p)));
        ring.StartAnimation("Opacity", Anim.Expr(_c, "p.pg > 0.001 ? (1 - p.pg) * Min(1, p.pg * 6) : 0", ("p", _p)));

        glow.Offset = ring.Offset = new Vector3((float)pad, 0, 0);
        var host = _c.CreateContainerVisual();
        host.Size = new Vector2((float)(size + 2 * pad), (float)size);
        host.Children.InsertAtTop(glow);
        host.Children.InsertAtTop(ring);
        ElementCompositionPreview.SetElementChildVisual(_glowHost, host);
    }

    /// <summary>The done moment's particles fly from here (the spark box's own child visual, not clipped by it).</summary>
    private readonly Canvas _fxHost = new() { IsHitTestVisible = false };
    private ContainerVisual? _fx;

    private void BuildSpark()
    {
        double size = RingSize;
        _sparkBox.Width = _sparkBox.Height = size;
        _sparkBox.VerticalAlignment = VerticalAlignment.Center;
        _sparkBox.HorizontalAlignment = HorizontalAlignment.Left;
        _sparkBox.Children.Add(_ringHost);
        _spark.HorizontalAlignment = HorizontalAlignment.Center;
        _spark.VerticalAlignment = VerticalAlignment.Center;
        _spark.IsHitTestVisible = false;
        _sparkBox.Children.Add(_spark);
        foreach (var icon in new[] { _tick, _alert })
        {
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Foreground = _stateBrush;
            _sparkBox.Children.Add(icon);
        }
        SizeIcons();
        _tick.Data = Icons.Check;
        _alert.Data = Icons.Alert;
        Anim.VisualOf(_tick).Opacity = 0;
        Anim.VisualOf(_alert).Opacity = 0;

        // The spark turns slowly and breathes while working ("spin" / "ph" clocks; both stop when not needed).
        _p.InsertScalar("turn", 0);
        _p.InsertScalar("br", 0); // breathing amount for the spark
        _sparkShown = new CompSpring(_p, "ss", ClaudeMotion.Morph, 1);
        _tickShown = new CompSpring(_p, "ts", ClaudeMotion.Morph, 0);
        _alertShown = new CompSpring(_p, "al", ClaudeMotion.Morph, 0);
        var sv = Anim.VisualOf(_spark);
        // It also turns a little (45°) as it shrinks away, so it morphs into the next glyph rather than just fading.
        sv.StartAnimation("RotationAngleInDegrees", Anim.Expr(_c, "p.on * p.turn * 360 + (1 - Clamp(p.ss, 0, 1)) * 45", ("p", _p)));
        string breath = ProgressAmbient.Breath("p.ph");
        // The spark shrinks away when it hands over to the tick or an alert, and breathes while working.
        sv.StartAnimation("Scale", Anim.Expr(_c, $"Vector3(p.ss * (1 + p.br * p.on * 0.12 * {breath}), p.ss * (1 + p.br * p.on * 0.12 * {breath}), 1)", ("p", _p)));
        sv.StartAnimation("Opacity", Anim.Expr(_c, "Clamp(p.ss, 0, 1)", ("p", _p)));
        var tv = Anim.VisualOf(_tick);
        tv.StartAnimation("Opacity", Anim.Expr(_c, "Clamp(p.ts, 0, 1)", ("p", _p)));
        // "tp": a small pop as the tick finishes drawing (0 → 1 → 0 once).
        tv.StartAnimation("Scale", Anim.Expr(_c, "Vector3(0.4 + 0.6 * p.ts + 0.22 * p.tp, 0.4 + 0.6 * p.ts + 0.22 * p.tp, 1)", ("p", _p)));
        // The tick draws itself in from the left (an inset clip opening up).
        _tickClip = _c.CreateInsetClip();
        tv.Clip = _tickClip;
        var av = Anim.VisualOf(_alert);
        av.StartAnimation("Opacity", Anim.Expr(_c, "Clamp(p.al, 0, 1)", ("p", _p)));
        av.StartAnimation("Scale", Anim.Expr(_c, "Vector3(0.5 + 0.5 * p.al, 0.5 + 0.5 * p.al, 1)", ("p", _p)));

        _fxHost.Width = _fxHost.Height = size;
        _sparkBox.Children.Add(_fxHost);
        _fx = _c.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(_fxHost, _fx);
    }

    private CompSpring _sparkShown = null!, _tickShown = null!, _alertShown = null!;
    private InsetClip _tickClip = null!;

    private void SizeIcons()
    {
        // The logo is built at its size (its path is scaled into the box), so a new size builds it again.
        if (_logoSize != SparkSize)
        {
            _logoSize = SparkSize;
            _spark.Width = _spark.Height = SparkSize;
            _spark.Children.Clear();
            _spark.Children.Add(new ClaudeLogo(SparkSize, _stateBrush));
        }
        _tick.Size = SparkSize;
        _alert.Size = SparkSize;
        foreach (var icon in new FrameworkElement[] { _spark, _tick, _alert })
        {
            var v = Anim.VisualOf(icon);
            v.CenterPoint = new Vector3((float)SparkSize / 2, (float)SparkSize / 2, 0);
        }
    }

    private CompositionColorBrush StateBrush()
    {
        var b = _c.CreateColorBrush(_color);
        b.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(255, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
        return b;
    }

    /// <summary>A horizontal transparent → colour → transparent band (the shimmer and the indeterminate sweep).</summary>
    private CompositionLinearGradientBrush Highlight(Color color, bool fromState = false)
    {
        var b = _c.CreateLinearGradientBrush();
        b.StartPoint = new Vector2(0, 0.5f);
        b.EndPoint = new Vector2(1, 0.5f);
        var clear = _c.CreateColorGradientStop(0, Color.FromArgb(0, color.R, color.G, color.B));
        var mid = _c.CreateColorGradientStop(0.5f, color);
        var end = _c.CreateColorGradientStop(1, Color.FromArgb(0, color.R, color.G, color.B));
        if (fromState)
        {
            mid.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(255, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
            clear.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(0, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
            end.StartAnimation("Color", Anim.Expr(_c, "ColorRGB(0, p.rgb.X, p.rgb.Y, p.rgb.Z)", ("p", _p)));
        }
        b.ColorStops.Add(clear);
        b.ColorStops.Add(mid);
        b.ColorStops.Add(end);
        return b;
    }

    // ---- Style (Ring / Pill) ------------------------------------------------------------------------------------
    private void OnStyleChanged(bool animate)
    {
        if (ProgressIndicator.GlobalStyle == _style) return;
        _style = ProgressIndicator.GlobalStyle;
        ApplyStyle(animate);
        LayoutWidthChanged?.Invoke();
    }

    private void ApplyStyle(bool animate)
    {
        bool ring = _style == ProgressStyle.Ring;
        _ringHost.Visibility = ring ? Visibility.Visible : Visibility.Collapsed;
        _barHost.Visibility = ring || _compact ? Visibility.Collapsed : Visibility.Visible;
        // Pill: the number sits in a capsule tinted with the state colour, like the battery and usage pills.
        _tintBrush.Opacity = ring ? 0 : ProgressPalette.Pill.TintOpacity;
        _numberBox.Background = ring ? null : _tintBrush;
        _numberBox.Padding = ring ? new Thickness(0) : new Thickness(7, 2, 7, 2);
        _numberBox.CornerRadius = new CornerRadius(10);
        if (_compact)
        {
            // Compact Ring: the spark in its ring, no number (like the battery ring). Compact Pill: one capsule holding the
            // spark and the number.
            _numberBox.Visibility = ring ? Visibility.Collapsed : Visibility.Visible;
            _sparkBox.Width = ring ? RingSize : SparkSize + 4;
            _sparkBox.Margin = ring ? new Thickness(0) : new Thickness(6, 0, 0, 0);
            Background = null;
            Width = LayoutWidth;
            if (!ring)
            {
                _numberBox.Background = null;
                _numberBox.Padding = new Thickness(2, 0, 7, 0);
                CornerRadius = new CornerRadius(10);
                Height = 20;
                Background = _tintBrush;
            }
            else { Height = Theme.CollapsedHeight; CornerRadius = new CornerRadius(0); }
            SizeIcons();
        }
        if (animate && !ClaudeMotion.Plain)
        {
            var v = Anim.VisualOf(this);
            Anim.SpringTo(v, "Opacity", 0.3, 1, Motion.Reveal);
        }
    }

    // ---- Updates ------------------------------------------------------------------------------------------------
    /// <summary>Shows <paramref name="m"/>. A change of state recolours and replays that state's motion.</summary>
    public void Apply(ClaudeStripModel m, bool animate = true)
    {
        var prev = _model;
        _model = m;
        animate &= _loaded;
        bool stateChanged = prev is null || prev.State != m.State;
        bool hasList = m.Fraction is not null;

        _text.Text = m.Text;
        _count.Text = hasList ? $"{m.Done}/{m.Total}" : "";
        _others.Text = m.Others > 0 ? $"+{m.Others}" : "";
        _countPanel.Visibility = hasList || m.Others > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Done without a list: the shimmer settles into a full bar.
        double target = m.State == ClaudeStripState.Done ? 1 : m.Fraction ?? 0;
        bool indeterminate = !hasList && m.State != ClaudeStripState.Done;
        if (animate) { _level.SetTarget(target, ClaudeMotion.Fill); _ind.SetTarget(indeterminate ? 1 : 0, Motion.FadeIn); }
        else { _level.Snap(target); _ind.Snap(indeterminate ? 1 : 0); }

        if (stateChanged) EnterState(m.State, prev?.State, animate);
        UpdateNumber(animate);
        UpdateClock();
        UpdateLoops();
    }

    private void UpdateNumber(bool animate)
    {
        if (_model is not { } m) return;
        string text;
        double? pct = m.Fraction is { } f ? Math.Clamp(m.State == ClaudeStripState.Done ? 1 : f, 0, 1) : null;
        if (pct is { } p) text = Percent(p);
        else if (m.Since is { } since) text = Elapsed(DateTime.UtcNow - since);
        else text = "";
        _numberBox.Visibility = text.Length == 0 || _compact && _style == ProgressStyle.Ring ? Visibility.Collapsed : Visibility.Visible;

        // A percentage counts along with the fill spring (the number and the bar always agree, and retarget together).
        if (pct is { } to && animate && !ClaudeMotion.Plain && _active && _number.Text.EndsWith('%'))
        {
            if (Math.Abs(to - _countTo) < 0.0001 && _countTimer.IsRunning) return;
            _countFrom = Math.Clamp(_level.Value, 0, 1);
            _countTo = to;
            if (Percent(_countFrom) == text) { _countTimer.Stop(); _number.SetText(text, 0, true); return; }
            if (!_countTimer.IsRunning) _countTimer.Start();
            return;
        }
        _countTimer.Stop();
        _countTo = pct ?? 0;
        _number.SetText(text, 0, ClaudeMotion.Plain);
    }

    private static string Percent(double f) => Math.Round(Math.Clamp(f, 0, 1) * 100).ToString(CultureInfo.CurrentCulture) + "%";

    /// <summary>One count-up frame: the fill's live value, held between the old and new number (the fill's small overshoot
    /// never shows as 61 % → 60 %).</summary>
    private void StepCount()
    {
        double v = _level.Value;
        double lo = Math.Min(_countFrom, _countTo), hi = Math.Max(_countFrom, _countTo);
        bool done = _level.IsSettled || !_active;
        string text = Percent(done ? _countTo : Math.Clamp(v, lo, hi));
        _number.SetText(text, 0, true);
        if (done) _countTimer.Stop();
    }

    internal static string Elapsed(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    private void UpdateClock()
    {
        bool tick = _active && _model is { Fraction: null, Since: not null } m && m.State is not ClaudeStripState.Done and not ClaudeStripState.Error;
        if (tick && !_clock.IsRunning) _clock.Start();
        else if (!tick && _clock.IsRunning) _clock.Stop();
    }

    private void EnterState(ClaudeStripState state, ClaudeStripState? from, bool animate)
    {
        _shownState = state;
        var color = state switch
        {
            ClaudeStripState.Permission => ClaudeMotion.Permission,
            ClaudeStripState.Input => ClaudeMotion.Input,
            ClaudeStripState.Error => ClaudeMotion.Error,
            ClaudeStripState.Done => ClaudeMotion.Done,
            _ => ClaudeMotion.Working,
        };
        SetColor(color, animate);

        // The glyph: the spark while working, a tick when done, an alert / key / bell when it needs attention.
        string? glyph = state switch
        {
            ClaudeStripState.Permission => Icons.Key,
            ClaudeStripState.Input => Icons.Bell,
            ClaudeStripState.Error => Icons.Alert,
            _ => null,
        };
        if (glyph != null) _alert.Data = glyph;
        bool spark = state is ClaudeStripState.Working or ClaudeStripState.Compacting;
        Morph(_sparkShown, spark ? 1 : 0, animate);
        Morph(_alertShown, glyph != null ? 1 : 0, animate);
        Morph(_tickShown, state == ClaudeStripState.Done ? 1 : 0, animate);

        if (state == ClaudeStripState.Done) PlayDone(animate);
        else { _tickClip.StopAnimation("RightInset"); _tickClip.RightInset = (float)SparkSize; }
        if (state == ClaudeStripState.Error && from is not null && animate) Nudge();
        // Asking for the person: one soft ring spreads from the glyph before the steady pulse.
        if (state is ClaudeStripState.Permission or ClaudeStripState.Input or ClaudeStripState.Error && from is not null && animate && ClaudeMotion.Rich)
            Ping();
    }

    private void Ping()
    {
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, 0);
        a.InsertKeyFrame(1, 1, _c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.7f), new Vector2(0.3f, 1)));
        a.Duration = TimeSpan.FromSeconds(ClaudeMotion.Seconds(ClaudeMotion.PingMs / 1000.0));
        a.DelayTime = TimeSpan.FromMilliseconds(80); // as the glyph lands
        var batch = _c.CreateScopedBatch(CompositionBatchTypes.Animation);
        _p.StartAnimation("pg", a);
        batch.End();
        batch.Completed += (_, _) => _p.InsertScalar("pg", 0);
    }

    private void Morph(CompSpring spring, double target, bool animate)
    {
        if (animate && !ClaudeMotion.Plain) spring.SetTarget(target, ClaudeMotion.Morph);
        else spring.Snap(target);
    }

    private void SetColor(Color color, bool animate)
    {
        _color = color;
        var rgb = Rgb(color);
        if (!animate || ClaudeMotion.Plain)
        {
            _p.StopAnimation("rgb");
            _p.InsertVector3("rgb", rgb);
            _stateBrush.Color = color;
            _tintBrush.Color = color;
            return;
        }
        // Both start from wherever the colour is now (a change mid-change carries on) and use the same curve as the XAML
        // brushes (CubicEase out), so the glow, fill, glyph and number tint stay in step.
        var a = _c.CreateVector3KeyFrameAnimation();
        a.InsertKeyFrame(1, rgb, _c.CreateCubicBezierEasingFunction(new Vector2(0.215f, 0.61f), new Vector2(0.355f, 1)));
        a.Duration = TimeSpan.FromMilliseconds(ClaudeMotion.ColorMs);
        _p.StartAnimation("rgb", a);
        AnimateBrush(_stateBrush, color);
        AnimateBrush(_tintBrush, color);
    }

    private static void AnimateBrush(SolidColorBrush brush, Color to)
    {
        var anim = new ColorAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(ClaudeMotion.ColorMs),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(anim, brush);
        Storyboard.SetTargetProperty(anim, "Color");
        var sb = new Storyboard();
        sb.Children.Add(anim);
        sb.Begin();
    }

    /// <summary>The completion moment: fill flash, glow pulse, the tick drawing itself in.</summary>
    private void PlayDone(bool animate)
    {
        if (!animate || ClaudeMotion.Plain)
        {
            _tickClip.RightInset = 0;
            return;
        }
        var ease = _c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0), new Vector2(0.2f, 1));
        var flash = _c.CreateScalarKeyFrameAnimation();
        flash.InsertKeyFrame(0, 0);
        flash.InsertKeyFrame(0.22f, 0.85f, ease);
        flash.InsertKeyFrame(1, 0, ease);
        flash.Duration = TimeSpan.FromMilliseconds(ClaudeMotion.FlashMs);
        flash.DelayTime = TimeSpan.FromMilliseconds(220); // once the fill has reached the end
        _p.StartAnimation("fl", flash);

        // The glow blooms (bigger and softer at the richer intensities) as the fill flashes.
        bool rich = ClaudeMotion.Rich;
        var pulse = _c.CreateScalarKeyFrameAnimation();
        pulse.InsertKeyFrame(0, 0);
        pulse.InsertKeyFrame(0.3f, (float)((rich ? 1.0 : 0.9) * ClaudeMotion.GlowScale), ease);
        pulse.InsertKeyFrame(1, 0, ease);
        pulse.Duration = TimeSpan.FromMilliseconds(ClaudeMotion.FlashMs * (rich ? 1.6 : 2));
        pulse.DelayTime = TimeSpan.FromMilliseconds(220);
        _p.StartAnimation("gp", pulse);

        var draw = _c.CreateScalarKeyFrameAnimation();
        draw.InsertKeyFrame(0, (float)SparkSize);
        draw.InsertKeyFrame(1, 0, ease);
        draw.Duration = TimeSpan.FromMilliseconds(320);
        draw.DelayTime = TimeSpan.FromMilliseconds(140);
        _tickClip.StartAnimation("RightInset", draw);
        if (!rich) return;

        // The tick pops a little as it finishes drawing, and a few tiny dots of the done colour fly out from it.
        var pop = _c.CreateScalarKeyFrameAnimation();
        pop.InsertKeyFrame(0, 0);
        pop.InsertKeyFrame(0.4f, 1, ease);
        pop.InsertKeyFrame(1, 0, ease);
        pop.Duration = TimeSpan.FromMilliseconds(360);
        pop.DelayTime = TimeSpan.FromMilliseconds(380);
        _p.StartAnimation("tp", pop);
        if (!_compact && _fx != null)
        {
            float mid = (float)RingSize / 2;
            ClaudeEffects.Burst(_fx, new Vector2(mid, mid), ClaudeMotion.Done, ClaudeMotion.ParticleCount, delayMs: 300);
        }
    }

    /// <summary>An error: one gentle sideways nudge (a spring impulse, ±2 px), no rattle.</summary>
    private void Nudge()
    {
        if (ClaudeMotion.Plain) return;
        _nudge.Impulse(ClaudeMotion.Intensity == ClaudeIntensity.Subtle ? ClaudeMotion.NudgeImpulse * 0.6 : ClaudeMotion.NudgeImpulse);
    }

    // ---- Loops --------------------------------------------------------------------------------------------------
    /// <summary>The strip is on screen (start the loops) or not (stop them all).</summary>
    public void SetActive(bool active)
    {
        if (_active == active) return;
        _active = active;
        UpdateLoops();
        UpdateClock();
        if (active) UpdateNumber(animate: false);
    }

    private void UpdateLoops()
    {
        var state = _shownState ?? ClaudeStripState.Working;
        bool run = _active && !ClaudeMotion.Plain && ProgressAmbient.Running;
        bool working = state is ClaudeStripState.Working or ClaudeStripState.Compacting;
        bool indeterminate = _model is { Fraction: null } && state != ClaudeStripState.Done;
        _p.InsertScalar("on", run ? 1 : 0);

        // Glow: low and steady while working; amber pulse for permission; a slow soft breath for input.
        (double gb, double ga, double period) = state switch
        {
            ClaudeStripState.Permission => (0.25, 0.65, ClaudeMotion.PermissionPulse),
            ClaudeStripState.Input => (0.12, 0.45, ClaudeMotion.InputBreath),
            ClaudeStripState.Error => (0.4, 0.0, 1.0),
            ClaudeStripState.Done => (0.3, 0.0, 1.0),
            _ => (0.16, 0.12, ClaudeMotion.SparkBreathPeriod),
        };
        if (!run && ga > 0) gb += ga * 0.5; // no breathing: sit in the middle
        _p.InsertScalar("gb", (float)gb);
        _p.InsertScalar("ga", (float)ga);
        _p.InsertScalar("br", working ? 1 : 0);
        bool shimmer = run && working && !indeterminate && ClaudeMotion.ShimmerEnabled;
        _p.InsertScalar("shim", shimmer ? 1 : 0);
        _p.InsertScalar("rich", ClaudeMotion.Rich ? 1 : 0);

        Loop("ph", run && ga > 0 || run && working, ClaudeMotion.Seconds(period), _phPeriod, v => _phPeriod = v);
        Loop("turn", run && working, ClaudeMotion.Seconds(ClaudeMotion.SparkTurnPeriod), _turnPeriod, v => _turnPeriod = v);
        SetShimmer(shimmer);
        Loop("s2", _active && indeterminate && Anim.Enabled, ClaudeMotion.Seconds(Motion.ShimmerPeriod * 1.2), _s2Period, v => _s2Period = v, eased: true);
        Loop("spin", _active && indeterminate && Anim.Enabled, ClaudeMotion.Seconds(1.1), _spinPeriod, v => _spinPeriod = v);
        if (!_active || !indeterminate || !Anim.Enabled) _p.InsertScalar("s2", 0.35f); // a still band, centred
    }

    private double _phPeriod, _turnPeriod, _s2Period, _spinPeriod;
    private bool _shimmering;
    private int _shimmerGen;

    /// <summary>
    /// The shimmer runs as single passes (a sweep, then a short rest), each started when the last one ends, so every pass
    /// can take its own speed: it quickens as the list nears the end. Stopping just doesn't start the next pass.
    /// </summary>
    private void SetShimmer(bool on)
    {
        if (on == _shimmering) return;
        _shimmering = on;
        _shimmerGen++;
        if (on) ShimmerPass(_shimmerGen);
        else { _p.StopAnimation("s"); _p.InsertScalar("s", 0); }
    }

    private void ShimmerPass(int gen)
    {
        if (gen != _shimmerGen || !_shimmering) return;
        double f = Math.Clamp(_level.Target, 0, 1);
        double near = Math.Clamp((f - 0.75) / 0.25, 0, 1);
        near = near * near * (3 - 2 * near);
        double sweep = ClaudeMotion.Seconds(ClaudeMotion.ShimmerPeriod + (ClaudeMotion.ShimmerPeriodNearDone - ClaudeMotion.ShimmerPeriod) * near);
        double rest = ClaudeMotion.Seconds(ClaudeMotion.ShimmerRest * (1 - 0.4 * near));
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, 0);
        a.InsertKeyFrame((float)(sweep / (sweep + rest)), 1, _c.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1)));
        a.InsertKeyFrame(1, 1);
        a.Duration = TimeSpan.FromSeconds(sweep + rest);
        var batch = _c.CreateScopedBatch(CompositionBatchTypes.Animation);
        _p.StartAnimation("s", a);
        batch.End();
        batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() => ShimmerPass(gen));
    }

    /// <summary>Starts (with this period) or stops a 0 → 1 loop on <paramref name="name"/>, only when that changes.</summary>
    private void Loop(string name, bool on, double seconds, double current, Action<double> setCurrent, bool eased = false)
    {
        double want = on ? seconds : 0;
        if (Math.Abs(want - current) < 0.001) return;
        setCurrent(want);
        if (!on)
        {
            _p.StopAnimation(name);
            _p.InsertScalar(name, 0);
            return;
        }
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, 0);
        CompositionEasingFunction e = eased
            ? _c.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0), new Vector2(0.55f, 1))
            : _c.CreateLinearEasingFunction();
        a.InsertKeyFrame(1, 1, e);
        a.Duration = TimeSpan.FromSeconds(seconds);
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        _p.StartAnimation(name, a);
    }

    private static Vector3 Rgb(Color c) => new(c.R, c.G, c.B);
}
