using System.Numerics;
using DynamicNotch.Mascots;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.UI;
using static DynamicNotch.Mascots.MascotEasing;
using M = DynamicNotch.Mascots.MascotMotion;

namespace DynamicNotch.Views;

/// <summary>
/// The tag under an orbiting agent, as in the spec's <c>.tag</c>: a dark translucent pill (rgba(26,26,26,.86), 1 px
/// rgba(255,255,255,.08) border, 6 px backdrop blur), the agent-coloured dot with its ping ring (1.8 s), and 11 px text,
/// at most 128 px of content. Long text scrolls like the spec's marquee (hold 1.4 s, easeInOutSine over ov/22 s clamped
/// 1.4–4.5 s, hold, fade out 0.18 s, jump, fade in 0.22 s) with 8 px edge fades only where text is hidden: the text is
/// drawn once per string (Win2D) and shown through a mask brush whose gradient stops move. All Composition: the panel
/// positions <see cref="Root"/> and calls <see cref="Marquee"/> each frame.
/// </summary>
internal sealed class ClaudeAgentTag
{
    private readonly Compositor _c;
    private readonly ContainerVisual _root;
    private readonly ShapeVisual _pill, _dot, _ping;
    private readonly CompositionRoundedRectangleGeometry _pillGeo;
    private readonly SpriteVisual _text;
    private readonly CompositionSurfaceBrush _textBrush;
    private readonly CompositionColorGradientStop _s1, _s2;
    private SpriteVisual? _blur;
    private CompositionGeometricClip? _blurClip;
    private CompositionDrawingSurface? _surface, _surfaceA, _surfaceB;
    private int _front;
    private string _shown = "";
    private double _textW, _lineH = 13, _scW, _scale = 1;
    private bool _pinging;

    // Marquee state (the spec's a.mqT / a.ov), plus the fade used when the text itself changes.
    private double _mqT, _ov;
    private string? _next;
    private double _swapT = -1;
    private double _pos;

    public ClaudeAgentTag(Compositor c, Color colour, double startPhase)
    {
        _c = c;
        _root = c.CreateContainerVisual();
        _mqT = startPhase;

        _pillGeo = c.CreateRoundedRectangleGeometry();
        var pillShape = c.CreateSpriteShape(_pillGeo);
        pillShape.FillBrush = c.CreateColorBrush(M.TagFill);
        pillShape.StrokeBrush = c.CreateColorBrush(M.TagBorder);
        pillShape.StrokeThickness = 1;
        _pill = c.CreateShapeVisual();
        _pill.Shapes.Add(pillShape);

        var dotGeo = c.CreateEllipseGeometry();
        dotGeo.Center = new Vector2((float)(M.TagDot / 2));
        dotGeo.Radius = new Vector2((float)(M.TagDot / 2));
        var dotShape = c.CreateSpriteShape(dotGeo);
        dotShape.FillBrush = c.CreateColorBrush(colour);
        _dot = c.CreateShapeVisual();
        _dot.Size = new Vector2((float)M.TagDot);
        _dot.Shapes.Add(dotShape);

        // The ping ring: inset −3 px around the dot, a 1.5 px border inside that box.
        float ps = (float)(M.TagDot + 2 * M.PingInset);
        var pingGeo = c.CreateEllipseGeometry();
        pingGeo.Center = new Vector2(ps / 2);
        pingGeo.Radius = new Vector2(ps / 2 - (float)M.PingStroke / 2);
        var pingShape = c.CreateSpriteShape(pingGeo);
        pingShape.StrokeBrush = c.CreateColorBrush(colour);
        pingShape.StrokeThickness = (float)M.PingStroke;
        _ping = c.CreateShapeVisual();
        _ping.Size = new Vector2(ps);
        _ping.CenterPoint = new Vector3(ps / 2, ps / 2, 0);
        _ping.Shapes.Add(pingShape);
        _ping.Opacity = 0;

        _textBrush = c.CreateSurfaceBrush();
        _textBrush.Stretch = CompositionStretch.None;
        _textBrush.HorizontalAlignmentRatio = 0;
        _textBrush.VerticalAlignmentRatio = 0;
        var mask = c.CreateLinearGradientBrush();
        mask.StartPoint = new Vector2(0, 0);
        mask.EndPoint = new Vector2(1, 0);
        var clear = Color.FromArgb(0, 0, 0, 0);
        var black = Color.FromArgb(255, 0, 0, 0);
        var s0 = c.CreateColorGradientStop(0, clear);
        _s1 = c.CreateColorGradientStop(0, black);
        _s2 = c.CreateColorGradientStop(1, black);
        var s3 = c.CreateColorGradientStop(1, clear);
        mask.ColorStops.Add(s0); mask.ColorStops.Add(_s1); mask.ColorStops.Add(_s2); mask.ColorStops.Add(s3);
        var masked = c.CreateMaskBrush();
        masked.Source = _textBrush;
        masked.Mask = mask;
        _text = c.CreateSpriteVisual();
        _text.Brush = masked;

        _root.Children.InsertAtTop(_pill);
        _root.Children.InsertAtTop(_ping);
        _root.Children.InsertAtTop(_dot);
        _root.Children.InsertAtTop(_text);
    }

