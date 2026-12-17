using System.Globalization;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;
using P = DynamicNotch.Design.ProgressPalette.Pill;

namespace DynamicNotch.Views;

/// <summary>
/// The shared breathing clock of every progress indicator (per compositor): "ph" runs 0 → 1 every
/// <see cref="Motion.ChargePulsePeriod"/>, "ph2" at half that speed. The charging glow, the bolt's pulse and the critical
/// tint all breathe on it, so they stay in step. "on" is 1 while the notch is on screen and animations are allowed (the
/// clock is stopped otherwise: nothing runs while the notch is hidden); "rich" additionally needs performance mode off
/// (the bolt pulse and the critical breathing).
/// </summary>
public static class ProgressAmbient
{
    private static readonly Dictionary<Compositor, CompositionPropertySet> _sets = new();
    private static bool _visible = true;

    /// <summary>The notch is on screen (not hidden for a fullscreen app). Set by the notch window.</summary>
    public static void SetNotchVisible(bool visible) { _visible = visible; Refresh(); }

    /// <summary>Re-reads performance mode / Windows animations (call when either changes).</summary>
    public static void Refresh()
    {
        foreach (var (c, set) in _sets) Apply(c, set);
    }

    public static bool Running => _visible && Anim.Enabled;
    public static bool Rich => Running && !Motion.LowPower;

    internal static CompositionPropertySet For(Compositor c)
    {
        if (_sets.TryGetValue(c, out var set)) return set;
        set = c.CreatePropertySet();
        set.InsertScalar("ph", 0);
        set.InsertScalar("ph2", 0);
        set.InsertScalar("on", 0);
        set.InsertScalar("rich", 0);
        _sets[c] = set;
        Apply(c, set);
        return set;
    }

    private static void Apply(Compositor c, CompositionPropertySet set)
    {
        set.InsertScalar("on", Running ? 1 : 0);
        set.InsertScalar("rich", Rich ? 1 : 0);
        if (!Running) { set.StopAnimation("ph"); set.StopAnimation("ph2"); return; }
        Loop(c, set, "ph", Motion.ChargePulsePeriod);
        Loop(c, set, "ph2", Motion.ChargePulsePeriod * P.FullGlowSlowdown);
    }

    private static void Loop(Compositor c, CompositionPropertySet set, string name, double seconds)
    {
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, 0, c.CreateLinearEasingFunction());
        a.InsertKeyFrame(1, 1, c.CreateLinearEasingFunction());
        a.Duration = TimeSpan.FromSeconds(seconds);
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        set.StartAnimation(name, a);
    }

    /// <summary>Expression text: a smooth 0 → 1 → 0 breath over one period of <paramref name="phase"/> ("G.ph").</summary>
    internal static string Breath(string phase)
    {
        string b = $"(1 - Abs(2 * {phase} - 1))";
        return $"({b} * {b} * (3 - 2 * {b}))";
    }
}

/// <summary>
/// The Pill look of <see cref="ProgressIndicator"/>: a fully rounded capsule tinted with the status colour at
/// <see cref="P.TintOpacity"/>, the % in the full status colour (SemiBold, tabular digits), the charging bolt (or a check
/// once full) or a device's glyph before it, and on hover a detail ("· 2h 10m left") the capsule widens to show. No
/// border, no track, no fill, no label: the level is only the colour and the number.
/// <para>
/// The capsule fits exactly what it shows (padding, glyph, number) with the content centred, so it's only as wide as the
/// number needs; when that changes (9% → 10%, plugging in) the width glides there on a spring. The width is real layout,
/// so the items beside the pill slide with it. The tint lives on the compositor (its colour, the value-change flash and the
/// critical breathing are expressions); the text is XAML (never scaled, so always sharp), its colour animated over the same
/// 400 ms ease-out.
/// </para>
/// </summary>
internal sealed class ProgressPill : Canvas
{
    private readonly Compositor _c;
    private readonly CompositionPropertySet _p; // rgb (0..255), fl (flash), cr (critical 0..1), bp (bolt pulse 0/1)
    private readonly ShapeVisual _shapes;
    private readonly CompositionRoundedRectangleGeometry _tintGeo;
    private readonly Border _shapeHost = new() { IsHitTestVisible = false };
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
    private readonly RectangleClip _rowClip;
    private readonly SolidColorBrush _textBrush = new(ProgressPalette.Good);
    private readonly TextBlock _cb, _detail;
    private readonly VectorIcon _glyph = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly RollingNumber _number;

