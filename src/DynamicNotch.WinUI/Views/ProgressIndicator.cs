using System.Globalization;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using PT = DynamicNotch.Design.ProgressPalette.Pill;

namespace DynamicNotch.Views;

/// <summary>Settings ▸ Customisation ▸ Progress style.</summary>
public enum ProgressStyle { Ring, Pill }

/// <summary>Which colour scheme a value uses (see <see cref="ProgressPalette"/>).</summary>
public enum ProgressScheme { Battery, Usage }

/// <summary>
/// The one progress indicator used everywhere a percentage is shown: the notch's battery (closed and open), the Claude
/// usage indicators (closed, open and the Claude Usage page), the connected devices and the Bluetooth list, and anything
/// that comes later (the phone's battery). Every instance follows <see cref="GlobalStyle"/> (Settings ▸ Customisation ▸
/// Progress style), live, cross-fading between the two looks.
/// <list type="bullet">
/// <item><b>Ring</b>: a thin donut filling clockwise from 12 o'clock, the % in the middle (or beside it when a device
/// glyph sits in the middle). Hover: a tooltip card.</item>
/// <item><b>Pill</b> (<see cref="ProgressPill"/>): a capsule tinted with the status colour, the % in that colour, a label
/// or glyph before it. Hover: the capsule widens inline to show a detail (<see cref="DetailProvider"/>).</item>
/// </list>
/// Pressing scales it to 0.94 and springs back when it has an action (<see cref="Invoked"/>). Every size, opacity, timing
/// and threshold lives in <see cref="ProgressPalette"/>.
/// </summary>
public sealed class ProgressIndicator : Grid
{
    // ---- The shared style ------------------------------------------------------------------------------------
    /// <summary>The style every indicator shows (ThemeService sets it from the settings).</summary>
    public static ProgressStyle GlobalStyle { get; private set; } = ProgressStyle.Ring;

    /// <summary>Raised after <see cref="GlobalStyle"/> or <see cref="ColorBlindGlyphs"/> changed (argument: animate).
    /// Indicators re-style themselves; layouts that size around indicators (the closed notch, the devices row) re-measure.</summary>
    public static event Action<bool>? GlobalStyleChanged;

    public static void SetGlobalStyle(ProgressStyle style, bool animate)
    {
        if (style == GlobalStyle) return;
        GlobalStyle = style;
        GlobalStyleChanged?.Invoke(animate);
    }

    public static ProgressStyle ParseStyle(string? s) => s == "pill" ? ProgressStyle.Pill : ProgressStyle.Ring;

    /// <summary>Settings ▸ Colour-blind friendly: a tiny glyph before the number at amber (•) and red (!) levels.</summary>
    public static bool ColorBlindGlyphs { get; private set; }

    public static void SetColorBlindGlyphs(bool on, bool animate)
    {
        if (on == ColorBlindGlyphs) return;
        ColorBlindGlyphs = on;
        GlobalStyleChanged?.Invoke(animate);
    }

    // ---- Geometry (all proportional to the ring size, so a small and a large indicator are exact scales of each other:
    //      the shared-element flights between the closed and the open notch then hand over without a visible change) ----
    private const double SmallRingMax = 30;            // above this the ring shows "82%" (a big gauge), below just "82"
    private static double RingFont(double size, int digits) =>
        size > SmallRingMax ? size * 0.26 : size * (Theme.RingNumberFontSize / Theme.NotchRingSize) * (digits >= 3 ? 0.82 : 1);
    private static double BesideFont(double size) => size * 0.38;
    private static double BesideGap(double size) => size * 0.14;

    /// <summary>The width an indicator takes at rest in the current <see cref="GlobalStyle"/> (for layouts that reserve room).</summary>
    public static double SlotWidth(double size, ProgressScheme scheme = ProgressScheme.Battery, string? label = null, bool glyph = false, bool hasValue = true)
        => Measure(GlobalStyle, size, scheme, label, glyph, hasValue);