    /// <summary>Dev (the lab probe): the slowest text redraw (ms) and how many there were since the last reset.</summary>
    public static double RenderMaxMs;
    public static int Renders;
    private static bool _renderFailedLogged;

    public ContainerVisual Root => _root;
    public double Width { get; private set; }
    public double Height { get; private set; }
    public string Text => _shown;

    /// <summary>Sets the text: at once the first time (or when <paramref name="animate"/> is false), else with the
    /// marquee's own fade (out 0.18 s, swap, in 0.22 s).</summary>
    public void SetText(string text, double scale, bool animate)
    {
        if (text == _shown && _next == null) return;
        if (_surface == null || !animate || _shown.Length == 0) { _next = null; _swapT = -1; Render(text, scale); return; }
        if (text == _next) return;
        _next = text;
        if (_swapT < 0) _swapT = 0;
    }

    /// <summary>Redraws the text for a new display scale (DPI).</summary>
    public void Rescale(double scale) { if (Math.Abs(scale - _scale) > 0.001 && _shown.Length > 0) Render(_shown, scale); }

    private void Render(string text, double scale)
    {
        long probeStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _shown = text;
        _scale = scale;
        try
        {
            var device = TagText.Device(_c);
            using var layout = TagText.Layout(text);
            _textW = layout.LayoutBounds.Width;
            _lineH = layout.LayoutBounds.Height;
            int pw = Math.Max(1, (int)Math.Ceiling(_textW * scale)), ph = Math.Max(1, (int)Math.Ceiling(_lineH * scale));
            // Double-buffered: the new text goes into the surface that isn't on screen. Redrawing the one the compositor
            // is showing makes it wait for the GPU (a measured 80 ms stall on the UI thread).
            int back = _surface == null ? 0 : 1 - _front;
            ref var target = ref back == 0 ? ref _surfaceA : ref _surfaceB;
            if (target == null) target = device.CreateDrawingSurface(new Size(pw, ph),
                Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
            else if (target.SizeInt32.Width != pw || target.SizeInt32.Height != ph) CanvasComposition.Resize(target, new Size(pw, ph));
            using (var ds = CanvasComposition.CreateDrawingSession(target, new Rect(0, 0, pw, ph), (float)(96 * scale)))
            {
                ds.Clear(Color.FromArgb(0, 0, 0, 0));
                ds.TextAntialiasing = CanvasTextAntialiasing.Grayscale;
                ds.DrawTextLayout(layout, 0, 0, M.TagText);
            }
            _surface = target;
            _front = back;
        }
        catch (Exception ex)
        {
            // The graphics device is busy or lost: the tag keeps its old text and gets this one at the next change.
            if (!_renderFailedLogged) { _renderFailedLogged = true; App.LogError(new InvalidOperationException("Agent tag text couldn't be drawn", ex)); }
            return;
        }
        _textBrush.Surface = _surface;
        Layout();
        _mqT = Math.Min(_mqT, 0); // a new text starts its cycle from the hold (the first one keeps its random phase)
        double probeMs = (System.Diagnostics.Stopwatch.GetTimestamp() - probeStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (probeMs > RenderMaxMs) RenderMaxMs = probeMs;
        Renders++;
    }

    /// <summary>The spec's box: border 1 + padding 3/9/3/7 around [dot 6, gap 6, text], content at most 128 px.</summary>
    private void Layout()
    {
        double content = Math.Min(M.TagMaxWidth, M.TagDot + M.TagGap + _textW);
        _scW = Math.Max(0, content - M.TagDot - M.TagGap);
        _ov = Math.Max(0, Math.Round(_textW) - Math.Round(_scW)); // scrollWidth − clientWidth (whole pixels, as the DOM reports)
        double inner = Math.Max(M.TagLineHeight, M.TagDot); // the spec's line box (11 px × normal line height)
        Width = 1 + M.TagPadLeft + content + M.TagPadRight + 1;
        Height = 1 + M.TagPadY + inner + M.TagPadY + 1;
        _pill.Size = new Vector2((float)Width, (float)Height);
        _pillGeo.Offset = new Vector2(0.5f, 0.5f);
        _pillGeo.Size = new Vector2((float)Width - 1, (float)Height - 1);
        _pillGeo.CornerRadius = new Vector2((float)(Height - 1) / 2);
        double cy = Height / 2;
        double left = 1 + M.TagPadLeft;
        _dot.Offset = new Vector3((float)left, (float)(cy - M.TagDot / 2), 0);
        float ps = (float)(M.TagDot + 2 * M.PingInset);
        _ping.Offset = new Vector3((float)(left + M.TagDot / 2 - ps / 2), (float)(cy - ps / 2), 0);
        _text.Offset = new Vector3((float)(left + M.TagDot + M.TagGap), (float)(cy - _lineH / 2), 0);
        _text.Size = new Vector2((float)_scW, (float)_lineH);
        if (_blur != null) { _blur.Size = _pill.Size; UpdateBlurClip(); }
        ApplyScroll(0, 1);
    }

    /// <summary>Compiles the tags' blur effect ahead of the first open.</summary>
    public static void Warm(Compositor c) => TagText.BlurFactory(c, new GaussianBlurEffect { BlurAmount = (float)M.TagBlur, BorderMode = EffectBorderMode.Hard, Source = new CompositionEffectSourceParameter("b") });

    /// <summary>The 6 px backdrop blur behind the pill (not in performance mode).</summary>
    public void SetBlur(bool on)
    {
        // Built once and then only shown or hidden: rebuilding the backdrop brush each time the page opened cost a frame.
        if (_blur != null) { _blur.IsVisible = on; return; }
        if (!on) return;
        try
        {
            var effect = new GaussianBlurEffect { BlurAmount = (float)M.TagBlur, BorderMode = EffectBorderMode.Hard, Source = new CompositionEffectSourceParameter("b") };
            var brush = TagText.BlurFactory(_c, effect).CreateBrush();
            brush.SetSourceParameter("b", _c.CreateBackdropBrush());
            _blur = _c.CreateSpriteVisual();
            _blur.Brush = brush;
            _blur.Size = _pill.Size;
            UpdateBlurClip();
            _root.Children.InsertAtBottom(_blur);
        }
        catch (Exception ex) { App.LogError(new InvalidOperationException("Tag blur unavailable", ex)); _blur = null; }
    }

    private void UpdateBlurClip()
    {
        if (_blur == null) return;
        var geo = _c.CreateRoundedRectangleGeometry();
        geo.Size = new Vector2((float)Width, (float)Height);
        geo.CornerRadius = new Vector2((float)Height / 2);
        _blurClip = _c.CreateGeometricClip(geo);
        _blur.Clip = _blurClip;
    }

    /// <summary>The dot's ping ring loops (scale .5→1.6, opacity .7→0, 1.8 s, cubic-bezier(.22,1,.36,1)) or stops.</summary>
    public void SetPing(bool on)
    {
        if (on == _pinging) return;
        _pinging = on;
        if (!on) { _ping.StopAnimation("Scale"); _ping.StopAnimation("Opacity"); _ping.Opacity = 0; return; }
        var ease = _c.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1), new Vector2(0.36f, 1));
        var s = _c.CreateVector3KeyFrameAnimation();
        s.InsertKeyFrame(0, new Vector3((float)M.PingFrom, (float)M.PingFrom, 1));
        s.InsertKeyFrame(1, new Vector3((float)M.PingTo, (float)M.PingTo, 1), ease);
        s.Duration = TimeSpan.FromSeconds(M.PingPeriod);
        s.IterationBehavior = AnimationIterationBehavior.Forever;
        var o = _c.CreateScalarKeyFrameAnimation();
        o.InsertKeyFrame(0, (float)M.PingOpacity);
        o.InsertKeyFrame(1, 0, ease);
        o.Duration = s.Duration;
        o.IterationBehavior = AnimationIterationBehavior.Forever;
        _ping.StartAnimation("Scale", s);
        _ping.StartAnimation("Opacity", o);
    }