    private double _fs = P.FontSize, _h = 16, _baseW = 40, _fullW = 40, _w = 40;
    private double _rowBaseW;    // glyph + colour-blind glyph + number: the part that's centred at rest
    private double _detailW;     // the detail's room (its gap included), 0 without one
    private bool _hasWidth;      // the first width is placed, not animated
    private ProgressPalette.Band? _band;
    private Color _color = ProgressPalette.Good;
    private bool _hasColor, _expanded, _colorBlind;
    private bool _compact;        // a device: a circle with just its glyph at rest, the % slides out on hover
    private string? _deviceGlyph; // a device's glyph (always shown); else the bolt / check while charging
    private bool _batteryGlyphs;  // the notch's battery: bolt while charging, check once full
    private int _lastWhole = int.MinValue;

    // Width spring (UI thread: the width is real layout, so neighbours reflow with it)
    private readonly SpringModel _width = new(P.Expand, 0) { Precision = 100 };
    private bool _ticking;
    private double _easeFrom, _easeTo, _easeStart = -1;

    public ProgressPill()
    {
        IsHitTestVisible = false;
        _c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        var g = ProgressAmbient.For(_c);
        _p = _c.CreatePropertySet();
        _p.InsertVector3("rgb", new Vector3(ProgressPalette.Good.R, ProgressPalette.Good.G, ProgressPalette.Good.B));
        _p.InsertScalar("fl", 0);
        _p.InsertScalar("cr", 0);
        _p.InsertScalar("bp", 0);

        // ---- The capsule: the tint only (colour × (16% + flash + critical breath)), so the charging glow behind it
        //      shows through evenly. ----
        _shapes = _c.CreateShapeVisual();
        _tintGeo = _c.CreateRoundedRectangleGeometry();
        var tint = _c.CreateSpriteShape(_tintGeo);
        var tintBrush = _c.CreateColorBrush();
        string breath = ProgressAmbient.Breath("G.ph");
        var color = Anim.Expr(_c,
            $"ColorRGB(255 * Clamp({Anim.F(P.TintOpacity)} + P.fl + P.cr * G.rich * {Anim.F(P.BreatheOpacity - P.TintOpacity)} * {breath}, 0, 1), P.rgb.X, P.rgb.Y, P.rgb.Z)",
            ("P", _p), ("G", g));
        tintBrush.StartAnimation("Color", color);
        tint.FillBrush = tintBrush;
        _shapes.Shapes.Add(tint);
        ElementCompositionPreview.SetElementChildVisual(_shapeHost, _shapes);
        Children.Add(_shapeHost);

        // ---- The content row: [bolt / check / device glyph] [colour-blind glyph] [number] [· detail] ----
        _cb = Text(FontWeights.Bold);
        _number = new RollingNumber(_textBrush);
        _detail = Text(FontWeights.Medium);
        _detail.Opacity = 0;
        _glyph.Foreground = _textBrush;
        foreach (var el in new FrameworkElement[] { _glyph, _cb, _number, _detail }) { el.VerticalAlignment = VerticalAlignment.Center; _row.Children.Add(el); }
        Children.Add(_row);
        // The row is clipped only on its right, past the number, so the detail is uncovered as the capsule widens; the
        // glyphs and the number themselves are never clipped (generous room above, below and to the left).
        _rowClip = _c.CreateRectangleClip();
        Anim.VisualOf(_row).Clip = _rowClip;

        // The bolt pulses with the charging glow (same clock), only while charging below full.
        Anim.VisualOf(_glyph).StartAnimation("Opacity", Anim.Expr(_c, $"1 - P.bp * G.rich * {Anim.F(1 - P.BoltPulseMin)} * {breath}", ("P", _p), ("G", g)));
    }

