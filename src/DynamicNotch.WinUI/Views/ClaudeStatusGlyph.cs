using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace DynamicNotch.Views;

public enum ClaudeGlyphState { Pending, Active, Running, Done }

/// <summary>
/// The status mark of a task or agent row on the Claude page, one shape that morphs between states instead of being
/// swapped: a small hollow circle (pending) fills to a ring with a core (in progress) or turns into a spinning arc
/// (a running agent); when it finishes, the arc closes into a full circle, the circle shrinks away and a green tick
/// draws itself in from the left with a small pop. Every value is a spring on one property set, so a change mid-morph
/// turns around from where it is. The spinner turns only while <see cref="SetLive"/> says the page is on screen.
/// </summary>
public sealed class ClaudeStatusGlyph : Grid
{
    private const float Size = (float)ClaudeMotion.GlyphBox, Radius = 5.6f, Stroke = 1.5f, Core = 3.2f;
    private static readonly SpringPreset Shape = SpringPreset.FromResponse(0.34, 0.8);
    private static readonly SpringPreset Close = SpringPreset.FromResponse(0.26, 1.0);

    private readonly Compositor _c;
    private readonly CompositionPropertySet _p;
    // cs: circle scale · co: circle opacity · trim: arc length · ta: track (full ring) opacity · core: core dot scale · tk: tick
    private readonly CompSpring _cs, _co, _trim, _ta, _core, _tk;
    private readonly ShapeVisual _shapes;
    private readonly CompositionColorBrush _arcBrush, _trackBrush, _coreBrush;
    private readonly VectorIcon _tick = new() { Data = Icons.Check, Size = 12 };
    private readonly InsetClip _tickClip;
    private ClaudeGlyphState? _state;
    private bool _live, _spinning;
    private double _spinStart, _spinPeriod = 1;