    private static double Measure(ProgressStyle style, double size, ProgressScheme scheme, string? label, bool glyph, bool hasValue)
    {
        if (glyph && !hasValue) return size; // a device without battery data: just its glyph
        if (style == ProgressStyle.Ring)
            return glyph ? size + BesideGap(size) + TextWidth("100%", BesideFont(size)) : size;
        return ProgressPill.WidthFor(size, "100%", glyph); // the widest it gets (a pill otherwise fits its number: ask the indicator, RestWidth)
    }

    private static readonly Dictionary<string, double> _widths = new();

    /// <summary>Laid-out width of bold tabular text (cached per font).</summary>
    private static double TextWidth(string text, double fontSize)
    {
        var family = Theme.NumberFontFor(FontWeights.Bold);
        string key = $"{family.Source}|{text}|{fontSize:0.###}";
        if (_widths.TryGetValue(key, out double w)) return w;
        var tb = NewText(fontSize);
        tb.Text = text;
        tb.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return _widths[key] = tb.DesiredSize.Width;
    }

    private static TextBlock NewText(double fontSize)
    {
        var t = new TextBlock
        {
            FontFamily = Theme.NumberFontFor(FontWeights.Bold),
            FontWeight = FontWeights.Bold,
            FontSize = fontSize,
            TextLineBounds = TextLineBounds.Tight,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        Typography.SetNumeralStyle(t, FontNumeralStyle.Lining);
        return t;
    }

    // ---- Instance ------------------------------------------------------------------------------------------------
    private double _size = Theme.NotchRingSize, _thickness = Theme.NotchRingThickness;
    private double _percent = -1;
    private bool _charging, _hadValue, _shown = true, _loaded, _hovered, _pressed;
    private string? _glyph, _label;
    private ProgressScheme _scheme = ProgressScheme.Battery;
    private ProgressStyle? _shownStyle;

    private readonly Compositor _c;
    private readonly CompositionPropertySet _p; // v (0..100), chg (0..1), rgb (ring colour, 0..255), pr (press scale)
    private readonly CompositionColorBrush _levelBrush;

    private readonly Canvas _body = new() { IsHitTestVisible = false };
    private readonly ChargeGlow _glow = new();
    private readonly Canvas _glowHost = new() { IsHitTestVisible = false }; // the glow's own layer (a flight can fade it)

    // Ring
    private readonly Grid _ringPart = new();
    private readonly Grid _disc = new();
    private readonly Border _ringHost = new();
    private readonly ShapeVisual _ringShapes;
    private readonly CompositionEllipseGeometry _trackGeo, _arcGeo;
    private readonly CompositionSpriteShape _trackShape, _arcShape;
    private readonly TextBlock _ringText = NewText(8), _besideText = NewText(8);
    private readonly VectorIcon _ringGlyph = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };

    // Pill
    private readonly ProgressPill _pill = new();

    private readonly CompSpring _pop, _press;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _collapse, _detailTimer;

