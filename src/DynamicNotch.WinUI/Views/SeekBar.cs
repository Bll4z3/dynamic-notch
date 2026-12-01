using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// Seekable progress bar: a thin rounded track that thickens on hover and grows a draggable handle, both with springs.
/// The hit area reaches well above and below the track (it takes no extra room in the layout), so the bar is easy to
/// grab. Pressing grabs it: the handle grows further and gets a soft accent halo, a small bubble above it shows the time
/// you'd jump to, and the fill follows the pointer exactly (the player's own updates are ignored meanwhile, so nothing
/// jumps back under the pointer). The position is committed on release. The fill is the music page's album-art accent,
/// blended between tracks. Drawn by the compositor: the track, fill, handle and bubble follow a few scalars ("W" width,
/// "V" value, "H" hover, "D" dragging, "B" bubble width) through expressions.
/// </summary>
public sealed class SeekBar : Grid
{
    /// <summary>Extra grab area above and below the drawn bar (negative margins keep the layout unchanged).</summary>
    private const double HitPad = 7;
    private const double BarHeight = Theme.SeekHeight + 2 * HitPad;

    private readonly CompositionPropertySet _p;
    private readonly CompSpring _hover, _drag;
    private readonly CompositionLinearGradientBrush _fillBrush;
    private readonly CompositionColorGradientStop _stopA, _stopB;
    private readonly CompositionColorBrush _haloBrush;
    private bool _followAccent = true;
    private readonly ShapeVisual _shapes;
    private readonly Border _bubble = new();
    private readonly TextBlock _bubbleText = new();
    private bool _dragging, _seekable = true, _over;
    private double _value, _dragValue;

    public SeekBar()
    {
        Height = BarHeight;
        Margin = new Thickness(0, -HitPad, 0, -HitPad);
        Background = Theme.TransparentBrush; // the whole (padded) height is the hit area
        var c = ElementCompositionPreview.GetElementVisual(this).Compositor;

        _p = c.CreatePropertySet();
        _p.InsertScalar("W", 0);
        _p.InsertScalar("V", 0);
        _p.InsertScalar("B", 40);
        _p.InsertScalar("Seekable", 1);
        _hover = new CompSpring(_p, "H", Motion.Hover, 0, precision: 0.5);
        _drag = new CompSpring(_p, "D", Motion.Press, 0, precision: 0.5);

        _shapes = c.CreateShapeVisual();
        // Thickness: thin at rest, thicker on hover, a touch more while dragging.
        string t = $"({Anim.F(Theme.SeekThickness)} + {Anim.F(Theme.SeekThicknessHover - Theme.SeekThickness)} * Clamp(S.H, 0, 1.2) + 1 * Clamp(S.D, 0, 1))";
        string mid = Anim.F(BarHeight / 2);

        var track = c.CreateRoundedRectangleGeometry();
        Bind(track, "Size", $"Vector2(S.W, {t})");
        Bind(track, "Offset", $"Vector2(0, {mid} - {t} / 2)");
        Bind(track, "CornerRadius", $"Vector2({t} / 2, {t} / 2)");
        var trackShape = c.CreateSpriteShape(track);
        trackShape.FillBrush = c.CreateColorBrush(Theme.TrackColor);
        _shapes.Shapes.Add(trackShape);

        var fill = c.CreateRoundedRectangleGeometry();
        Bind(fill, "Size", $"Vector2(S.V > 0 ? Max({t}, S.W * S.V) : 0, {t})");
        Bind(fill, "Offset", $"Vector2(0, {mid} - {t} / 2)");
        Bind(fill, "CornerRadius", $"Vector2({t} / 2, {t} / 2)");
        // Accent gradient fill: base colour at the start, the light tint at the playhead (absolute mapping, so
        // the brightest point always rides the leading edge as the fill grows).
        var pal = AccentPalette.From(Theme.AccentColor);
        _haloBrush = c.CreateColorBrush(WithAlpha(pal.Light, 0x55)); // before AccentBinding.Track (it paints at once)
        _stopA = c.CreateColorGradientStop(0, pal.Base);
        _stopB = c.CreateColorGradientStop(1, pal.Light);
        _fillBrush = c.CreateLinearGradientBrush();
        _fillBrush.MappingMode = CompositionMappingMode.Absolute;
        _fillBrush.ColorStops.Add(_stopA);
        _fillBrush.ColorStops.Add(_stopB);
        _fillBrush.StartPoint = Vector2.Zero;
        var end = c.CreateExpressionAnimation("Vector2(Max(1, S.W * S.V), 0)");
        end.SetReferenceParameter("S", _p);
        _fillBrush.StartAnimation("EndPoint", end);
        // With no artwork the fill follows the live accent (including its cross-fades).
        AccentBinding.Track(_fillBrush, (_, p) => { if (_followAccent) Paint(p, animate: false); });
        var fillShape = c.CreateSpriteShape(fill);
        fillShape.FillBrush = _fillBrush;
        _shapes.Shapes.Add(fillShape);

        // Handle: grows in on hover, grows further while dragging; a soft accent halo rings it while held.
        string hr = $"({Anim.F(Theme.SeekHandleSize / 2)} * (Clamp(S.H, 0, 1.1) + 0.35 * Clamp(S.D, 0, 1.2)) * S.Seekable)";
        string cx = $"Clamp(S.W * S.V, {hr}, Max({hr}, S.W - {hr}))";
        var halo = c.CreateEllipseGeometry();
        Bind(halo, "Radius", $"Vector2({hr} + 5 * Clamp(S.D, 0, 1), {hr} + 5 * Clamp(S.D, 0, 1))");
        Bind(halo, "Center", $"Vector2({cx}, {mid})");
        var haloShape = c.CreateSpriteShape(halo);
        haloShape.FillBrush = _haloBrush;
        _shapes.Shapes.Add(haloShape);
        var handle = c.CreateEllipseGeometry();
        Bind(handle, "Radius", $"Vector2({hr}, {hr})");
        Bind(handle, "Center", $"Vector2({cx}, {mid})");
        var handleShape = c.CreateSpriteShape(handle);
        handleShape.FillBrush = c.CreateColorBrush(Theme.PrimaryTextColor);
        _shapes.Shapes.Add(handleShape);

        ElementCompositionPreview.SetElementChildVisual(this, _shapes);
        SizeChanged += (_, e) =>
        {
            _shapes.Size = new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height);
            _p.InsertScalar("W", (float)e.NewSize.Width);
        };