    /// <summary>One frame of the marquee (the spec's <c>marquee(a, dt)</c>), and of a text change's fade.</summary>
    public void Marquee(double dt, bool scroll)
    {
        if (_swapT >= 0)
        {
            // Fade the current line out from where it shows, swap, fade the new one in from its start.
            _swapT += dt;
            if (_next != null && _swapT >= M.FadeOut) { string n = _next; _next = null; Render(n, _scale); _mqT = 0; _swapT = M.FadeOut; }
            if (_next != null) { ApplyScroll(_pos, 1 - Smooth(Cl(_swapT / M.FadeOut))); return; }
            double k = Cl((_swapT - M.FadeOut) / M.FadeIn);
            ApplyScroll(0, Smooth(k));
            if (k >= 1) _swapT = -1;
            return;
        }
        double ov = scroll ? _ov : 0;
        _mqT += dt;
        if (ov <= 1) { ApplyScroll(0, 1); return; }
        double mv = Math.Min(M.ScrollMax, Math.Max(M.ScrollMin, ov / M.ScrollRate));
        double cyc = M.Hold + mv + M.Hold + M.FadeOut + M.FadeIn;
        double u = ((_mqT % cyc) + cyc) % cyc;
        double pos, op = 1;
        if (u < M.Hold) pos = 0;
        else if (u < M.Hold + mv) pos = ov * InOutSine((u - M.Hold) / mv);
        else if (u < 2 * M.Hold + mv) pos = ov;
        else if (u < 2 * M.Hold + mv + M.FadeOut) { pos = ov; op = 1 - Smooth((u - 2 * M.Hold - mv) / M.FadeOut); }
        else { pos = 0; op = Smooth((u - 2 * M.Hold - mv - M.FadeOut) / M.FadeIn); }
        ApplyScroll(pos, op);
    }