    private TextBlock Text(Windows.UI.Text.FontWeight weight)
    {
        var t = new TextBlock
        {
            FontFamily = Theme.NumberFontFor(weight),
            FontWeight = weight,
            TextLineBounds = TextLineBounds.Tight,
            Foreground = _textBrush,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        Typography.SetNumeralStyle(t, FontNumeralStyle.Lining);
        return t;
    }

    // ---- Measuring ------------------------------------------------------------------------------------------------
    /// <summary>The % font size for an indicator size (closed notch 12, the open header bigger, big gauges by size).</summary>
    public static double FontFor(double size) => size > 30 ? size * P.BigFontPerSize : P.FontSize * size / Theme.NotchRingSize;

    public static double HeightFor(double size) { double fs = FontFor(size); return Math.Ceiling(fs * (P.TextHeight + 2 * P.PadY)); }

    private static double PadFor(double fs) => fs * P.PadX;
    private static double GapFor(double fs) => fs * P.Gap;

    /// <summary>A capsule's width for <paramref name="text"/> (with a glyph before it, or not): what layouts reserve when
    /// they can't ask the indicator itself (the devices row reserves "100%").</summary>
    public static double WidthFor(double size, string text, bool glyph)
    {
        double fs = FontFor(size);
        double w = 2 * PadFor(fs) + NumberWidth(text, fs);
        if (glyph) w += fs * P.GlyphScale + GapFor(fs);
        return Math.Ceiling(w);
    }

    /// <summary>The number's laid-out width (a pixel of slack so the last glyph's edge is never trimmed).</summary>
    private static double NumberWidth(string text, double fs) => Math.Ceiling(TextWidth(text, fs, FontWeights.SemiBold)) + 1;

    private static readonly Dictionary<string, double> _widths = new();

    internal static double TextWidth(string text, double fontSize, Windows.UI.Text.FontWeight weight)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var family = Theme.NumberFontFor(weight);
        string key = $"{family.Source}|{weight.Weight}|{text}|{fontSize:0.###}";
        if (_widths.TryGetValue(key, out double w)) return w;
        var tb = new TextBlock { FontFamily = family, FontWeight = weight, FontSize = fontSize, TextLineBounds = TextLineBounds.Tight, Text = text };
        Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        Typography.SetNumeralStyle(tb, FontNumeralStyle.Lining);
        tb.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        return _widths[key] = tb.DesiredSize.Width;
    }

    // ---- Layout ---------------------------------------------------------------------------------------------------
    /// <summary>The resting capsule's width (fits the content; the target while not hovered).</summary>
    public double BaseWidth => _baseW;
    public double PillHeight => _h;
    /// <summary>The capsule's current width (moves while it glides to a new size or widens on hover).</summary>
    public double CurrentWidth => _w;
    /// <summary>The width once fully widened (the base when there's no detail).</summary>
    public double ExpandedWidth => _fullW;

    /// <summary>Raised on the UI thread whenever <see cref="CurrentWidth"/> changes (each frame while it moves).</summary>
    public event Action? WidthChanged;
    /// <summary>Raised when <see cref="BaseWidth"/> changes (the number got a digit more or less, the bolt came or went).</summary>
    public event Action? BaseWidthChanged;

    /// <summary>
    /// Compact (connected devices): at rest a circle the pill's height with only the device glyph, centred; hovered it
    /// widens to the full pill ([glyph] [%]) and the number fades in as it's uncovered. Needs a device glyph.
    /// </summary>
    public bool Compact
    {
        get => _compact;
        set { if (_compact == value) return; _compact = value; Recompute(animate: false); }
    }

    /// <param name="batteryGlyphs">The notch's battery: the bolt while charging, a check once full.</param>
    public void Layout(double size, bool batteryGlyphs, string? deviceGlyph, bool colorBlind)
    {
        _fs = FontFor(size);
        _h = HeightFor(size);
        _colorBlind = colorBlind;
        _deviceGlyph = deviceGlyph;
        _batteryGlyphs = batteryGlyphs && deviceGlyph == null;
        double gap = GapFor(_fs);

        _cb.FontSize = _fs;
        _cb.Margin = new Thickness(0, 0, gap * 0.6, 0);
        _glyph.Size = _fs * P.GlyphScale;
        _glyph.Margin = new Thickness(0, 0, gap, 0);
        if (deviceGlyph != null) _glyph.Data = deviceGlyph;
        _number.SetFontSize(_fs);
        _number.Height = _h;
        _detail.FontSize = _fs * 0.92;
        _detail.Margin = new Thickness(gap * 1.2, 0, 0, 0);

        Height = _h;
        _row.Height = _h;
        SetTop(_row, 0);
        Recompute(animate: false);
    }

    /// <summary>Re-measures the content (what's visible, the number's width) and moves to the new widths.</summary>
    private void Recompute(bool animate)
    {
        double gap = GapFor(_fs);
        bool glyph = _deviceGlyph != null || _glyph.Data != null && _batteryGlyphs;
        _glyph.Visibility = glyph ? Visibility.Visible : Visibility.Collapsed;
        bool cb = _colorBlind && !string.IsNullOrEmpty(_cb.Text);
        _cb.Visibility = cb ? Visibility.Visible : Visibility.Collapsed;
        double numW = NumberWidth(_number.Text, _fs);
        _number.Width = numW;

        _rowBaseW = (glyph ? _glyph.Size + gap : 0) + (cb ? TextWidth(_cb.Text, _fs, FontWeights.Bold) + gap * 0.6 : 0) + numW;
        _detailW = 0;
        if (!string.IsNullOrEmpty(_detail.Text))
        {
            _detail.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            _detailW = _detail.Margin.Left + Math.Ceiling(_detail.DesiredSize.Width) + 1;
        }
        double baseW = Math.Ceiling(2 * PadFor(_fs) + _rowBaseW);
        double fullW = Math.Ceiling(baseW + _detailW);
        if (IsCompact)
        {
            // A circle with the glyph at rest; the full pill (glyph, colour-blind glyph, number) once widened.
            fullW = baseW;
            _rowBaseW = _glyph.Size;
            baseW = Math.Max(_h, Math.Ceiling(_glyph.Size + 2));
        }
        bool baseChanged = baseW != _baseW;
        _baseW = baseW;
        _fullW = fullW;
        Retarget(animate && _hasWidth);
        _hasWidth = true;
        if (baseChanged) BaseWidthChanged?.Invoke();
    }