    public ClaudeStatusGlyph()
    {
        Width = Height = Size;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        _c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _p = _c.CreatePropertySet();
        _cs = new CompSpring(_p, "cs", Shape, 0.75);
        _co = new CompSpring(_p, "co", Shape, 1);
        _trim = new CompSpring(_p, "trim", Shape, 0);
        _ta = new CompSpring(_p, "ta", Shape, 1);
        _core = new CompSpring(_p, "core", Shape, 0);
        _tk = new CompSpring(_p, "tk", Shape, 0);
        _p.InsertScalar("pop", 0);

        _shapes = _c.CreateShapeVisual();
        _shapes.Size = new Vector2(Size);
        _shapes.CenterPoint = new Vector3(Size / 2, Size / 2, 0);
        var centre = new Vector2(Size / 2);
        var track = _c.CreateEllipseGeometry();
        track.Center = centre;
        track.Radius = new Vector2(Radius);
        _trackBrush = _c.CreateColorBrush(Theme.TertiaryText.Color);
        var trackShape = _c.CreateSpriteShape(track);
        trackShape.StrokeBrush = _trackBrush;
        trackShape.StrokeThickness = Stroke;
        _shapes.Shapes.Add(trackShape);
        var arc = _c.CreateEllipseGeometry();
        arc.Center = centre;
        arc.Radius = new Vector2(Radius);
        _arcBrush = _c.CreateColorBrush(ClaudeMotion.Working);
        var arcShape = _c.CreateSpriteShape(arc);
        arcShape.StrokeBrush = _arcBrush;
        arcShape.StrokeThickness = Stroke;
        arcShape.StrokeStartCap = arcShape.StrokeEndCap = CompositionStrokeCap.Round;
        _shapes.Shapes.Add(arcShape);
        var core = _c.CreateEllipseGeometry();
        core.Center = centre;
        _coreBrush = _c.CreateColorBrush(ClaudeMotion.Working);
        var coreShape = _c.CreateSpriteShape(core);
        coreShape.FillBrush = _coreBrush;
        _shapes.Shapes.Add(coreShape);

        arc.StartAnimation("TrimEnd", Anim.Expr(_c, "Clamp(p.trim, 0, 1)", ("p", _p)));
        core.StartAnimation("Radius", Anim.Expr(_c, $"Vector2(Max(0, p.core) * {Anim.F(Core)}, Max(0, p.core) * {Anim.F(Core)})", ("p", _p)));
        SetTrackColour(Theme.TertiaryText.Color);
        _shapes.StartAnimation("Scale", Anim.Expr(_c, "Vector3(Max(0, p.cs), Max(0, p.cs), 1)", ("p", _p)));
        _shapes.StartAnimation("Opacity", Anim.Expr(_c, "Clamp(p.co, 0, 1)", ("p", _p)));
        _shapes.RotationAngleInDegrees = -90;
        ElementCompositionPreview.SetElementChildVisual(this, _shapes);

        _tick.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(ClaudeMotion.Done);
        _tick.HorizontalAlignment = HorizontalAlignment.Center;
        _tick.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_tick);
        var tv = Anim.VisualOf(_tick);
        tv.CenterPoint = new Vector3(6, 6, 0);
        tv.StartAnimation("Opacity", Anim.Expr(_c, "Clamp(p.tk * 3, 0, 1)", ("p", _p)));
        tv.StartAnimation("Scale", Anim.Expr(_c, "Vector3(0.7 + 0.3 * Clamp(p.tk, 0, 1.2) + 0.2 * p.pop, 0.7 + 0.3 * Clamp(p.tk, 0, 1.2) + 0.2 * p.pop, 1)", ("p", _p)));
        _tickClip = _c.CreateInsetClip();
        _tickClip.RightInset = 12;
        tv.Clip = _tickClip;
    }

    /// <summary>The track's colour: its alpha comes from the "ta" spring.</summary>
    private void SetTrackColour(Color c)
    {
        var e = Anim.Expr(_c, "ColorRGB(Clamp(p.ta, 0, 1) * TA, TR, TG, TB)", ("p", _p));
        e.SetScalarParameter("TA", c.A);
        e.SetScalarParameter("TR", c.R);
        e.SetScalarParameter("TG", c.G);
        e.SetScalarParameter("TB", c.B);
        _trackBrush.StartAnimation("Color", e);
    }

    /// <summary>The page is on screen: the spinner may turn.</summary>
    public void SetLive(bool live)
    {
        _live = live;
        UpdateSpin();
    }

    public void Set(ClaudeGlyphState state, bool animate)
    {
        if (state == _state) return;
        var from = _state;
        _state = state;
        animate &= !ClaudeMotion.Plain && from != null;
        var preset = ClaudeMotion.Spring(Shape);
        void To(CompSpring s, double v, SpringPreset? p = null, double delay = 0)
        {
            if (animate) s.SetTarget(v, p ?? preset, delay); else s.Snap(v);
        }

        switch (state)
        {
            case ClaudeGlyphState.Pending:
                SetTrackColour(Theme.TertiaryText.Color);
                To(_cs, 0.75); To(_co, 1); To(_ta, 1); To(_trim, 0); To(_core, 0); To(_tk, 0, Close);
                HideTick();
                break;
            case ClaudeGlyphState.Active:
                SetTrackColour(Color.FromArgb(0x66, ClaudeMotion.Working.R, ClaudeMotion.Working.G, ClaudeMotion.Working.B));
                _arcBrush.Color = ClaudeMotion.Working;
                To(_cs, 1); To(_co, 1); To(_ta, 1); To(_trim, 0); To(_core, 1, delay: animate ? 0.05 : 0); To(_tk, 0, Close);
                HideTick();
                break;
            case ClaudeGlyphState.Running:
                _arcBrush.Color = ClaudeMotion.Working;
                SetTrackColour(Theme.TrackColor);
                To(_cs, 1); To(_co, 1); To(_ta, 1); To(_trim, 0.3); To(_core, 0); To(_tk, 0, Close);
                HideTick();
                break;
            case ClaudeGlyphState.Done:
                // The arc closes into a full ring in the done colour, then the ring shrinks away as the tick draws in.
                _arcBrush.Color = ClaudeMotion.Done;
                if (!animate)
                {
                    _trim.Snap(1); _cs.Snap(0); _co.Snap(0); _core.Snap(0); _tk.Snap(1);
                    _tickClip.StopAnimation("RightInset");
                    _tickClip.RightInset = 0;
                    break;
                }
                bool closing = from is ClaudeGlyphState.Active or ClaudeGlyphState.Running;
                double wait = closing ? 0.16 : 0;
                To(_trim, 1, Close);
                To(_core, 0, Close);
                To(_ta, 0, Close);
                To(_cs, 0.35, Close, wait);
                To(_co, 0, Close, wait);
                To(_tk, 1, preset, wait);
                DrawTick(wait);
                break;
        }
        UpdateSpin();
    }

    private void HideTick()
    {
        _tickClip.StopAnimation("RightInset");
        _tickClip.RightInset = 12;
        _p.StopAnimation("pop");
        _p.InsertScalar("pop", 0);
    }

    private void DrawTick(double delay)
    {
        var ease = _c.CreateCubicBezierEasingFunction(new Vector2(0.3f, 0.1f), new Vector2(0.2f, 1));
        var draw = _c.CreateScalarKeyFrameAnimation();
        draw.InsertKeyFrame(0, 12);
        draw.InsertKeyFrame(1, 0, ease);
        draw.Duration = TimeSpan.FromSeconds(ClaudeMotion.Seconds(0.26));
        draw.DelayTime = TimeSpan.FromSeconds(delay);
        draw.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        _tickClip.StartAnimation("RightInset", draw);
        if (!ClaudeMotion.Rich) return;
        var pop = _c.CreateScalarKeyFrameAnimation();
        pop.InsertKeyFrame(0, 0);
        pop.InsertKeyFrame(0.45f, 1, ease);
        pop.InsertKeyFrame(1, 0, ease);
        pop.Duration = TimeSpan.FromSeconds(ClaudeMotion.Seconds(0.32));
        pop.DelayTime = TimeSpan.FromSeconds(delay + ClaudeMotion.Seconds(0.18));
        _p.StartAnimation("pop", pop);
    }

    private void UpdateSpin()
    {
        bool want = _live && _state == ClaudeGlyphState.Running && !ClaudeMotion.Plain;
        if (want == _spinning) return;
        _spinning = want;
        if (!want)
        {
            // Stop where the turn is (worked out from when it started), so the arc never jumps; it then closes into a
            // full ring, which looks the same at any angle.
            double turns = (SpringModel.Now - _spinStart) / _spinPeriod;
            _shapes.StopAnimation("RotationAngleInDegrees");
            _shapes.RotationAngleInDegrees = (float)(-90 + 360 * (turns - Math.Floor(turns)));
            return;
        }
        _spinStart = SpringModel.Now;
        _spinPeriod = Math.Max(0.05, ClaudeMotion.Seconds(ClaudeMotion.SpinPeriod));
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, -90);
        a.InsertKeyFrame(1, 270, _c.CreateLinearEasingFunction());
        a.Duration = TimeSpan.FromSeconds(ClaudeMotion.Seconds(ClaudeMotion.SpinPeriod));
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        _shapes.StartAnimation("RotationAngleInDegrees", a);
    }
}