    private double _lastL = -1, _lastR = -1;

    private void ApplyScroll(double pos, double op)
    {
        _pos = pos;
        double ov = _ov;
        bool trimmed = !M.ScrollingTags && ov > 1;
        // translateX(−pos), in whole surface pixels' worth of DIPs so glyphs don't shimmer between frames.
        float s = (float)_scale;
        _textBrush.TransformMatrix = Matrix3x2.CreateScale(1 / s) * Matrix3x2.CreateTranslation((float)-pos, 0);
        _text.Opacity = (float)op;
        double l = trimmed ? 0 : Math.Min(M.Edge, pos), r = trimmed ? M.Edge : Math.Min(M.Edge, Math.Max(0, ov - pos));
        if (ov <= 1) l = r = 0;
        if (Math.Abs(l - _lastL) < 0.01 && Math.Abs(r - _lastR) < 0.01) return;
        _lastL = l; _lastR = r;
        float w = (float)Math.Max(1, _scW);
        float a = (float)Math.Clamp(l / w, 0, 1), b = (float)Math.Clamp(1 - r / w, 0, 1);
        if (b < a) b = a;
        _s1.Offset = a;
        _s2.Offset = b;
    }

    public void Dispose()
    {
        _root.Dispose();
        _surfaceA?.Dispose();
        _surfaceB?.Dispose();
    }
}