    private void ApplyWidth()
    {
        float w = (float)_w, h = (float)_h;
        Width = _w;
        _shapes.Size = new Vector2(w, h);
        _tintGeo.Size = new Vector2(w, h);
        _tintGeo.CornerRadius = new Vector2(h / 2);

        // The content is centred in the capsule; while widened for the detail it starts at the padding instead (at rest
        // the two are the same spot, so nothing jumps between them).
        double pad = PadFor(_fs);
        double reveal = _fullW > _baseW + 0.5 ? Math.Clamp((_w - _baseW) / (_fullW - _baseW), 0, 1) : 0;
        double centred = (_w - _rowBaseW) / 2;
        double left = reveal > 0 ? pad : centred;
        if (IsCompact)
        {
            // The glyph glides from the circle's centre to the pill's padding as it widens; the % fades in behind it.
            left = centred + (pad - centred) * reveal;
            _number.Opacity = _cb.Opacity = reveal * reveal;
        }
        else _number.Opacity = _cb.Opacity = 1;
        SetLeft(_row, left);
        _detail.Opacity = P.DetailOpacity * reveal * reveal;

        // Clip only what's right of the capsule's inner edge, and never the glyphs / number (compact: the number is
        // uncovered as the circle widens).
        double visible = IsCompact ? Math.Max(_glyph.Size + 1, _w - left - pad * 0.4) : Math.Max(_rowBaseW + _fs, _w - left - pad * 0.4);
        _rowClip.Left = (float)-_fs;
        _rowClip.Top = (float)-_fs;
        _rowClip.Right = (float)visible;
        _rowClip.Bottom = (float)(_h + _fs);
        WidthChanged?.Invoke();
    }

    // ---- Value ----------------------------------------------------------------------------------------------------
    /// <summary>The value and state. <paramref name="critical"/>: the tint breathes. <paramref name="green"/>: the
    /// charging green overrides the status colour.</summary>
    public void SetValue(double percent, bool hasValue, ProgressScheme scheme, bool charging, bool green, bool critical, bool animate)
    {
        bool reduced = Reduced;
        int whole = hasValue ? (int)Math.Round(Math.Clamp(percent, 0, 100)) : -1;
        string text = hasValue ? whole.ToString(CultureInfo.CurrentCulture) + "%" : "–";
        int dir = !animate || _lastWhole == int.MinValue || whole == _lastWhole ? 0 : Math.Sign(whole - _lastWhole);
        _number.SetText(text, dir, reduced);
        if (dir != 0) Flash(P.FlashOpacity, P.FlashMs);
        _lastWhole = whole;

        // Colour band (with hysteresis) → the target colour, animated for tint and text together.
        var s = scheme == ProgressScheme.Usage ? ProgressPalette.Usage : ProgressPalette.Battery;
        _band = hasValue ? ProgressPalette.BandFor(s, percent, _band) : null;
        Color target = !hasValue ? Theme.TertiaryTextColor : green ? ProgressPalette.Charging : ProgressPalette.ColorOf(_band!.Value);
        SetColor(target, animate && _hasColor);

        // Colour-blind glyph: • amber, ! red (never for the charging green or no data).
        _cb.Text = !hasValue || green ? "" : _band == ProgressPalette.Band.Warn ? "•" : _band == ProgressPalette.Band.Bad ? "!" : "";

        // Charging: the bolt (pulsing), a check once full; no glyph (and no room for one) while unplugged.
        if (_batteryGlyphs)
        {
            bool icon = charging && hasValue;
            bool full = icon && whole >= 100;
            _glyph.Data = icon ? (full ? Icons.Check : Icons.Bolt) : null;
            _p.InsertScalar("bp", icon && !full ? 1 : 0);
        }

        // Critical breathing: eases in / out rather than switching.
        float cr = critical ? 1 : 0;
        if (!animate || reduced) { _p.StopAnimation("cr"); _p.InsertScalar("cr", cr); }
        else
        {
            var a = _c.CreateScalarKeyFrameAnimation();
            a.InsertKeyFrame(1, cr, EaseOut);
            a.Duration = TimeSpan.FromMilliseconds(Motion.Ms(P.ColorMs));
            _p.StartAnimation("cr", a);
        }
        Recompute(animate);
    }