    public ProgressIndicator()
    {
        Background = Theme.TransparentBrush; // the whole indicator is hoverable
        _c = ElementCompositionPreview.GetElementVisual(this).Compositor;

        _p = _c.CreatePropertySet();
        _p.InsertScalar("v", 0);
        _p.InsertScalar("chg", 0);
        _press = new CompSpring(_p, "pr", PT.Release, 1, precision: 0.01);
        _p.InsertVector3("rgb", Vector3.Zero);
        _levelBrush = _c.CreateColorBrush(ProgressPalette.Good);
        BindColors();
        string fill = "Clamp(P.v / 100, 0, 1)";

        // ---- Ring: the track and the arc (rotated so the arc starts at 12 o'clock) ----
        _ringShapes = _c.CreateShapeVisual();
        _ringShapes.RotationAngleInDegrees = -90;
        _trackGeo = _c.CreateEllipseGeometry();
        _trackShape = _c.CreateSpriteShape(_trackGeo);
        _trackShape.StrokeBrush = _c.CreateColorBrush(Theme.TrackColor);
        _ringShapes.Shapes.Add(_trackShape);
        _arcGeo = _c.CreateEllipseGeometry();
        _arcShape = _c.CreateSpriteShape(_arcGeo);
        _arcShape.StrokeBrush = _levelBrush;
        _arcShape.StrokeStartCap = _arcShape.StrokeEndCap = CompositionStrokeCap.Round;
        _ringShapes.Shapes.Add(_arcShape);
        _arcGeo.StartAnimation("TrimEnd", Expr(fill));
        ElementCompositionPreview.SetElementChildVisual(_ringHost, _ringShapes);
        _ringText.Foreground = Theme.PrimaryText;
        _besideText.Foreground = Theme.PrimaryText;
        _besideText.HorizontalAlignment = HorizontalAlignment.Left;
        _disc.Children.Add(_ringHost);
        _disc.Children.Add(_ringText);
        _disc.Children.Add(_ringGlyph);
        _disc.HorizontalAlignment = HorizontalAlignment.Left;
        _ringPart.Children.Add(_disc);
        _ringPart.Children.Add(_besideText);

        foreach (var part in new FrameworkElement[] { _ringPart, _pill }) { part.IsHitTestVisible = false; Anim.VisualOf(part).Opacity = 0; }
        _glowHost.Children.Add(_glow);
        _body.Children.Add(_glowHost);
        _body.Children.Add(_ringPart);
        _body.Children.Add(_pill);
        Children.Add(_body);
        _pill.WidthChanged += OnPillWidth;
        _pill.BaseWidthChanged += () => { if (IsPillShown) RestWidthChanged?.Invoke(); };

        // Showing / hiding pops the whole body; pressing squeezes it ("pr").
        var (pop, ps) = Motions.Value(_c, Motion.Pop, 1);
        _pop = pop;
        var bv = Anim.VisualOf(_body);
        bv.StartAnimation("Opacity", Anim.Expr(_c, Anim.Fade("p.v"), ("p", ps)));
        _p.InsertScalar("sf", 1); // 1: showing / hiding pops (grows from 40%); 0: a plain fade in place
        // (Expression parameter names are case-insensitive: the pop spring is "s", the indicator's own properties "q".)
        string popScale = "(1 - q.sf * 0.6 * (1 - s.v)) * q.pr";
        bv.StartAnimation("Scale", Anim.Expr(_c, $"Vector3({popScale}, {popScale}, 1)", ("s", ps), ("q", _p)));

        _collapse = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _collapse.IsRepeating = false;
        _collapse.Interval = TimeSpan.FromMilliseconds(260);
        _collapse.Tick += (_, _) => { _collapse.Stop(); if (!_shown) Visibility = Visibility.Collapsed; };
        _detailTimer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        _detailTimer.Interval = TimeSpan.FromMilliseconds(PT.DetailRefreshMs);
        _detailTimer.Tick += (_, _) => RefreshDetail();

        Loaded += (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            GlobalStyleChanged += OnGlobalStyle;
            Relayout();
        };
        Unloaded += (_, _) => { _loaded = false; GlobalStyleChanged -= OnGlobalStyle; SetHovered(false); };

        // Hover: the ring's tooltip card, or the pill's inline widening. Press: a squeeze when there's an action.
        PointerEntered += (_, e) => { if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) SetHovered(true); };
        PointerExited += (_, _) => { SetHovered(false); SetPressed(false); };
        PointerCanceled += (_, _) => { SetHovered(false); SetPressed(false); };
        PointerPressed += (_, e) => { if (Invoked != null) { SetPressed(true); e.Handled = true; } };
        PointerReleased += (_, e) =>
        {
            if (!_pressed) return;
            SetPressed(false);
            e.Handled = true;
            Invoked?.Invoke();
        };
        PointerCaptureLost += (_, _) => SetPressed(false);