/// <summary>The tags' shared text format, drawing device and blur effect factory.</summary>
internal static class TagText
{
    private static readonly Dictionary<Compositor, CompositionGraphicsDevice> Devices = new();
    private static readonly Dictionary<Compositor, CompositionEffectFactory> Blurs = new();
    private static CanvasTextFormat? _format;
    private static string? _family;

    public static CompositionGraphicsDevice Device(Compositor c)
    {
        if (!Devices.TryGetValue(c, out var d)) Devices[c] = d = CanvasComposition.CreateCompositionGraphicsDevice(c, CanvasDevice.GetSharedDevice());
        return d;
    }

    public static CompositionEffectFactory BlurFactory(Compositor c, GaussianBlurEffect effect)
    {
        if (!Blurs.TryGetValue(c, out var f)) Blurs[c] = f = c.CreateEffectFactory(effect);
        return f;
    }

    /// <summary>11 px text in the notch's font, letter-spacing .01em, on one line.</summary>
    public static CanvasTextLayout Layout(string text)
    {
        string family = FamilyFor(Design.Theme.Font.Source);
        if (_format == null || family != _family)
        {
            _family = family;
            _format = new CanvasTextFormat
            {
                FontFamily = family, FontSize = (float)M.TagFont, WordWrapping = CanvasWordWrapping.NoWrap,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            };
        }
        var layout = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), text, _format, 10000, 1000);
        if (text.Length > 0) layout.SetCharacterSpacing(0, text.Length, 0, (float)(M.TagFont * M.TagLetterSpacing), 0);
        return layout;
    }

    private static readonly Dictionary<string, string> Families = new();

    /// <summary>
    /// The XAML font source ("ms-appx:///Assets/Fonts/Inter-Regular.ttf#Inter, Segoe UI Variable Text, Segoe UI") as a
    /// family Win2D can load: the bundled file by its path when it loads, else the first system family.
    /// </summary>
    private static string FamilyFor(string source)
    {
        if (Families.TryGetValue(source, out var known)) return known;
        string result = "Segoe UI Variable Text";
        foreach (var part in source.Split(','))
        {
            string p = part.Trim();
            if (p.Length == 0) continue;
            if (p.StartsWith("ms-appx:///", StringComparison.OrdinalIgnoreCase))
            {
                int hash = p.IndexOf('#');
                if (hash < 0) continue;
                string rel = p["ms-appx:///".Length..hash].Replace('/', System.IO.Path.DirectorySeparatorChar);
                string file = System.IO.Path.Combine(AppContext.BaseDirectory, rel);
                foreach (var candidate in new[] { p, new Uri(file).AbsoluteUri + p[hash..] })
                {
                    try
                    {
                        using var set = new CanvasFontSet(new Uri(candidate[..candidate.IndexOf('#')]));
                        if (set.Fonts.Count > 0) { result = candidate; goto done; }
                    }
                    catch { }
                }
                continue;
            }
            result = p;
            break;
        }
        done:
        Families[source] = result;
        return result;
    }
}