    private void SetColor(Color target, bool animate)
    {
        if (_hasColor && target == _color) return;
        _color = target;
        _hasColor = true;
        var v = new Vector3(target.R, target.G, target.B);
        int ms = Reduced ? P.ReducedMs : P.ColorMs;
        if (!animate) { _p.StopAnimation("rgb"); _p.InsertVector3("rgb", v); _textBrush.Color = target; return; }
        var a = _c.CreateVector3KeyFrameAnimation();
        a.InsertKeyFrame(1, v, EaseOut);
        a.Duration = TimeSpan.FromMilliseconds(Motion.Ms(ms));
        _p.StartAnimation("rgb", a);
        var sb = new Storyboard();
        var ca = new ColorAnimation
        {
            To = target, Duration = TimeSpan.FromMilliseconds(ms), EnableDependentAnimation = true,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(ca, _textBrush);
        Storyboard.SetTargetProperty(ca, "Color");
        sb.Children.Add(ca);
        sb.Begin();
    }

    private CompositionEasingFunction EaseOut => Ease.Out(_c);

    /// <summary>The tint brightens briefly (a value change, or a Claude usage reset). Not in reduced motion.</summary>
    public void Flash(double peak, int ms)
    {
        if (Reduced || !ProgressAmbient.Running) return;
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, 0);
        a.InsertKeyFrame(0.3f, (float)(peak - P.TintOpacity), EaseOut);
        a.InsertKeyFrame(1, 0, EaseOut);
        a.Duration = TimeSpan.FromMilliseconds(Motion.Ms(ms));
        _p.StartAnimation("fl", a);
    }

    /// <summary>Performance mode or Windows animations off: simple ~150 ms fades and eases, no springs, breathing or flashes.</summary>
    public static bool Reduced => Motion.LowPower || !Anim.Enabled || NavigatorTuning.Reduced;

    // ---- Hover expansion ------------------------------------------------------------------------------------------
    /// <summary>The detail shown when widened ("2h 10m left"); null / empty: the pill doesn't widen.</summary>
    public void SetDetail(string? detail)
    {
        string text = string.IsNullOrEmpty(detail) ? "" : "·  " + detail;
        if (text == _detail.Text) return;
        _detail.Text = text;
        Recompute(animate: true);
    }

    public bool IsExpanded => _expanded;

    private bool IsCompact => _compact && _deviceGlyph != null;

    public void SetExpanded(bool expanded)
    {
        if (expanded == _expanded) return;
        _expanded = expanded;
        Retarget(animate: true);
    }

    private void Retarget(bool animate)
    {
        double target = _expanded ? _fullW : _baseW;
        if (!animate || !Anim.Enabled)
        {
            if (_ticking) { CompositionTarget.Rendering -= OnFrame; _ticking = false; }
            _easeStart = -1;
            _width.Snap(target);
            _w = target;
            ApplyWidth();
            return;
        }
        if (Math.Abs(target - _w) < 0.25 && !_ticking) { _width.Snap(target); _w = target; ApplyWidth(); return; }
        if (Reduced)
        {
            _easeFrom = _w; _easeTo = target; _easeStart = SpringModel.Now;
        }
        else
        {
            _easeStart = -1;
            if (Math.Abs(_width.Value - _w) > 0.5) _width.Snap(_w);
            _width.SetTarget(target, target >= _w ? P.Expand : P.Shrink);
        }
        StartTicking();
    }

    private void StartTicking()
    {
        if (_ticking) return;
        _ticking = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, object e)
    {
        double now = SpringModel.Now;
        bool done;
        if (_easeStart >= 0)
        {
            double t = Math.Clamp((now - _easeStart) * 1000 / P.ReducedMs, 0, 1);
            double k = 1 - Math.Pow(1 - t, 3);
            _w = _easeFrom + (_easeTo - _easeFrom) * k;
            done = t >= 1;
        }
        else
        {
            _w = Math.Max(Math.Min(_baseW, _width.Target) - 0.5, _width.Value); // a little overshoot below the target, never more
            done = _width.IsSettled;
            if (done) _w = _width.Target;
        }
        ApplyWidth();
        if (done) { CompositionTarget.Rendering -= OnFrame; _ticking = false; }
    }
}