        // Time bubble above the handle while dragging.
        _bubbleText.FontFamily = Theme.NumberFontFor(FontWeights.Bold);
        _bubbleText.FontWeight = FontWeights.Bold;
        _bubbleText.FontSize = Theme.FontCaption;
        _bubbleText.Foreground = Theme.PrimaryText;
        Typography.SetNumeralAlignment(_bubbleText, FontNumeralAlignment.Tabular);
        _bubble.Child = _bubbleText;
        _bubble.Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1E, 0x1E, 0x22));
        _bubble.BorderBrush = Theme.HighlightBorderBrush;
        _bubble.BorderThickness = new Thickness(1);
        _bubble.Padding = new Thickness(7, 2, 7, 3);
        _bubble.CornerRadius = new CornerRadius(8);
        _bubble.HorizontalAlignment = HorizontalAlignment.Left;
        _bubble.VerticalAlignment = VerticalAlignment.Top;
        _bubble.Margin = new Thickness(0, -14, 0, 0);
        _bubble.IsHitTestVisible = false;
        _bubble.SizeChanged += (_, e) => _p.InsertScalar("B", (float)e.NewSize.Width);
        Children.Add(_bubble);
        var bv = Anim.VisualOf(_bubble, translation: true);
        Motions.CentreOrigin(_bubble);
        bv.StartAnimation("Opacity", Bound("Clamp(S.D, 0, 1)"));
        bv.StartAnimation("Translation", Bound("Vector3(Clamp(S.W * S.V - S.B / 2, -6, Max(-6, S.W - S.B + 6)), (1 - Clamp(S.D, 0, 1)) * 5, 0)"));
        bv.StartAnimation("Scale", Bound("Vector3(0.85 + 0.15 * Clamp(S.D, 0, 1), 0.85 + 0.15 * Clamp(S.D, 0, 1), 1)"));

        PointerEntered += (_, _) => { _over = true; if (_seekable) _hover.SetTarget(1, Motion.Hover); };
        PointerExited += (_, _) => { _over = false; if (!_dragging) _hover.SetTarget(0, Motion.Hover); };
        PointerPressed += OnPressed;
        PointerMoved += (_, e) => { if (_dragging) Update(e); };
        PointerReleased += OnReleased;
        PointerCaptureLost += (_, _) => { if (_dragging) EndDrag(); };

        void Bind(CompositionObject o, string prop, string expr) => o.StartAnimation(prop, Bound(expr));
        ExpressionAnimation Bound(string expr)
        {
            var e = c.CreateExpressionAnimation(expr);
            e.SetReferenceParameter("S", _p);
            return e;
        }
    }

    public event Action? ScrubStarted;
    public event Action<double>? Scrubbing;
    public event Action<double>? ScrubCommitted;

    /// <summary>Turns a position (0..1) into the bubble's text while dragging (e.g. "1:42"). Null: no bubble.</summary>
    public Func<double, string>? PreviewText { get; set; }

    public double Value
    {
        get => _value;
        set
        {
            double previous = _value;
            _value = value;
            if (_dragging) return; // the pointer owns the bar while it's held
            float v = (float)Math.Clamp(value, 0, 1);
            // Small forward steps (the playback clock ticks every 250 ms) glide linearly to the next value, so
            // the fill moves continuously; jumps (a seek, a new track) land at once.
            double step = value - previous;
            if (Anim.Enabled && step > 0 && step < 0.02)
            {
                var a = _p.Compositor.CreateScalarKeyFrameAnimation();
                a.InsertKeyFrame(1, v, _p.Compositor.CreateLinearEasingFunction());
                a.Duration = TimeSpan.FromMilliseconds(Motion.SeekGlideMs);
                _p.StartAnimation("V", a);
            }
            else
            {
                _p.StopAnimation("V");
                _p.InsertScalar("V", v);
            }
        }
    }

    public bool IsSeekable
    {
        get => _seekable;
        set { _seekable = value; _p.InsertScalar("Seekable", value ? 1 : 0); if (!value) _hover.SetTarget(0, Motion.Hover); }
    }

    /// <summary>Blends the fill to a new accent colour (~0.7 s, like the WPF ring/accent spring).</summary>
    public void SetAccent(Color color, bool animate)
    {
        _followAccent = false;
        Paint(AccentPalette.From(color), animate);
    }

    /// <summary>Follows the live accent palette (no artwork to take a colour from).</summary>
    public void FollowAccent()
    {
        _followAccent = true;
        Paint(Theme.Palette, animate: false);
    }

    private void Paint(AccentPalette p, bool animate)
    {
        _haloBrush.Color = WithAlpha(p.Light, 0x55);
        foreach (var (stop, color) in new[] { (_stopA, p.Base), (_stopB, p.Light) })
        {
            if (!animate || !Anim.Enabled) { stop.StopAnimation("Color"); stop.Color = color; continue; }
            var a = stop.Compositor.CreateColorKeyFrameAnimation();
            a.InsertKeyFrame(1, color);
            a.Duration = TimeSpan.FromMilliseconds(Services.ThemeService.AlbumFadeMs);
            stop.StartAnimation("Color", a);
        }
    }

    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!_seekable) return;
        _dragging = true;
        CapturePointer(e.Pointer);
        _p.StopAnimation("V"); // a running glide must not pull the fill away from the pointer
        _hover.SetTarget(1, Motion.Hover);
        _drag.SetTarget(PreviewText != null ? 1 : 0.6, Motion.Press);
        ScrubStarted?.Invoke();
        Update(e);
        e.Handled = true;
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        ReleasePointerCapture(e.Pointer);
        EndDrag();
        e.Handled = true;
    }

    private void EndDrag()
    {
        _dragging = false;
        _drag.SetTarget(0, Motion.Press);
        if (!_over) _hover.SetTarget(0, Motion.Hover);
        // The bar stays where it was let go: the seek is shown at once (the player confirms it later), so nothing jumps back.
        _value = _dragValue;
        ScrubCommitted?.Invoke(_dragValue);
    }

    private void Update(PointerRoutedEventArgs e)
    {
        _dragValue = ActualWidth > 0 ? Math.Clamp(e.GetCurrentPoint(this).Position.X / ActualWidth, 0, 1) : 0;
        _p.InsertScalar("V", (float)_dragValue);
        if (PreviewText != null) _bubbleText.Text = PreviewText(_dragValue);
        Scrubbing?.Invoke(_dragValue);
    }
}