        Relayout();
    }

    // ---- Properties ----------------------------------------------------------------------------------------------
    /// <summary>The ring's diameter in DIPs; the pill's size follows from it (and the notch scale scales both).</summary>
    public double RingSize { get => _size; set { if (_size == value) return; _size = value; Relayout(); } }
    /// <summary>
    /// A device in the Pill style shows as a circle with just its glyph, widening on hover to show the % (the connected
    /// devices row). <see cref="RestWidth"/> is the circle, <see cref="ExpandedExtra"/> the room the % takes.
    /// </summary>
    public bool CompactPill
    {
        get => _pill.Compact;
        set { if (_pill.Compact == value) return; _pill.Compact = value; if (IsPillShown) { PlaceParts(); RestWidthChanged?.Invoke(); } }
    }
    /// <summary>The ring's stroke in DIPs.</summary>
    public double Thickness { get => _thickness; set { if (_thickness == value) return; _thickness = value; Relayout(); } }

    /// <summary>0..100; below 0 = no data (a device glyph alone, or an empty track with "–").</summary>
    public double Percent
    {
        get => _percent;
        set
        {
            if (value == _percent) return;
            bool hadData = _percent >= 0;
            _percent = value;
            if (hadData != _percent >= 0) Relayout(); else UpdateText(animate: _hadValue);
            if (_percent >= 0)
            {
                AnimateValue(Math.Clamp(_percent, 0, 100), animate: _hadValue); // the first reading starts in place
                _hadValue = true;
            }
            else AnimateValue(0, animate: false);
            UpdateCharging(animate: false);
        }
    }

    public bool IsCharging { get => _charging; set { if (value == _charging) return; _charging = value; UpdateCharging(animate: true); UpdateText(animate: true); } }

    /// <summary>The notch's own battery: green whenever the charger is connected, whatever the level.</summary>
    public bool GreenWhileCharging { get; set; }

    /// <summary>The breathing charging glow (the closed notch's battery).</summary>
    public bool ChargeHalo
    {
        get => _chargeHalo;
        set { if (_chargeHalo == value) return; _chargeHalo = value; UpdateGlow(); }
    }
    private bool _chargeHalo;

    /// <summary>The charging glow's own layer: its opacity is free for a shared-element flight to fade the glow in / out.</summary>
    public UIElement HaloLayer => _glowHost;

    public ProgressScheme Scheme { get => _scheme; set { if (_scheme == value) return; _scheme = value; BindColors(); Relayout(); } }

    /// <summary>A device's icon: in the ring's middle (the % beside it), or before the % in the pill.</summary>
    public string? Glyph { get => _glyph; set { if (_glyph == value) return; _glyph = value; Relayout(); } }

    /// <summary>A short tag for the indicator (not drawn: the pill shows only the number).</summary>
    public string? Label { get => _label; set { if (_label == value) return; _label = value; Relayout(); } }

    /// <summary>Tooltip text for the Ring style's hover card, asked for each time the pointer enters.</summary>
    public void SetTooltip(Func<string?> text) => _tooltip = text;
    private Func<string?>? _tooltip; // a method, not a property: XAML type info cannot describe delegate-typed properties

    /// <summary>The Pill style's hover detail ("2h 10m left", "resets Thu"), asked for when the pointer enters and every
    /// second while it's widened. Null / empty: the pill doesn't widen.</summary>
    public void SetDetailProvider(Func<string?> detail) => _detailProvider = detail;
    private Func<string?>? _detailProvider;

    /// <summary>The screen reader name ("Battery 44 percent, 2 hours 10 minutes left"), refreshed with the value.</summary>
    public void SetAccessibleName(Func<string?> name) { _accessible = name; UpdateAccessibleName(); }
    private Func<string?>? _accessible;

    /// <summary>What a click does (the battery opens Battery saver settings, usage the Claude Usage page). With an action
    /// set, pressing squeezes the indicator.</summary>
    public event Action? Invoked;

    /// <summary>Whether the critical state applies to this indicator (the notch's battery and Claude usage; not devices).</summary>
    public bool CanBeCritical { get; set; }

    private bool HasValue => _percent >= 0;
    private bool IsDevice => !string.IsNullOrEmpty(_glyph);
    private ProgressStyle EffectiveStyle => IsDevice && !HasValue ? ProgressStyle.Ring : GlobalStyle;
    private bool IsPillShown => (_shownStyle ?? EffectiveStyle) == ProgressStyle.Pill;

    /// <summary>Battery below 10% (not charging) or Claude usage at 95% or more: the pill's tint breathes.</summary>
    public bool IsCritical => CanBeCritical && HasValue && (_scheme == ProgressScheme.Usage
        ? _percent >= PT.CriticalUsage
        : !_charging && _percent < PT.CriticalBattery);

    // ---- Showing / hiding: a pop of the whole indicator (it leaves layout once popped out) ----
    /// <param name="fadeOnly">A quick cross-fade in place (no pop scale): Auto's usage label switch.</param>
    public void SetShown(bool shown, bool animate, bool fadeOnly = false)
    {
        _shown = shown;
        animate &= Anim.Enabled;
        bool quick = fadeOnly || ProgressPill.Reduced;
        _p.InsertScalar("sf", quick ? 0 : 1);
        var fade = SpringPreset.FromResponse((fadeOnly ? PT.LabelSwapMs : PT.ReducedMs) / 1000.0 * 1.4, 1.0);
        if (shown)
        {
            _collapse.Stop();
            bool wasHidden = Visibility != Visibility.Visible;
            Visibility = Visibility.Visible;
            if (!animate) _pop.Snap(1);
            else { if (wasHidden) _pop.Snap(0); _pop.SetTarget(1, quick ? fade : Motion.Pop); }
        }
        else if (Visibility == Visibility.Visible)
        {
            SetHovered(false);
            if (!animate) { _pop.Snap(0); Visibility = Visibility.Collapsed; return; }
            _pop.SetTarget(0, quick ? fade : Motion.FadeOut);
            _collapse.Stop();
            _collapse.Start();
        }
    }

    public bool IsShown => _shown;

    // ---- Hover / press ---------------------------------------------------------------------------------------------
    /// <summary>Hover state (the notch forwards it for the closed notch's indicators, which aren't hit-testable).</summary>
    public void SetHovered(bool hovered)
    {
        if (hovered == _hovered) return;
        _hovered = hovered;
        if (IsPillShown)
        {
            ToolTipService.SetToolTip(this, null); // the pill widens instead of the card
            if (hovered) RefreshDetail();
            _pill.SetExpanded(hovered);
            if (hovered) _detailTimer.Start(); else _detailTimer.Stop();
        }
        else if (hovered && _tooltip?.Invoke() is { } t) ToolTipService.SetToolTip(this, t);
        HoverChanged?.Invoke(hovered);
    }

    /// <summary>The pointer entered / left (used by the closed notch to make room for the widened pill).</summary>
    public event Action<bool>? HoverChanged;

    public bool IsHovered => _hovered;

    /// <summary>The pill's widened width minus its resting width (0 in the Ring style or without a detail).</summary>
    public double ExpandedExtra => IsPillShown ? Math.Max(0, _pill.ExpandedWidth - _pill.BaseWidth) : 0;

    /// <summary>The width at rest (not hovered) in the style it shows: a pill fits its number, so this changes with the value.</summary>
    public double RestWidth => IsPillShown ? _pill.BaseWidth : _ringWidth;

    /// <summary>Raised when <see cref="RestWidth"/> changes (a digit more or less, the bolt, the style).</summary>
    public event Action? RestWidthChanged;

    public void SetPressed(bool pressed)
    {
        if (pressed == _pressed) return;
        _pressed = pressed;
        // Squeeze quickly, spring back with a little bounce (reduced motion: a short plain ease both ways).
        bool reduced = ProgressPill.Reduced;
        var plain = SpringPreset.FromResponse(PT.ReducedMs / 1000.0, 1.0);
        _press.SetTarget(pressed ? PT.PressScale : 1,
            reduced ? plain : pressed ? SpringPreset.FromResponse(PT.PressMs / 1000.0 * 1.6, 1.0) : PT.Release);
    }

    /// <summary>Press from outside (the closed notch forwards it), then release with <see cref="Invoke"/> or cancel.</summary>
    public void Invoke() { SetPressed(false); Invoked?.Invoke(); }

    public bool HasAction => Invoked != null;

    private void RefreshDetail()
    {
        if (!IsPillShown) return;
        _pill.SetDetail(_detailProvider?.Invoke());
        UpdateAccessibleName();
    }

    /// <summary>A Claude usage window reset: a stronger green flash (the number rolls down to 0% by itself).</summary>
    public void FlashReset() => _pill.Flash(PT.ResetFlashOpacity, PT.ResetFlashMs);

    private void UpdateAccessibleName()
    {
        string? name = _accessible?.Invoke();
        if (name == null)
        {
            string what = _scheme == ProgressScheme.Usage ? "Usage" : IsDevice ? "Device battery" : "Battery";
            name = HasValue ? $"{what} {Math.Round(_percent)} percent{(_charging ? ", charging" : "")}" : $"{what}, no data";
        }
        AutomationProperties.SetName(this, name);
    }

    // ---- Value, colour, charging ---------------------------------------------------------------------------------
    private ExpressionAnimation Expr(string expression) => Anim.Expr(_c, expression, ("P", _p));

    /// <summary>The ring's colour is an expression of the animated value: the three scheme colours blended across the two
    /// thresholds (see <see cref="ProgressPalette.Mix"/>), then toward the charging green.</summary>
    private void BindColors()
    {
        var s = _scheme == ProgressScheme.Usage ? ProgressPalette.Usage : ProgressPalette.Battery;
        static Vector3 V(Color c) => new(c.R, c.G, c.B);
        string B = Anim.F(ProgressPalette.BlendWidth);
        var rgb = Expr($"Lerp(Lerp(Lerp(C0, C1, Clamp((P.v - T1) / {B} + 0.5, 0, 1)), C2, Clamp((P.v - T2) / {B} + 0.5, 0, 1)), CH, Clamp(P.chg, 0, 1))");
        rgb.SetVector3Parameter("C0", V(s.Low));
        rgb.SetVector3Parameter("C1", V(s.Mid));
        rgb.SetVector3Parameter("C2", V(s.High));
        rgb.SetVector3Parameter("CH", V(ProgressPalette.Charging));
        rgb.SetScalarParameter("T1", (float)s.T1);
        rgb.SetScalarParameter("T2", (float)s.T2);
        _p.StartAnimation("rgb", rgb);
        _levelBrush.StartAnimation("Color", Expr("ColorRGB(255, P.rgb.X, P.rgb.Y, P.rgb.Z)"));
    }

    private void AnimateValue(double target, bool animate)
    {
        if (!animate || !Anim.Enabled) { _p.StopAnimation("v"); _p.InsertScalar("v", (float)target); return; }
        // No keyframe at 0: it starts from wherever "v" is now, so a change mid-animation retargets smoothly.
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, (float)target, EaseOut(_c));
        a.Duration = TimeSpan.FromMilliseconds(Motion.Ms(ProgressPalette.ValueMs));
        _p.StartAnimation("v", a);
    }

    private static CompositionEasingFunction EaseOut(Compositor c) =>
        Ease.Out(c); // ease-out cubic

    private bool ChargeColour => GreenWhileCharging && _charging && HasValue;

    private void UpdateCharging(bool animate)
    {
        float target = ChargeColour ? 1 : 0;
        if (!animate || !Anim.Enabled) { _p.StopAnimation("chg"); _p.InsertScalar("chg", target); }
        else
        {
            var a = _c.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(1, target);
            a.Duration = TimeSpan.FromMilliseconds(Motion.Ms(ProgressPalette.ChargeMs));
            _p.StartAnimation("chg", a);
        }
        UpdateGlow();
    }

    private void UpdateGlow()
    {
        _glow.SetOn(ChargeHalo && _charging && HasValue && !IsDevice);
        _glow.SetFull(HasValue && _percent >= 100);
    }

    // ---- Layout --------------------------------------------------------------------------------------------------
    private double _ringWidth;

    private void Relayout()
    {
        double size = _size;
        bool device = IsDevice, value = HasValue;

        // Ring part
        float s = (float)size, th = (float)_thickness, r = Math.Max(0.5f, (s - th) / 2);
        _ringShapes.Size = new Vector2(s);
        _ringShapes.CenterPoint = new Vector3(s / 2, s / 2, 0);
        foreach (var g in new[] { _trackGeo, _arcGeo }) { g.Center = new Vector2(s / 2); g.Radius = new Vector2(r); }
        _trackShape.StrokeThickness = _arcShape.StrokeThickness = th;
        _ringShapes.IsVisible = value || !device;
        _disc.Width = _disc.Height = size;
        _ringGlyph.Data = device ? _glyph : null;
        _ringGlyph.Size = size * 0.5;
        _ringGlyph.Foreground = Theme.PrimaryText;
        _ringGlyph.Visibility = device ? Visibility.Visible : Visibility.Collapsed;
        _ringText.Visibility = device ? Visibility.Collapsed : Visibility.Visible;
        _besideText.Visibility = device && value ? Visibility.Visible : Visibility.Collapsed;
        _besideText.FontSize = BesideFont(size);
        _besideText.Margin = new Thickness(size + BesideGap(size), 0, 0, 0);
        _ringWidth = Measure(ProgressStyle.Ring, size, _scheme, _label, device, value);
        _ringPart.Width = _ringWidth;
        _ringPart.Height = size;

        // Pill part
        _pill.Layout(size, batteryGlyphs: _scheme == ProgressScheme.Battery && !device, device ? _glyph : null, ColorBlindGlyphs);

        UpdateText(animate: false);
        ApplyStyle(animate: false); // a device gaining / losing its battery data can switch the part it shows
    }

    private void UpdateText(bool animate)
    {
        string digits = HasValue ? Math.Round(Math.Clamp(_percent, 0, 100)).ToString(CultureInfo.CurrentCulture) : "–";
        bool big = _size > SmallRingMax;
        _ringText.Text = HasValue && big ? digits + "%" : digits;
        _ringText.FontSize = RingFont(_size, digits.Length);
        _besideText.Text = digits + "%";
        _pill.SetValue(_percent, HasValue, _scheme, _charging && HasValue && !IsDevice, ChargeColour, IsCritical, animate && Anim.Enabled);
        UpdateGlow();
        UpdateAccessibleName();
    }

    private void OnPillWidth()
    {
        if (IsPillShown) PlaceParts();
    }

    /// <summary>Sizes the indicator for the style it shows; both parts sit at its left edge, centred vertically.</summary>
    private void PlaceParts()
    {
        bool pill = IsPillShown;
        double w = pill ? _pill.CurrentWidth : _ringWidth;
        double ph = _pill.PillHeight;
        Width = Math.Max(1, w);
        Height = _size;
        _body.Width = Width;
        _body.Height = _size;
        Canvas.SetTop(_ringPart, 0);
        Canvas.SetTop(_pill, (_size - ph) / 2);
        Anim.VisualOf(_body).CenterPoint = new Vector3((float)Width / 2, (float)_size / 2, 0);
        Anim.VisualOf(_ringPart).CenterPoint = new Vector3((float)_size / 2, (float)_size / 2, 0);
        Anim.VisualOf(_pill).CenterPoint = new Vector3((float)_pill.BaseWidth / 2, (float)ph / 2, 0);

        // The glow follows the shape that shows: a circle around the ring, a capsule around the pill.
        double k = Theme.ChargeHaloScale;
        if (pill)
        {
            double gw = w * PT.GlowWidthScale + (k - 1) * ph; // an ellipse a little wider than the capsule, so its ends glow too
            _glow.Place(gw, ph * k, -(gw - w) / 2, (_size - ph * k) / 2);
        }
        else _glow.Place(_size * k, _size * k, -(k - 1) * _size / 2, -(k - 1) * _size / 2);
    }

    // ---- Style ---------------------------------------------------------------------------------------------------
    private void OnGlobalStyle(bool animate)
    {
        Relayout();
        ApplyStyle(animate);
    }

    private void ApplyStyle(bool animate)
    {
        var next = EffectiveStyle;
        bool first = _shownStyle == null;
        if (!first && next == _shownStyle) { PlaceParts(); return; }
        if (_hovered) { bool h = _hovered; SetHovered(false); _shownStyle = next; SetHovered(h); }
        _shownStyle = next;
        RestWidthChanged?.Invoke(); // ring ⇄ pill: the rest width changes
        PlaceParts();
        var show = next == ProgressStyle.Pill ? (FrameworkElement)_pill : _ringPart;
        var hide = next == ProgressStyle.Pill ? (FrameworkElement)_ringPart : _pill;
        var sv = Anim.VisualOf(show);
        var hv = Anim.VisualOf(hide);
        if (first || !animate || !Anim.Enabled)
        {
            sv.StopAnimation("Opacity"); sv.StopAnimation("Scale");
            hv.StopAnimation("Opacity"); hv.StopAnimation("Scale");
            sv.Opacity = 1; sv.Scale = Vector3.One;
            hv.Opacity = 0; hv.Scale = Vector3.One;
            return;
        }
        float small = (float)ProgressPalette.StyleSwitchScale;
        var ms = TimeSpan.FromMilliseconds(Motion.Ms(ProgressPalette.StyleSwitchMs));
        var ease = EaseOut(_c);
        void Run(Visual v, float opacity, float scaleFrom, float scaleTo)
        {
            var o = _c.CreateScalarKeyFrameAnimation();
            o.InsertKeyFrame(1, opacity, ease);
            o.Duration = ms;
            v.StartAnimation("Opacity", o);
            var sc = _c.CreateVector3KeyFrameAnimation();
            sc.InsertKeyFrame(0, new Vector3(scaleFrom, scaleFrom, 1));
            sc.InsertKeyFrame(1, new Vector3(scaleTo, scaleTo, 1), ease);
            sc.Duration = ms;
            v.StartAnimation("Scale", sc);
        }
        Run(sv, 1, small, 1);
        Run(hv, 0, 1, small);
    }

    // ---- The charging glow ---------------------------------------------------------------------------------------
    /// <summary>
    /// The breathing charging glow: the same soft radial green that has always sat behind the closed notch's battery
    /// (same colour stops, opacity, period and breathing scale). It's ONE soft radial shape: a circle around the ring, and
    /// around a pill the same gradient stretched into an ellipse over the capsule (one element, so there are no seams or
    /// edges anywhere in it). Every glow breathes on the shared clock (<see cref="ProgressAmbient"/>), so glows and the bolt
    /// stay in step; full and still plugged in, it calms to a slower, dimmer breath.
    /// </summary>
    private sealed class ChargeGlow : Canvas
    {
        private readonly Ellipse _shape = new() { IsHitTestVisible = false };
        private bool _on, _full;

        public ChargeGlow()
        {
            IsHitTestVisible = false;
            Visibility = Visibility.Collapsed;
            var c = Theme.ChargingColor;
            Color A(byte a) => Color.FromArgb(a, c.R, c.G, c.B);
            _shape.Fill = new RadialGradientBrush { GradientStops = { new GradientStop { Color = A(0xC0), Offset = 0 }, new GradientStop { Color = A(0), Offset = 1 } } };
            Children.Add(_shape);
        }

        public void Place(double w, double h, double x, double y)
        {
            Width = w; Height = h;
            SetLeft(this, x); SetTop(this, y);
            _shape.Width = w;
            _shape.Height = h;
            Anim.VisualOf(this).CenterPoint = new Vector3((float)w / 2, (float)h / 2, 0);
        }

        public void SetOn(bool on)
        {
            if (on == _on) return;
            _on = on;
            Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            Bind();
        }

        public void SetFull(bool full)
        {
            if (full == _full) return;
            _full = full;
            Bind();
        }

        private void Bind()
        {
            var v = Anim.VisualOf(this);
            if (!_on) { v.StopAnimation("Opacity"); v.StopAnimation("Scale"); return; }
            var c = v.Compositor;
            var g = ProgressAmbient.For(c);
            // "on" = 0 (notch hidden, or Windows animations off): the clock is stopped, so the glow rests at a still level.
            string lo = Anim.F(_full ? PT.FullGlowMin : 0.15), hi = Anim.F(_full ? PT.FullGlowMax : Theme.ChargeHaloOpacity);
            string s = ProgressAmbient.Breath(_full ? "G.ph2" : "G.ph");
            string rest = Anim.F(_full ? PT.FullGlowMax : Theme.ChargeHaloOpacity);
            v.StartAnimation("Opacity", Anim.Expr(c, $"G.on * ({lo} + ({hi} - {lo}) * {s}) + (1 - G.on) * {rest}", ("G", g)));
            string sc = _full ? $"(0.9 + 0.1 * {s})" : $"(0.75 + 0.25 * {s})";
            v.StartAnimation("Scale", Anim.Expr(c, $"Vector3(G.on * {sc} + (1 - G.on), G.on * {sc} + (1 - G.on), 1)", ("G", g)));
        }
    }
}
