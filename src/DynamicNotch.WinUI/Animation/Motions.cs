using System.Numerics;
using DynamicNotch.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace DynamicNotch.Animation;

/// <summary>
/// The WPF app's motion behaviours (press squash, hover fade, pop in, leave, staggered entrances),
/// played by the compositor: each is a <see cref="CompSpring"/> on a small property set that the
/// element's visual follows through an expression.
/// </summary>
public static class Motions
{
    /// <summary>Spring-driven 0..1 value on its own property set ("v").</summary>
    public static (CompSpring spring, CompositionPropertySet set) Value(Compositor c, SpringPreset preset, double initial, double precision = 1)
    {
        var set = c.CreatePropertySet();
        return (new CompSpring(set, "v", preset, initial, precision), set);
    }

    /// <summary>Keeps the visual's centre point at the element's centre (for scale animations).</summary>
    public static void CentreOrigin(FrameworkElement el)
    {
        var v = Anim.VisualOf(el);
        void Set() => v.CenterPoint = new Vector3((float)el.ActualWidth / 2, (float)el.ActualHeight / 2, 0);
        el.SizeChanged += (_, _) => Set();
        Set();
    }

    /// <summary>Button press squash: shrinks to ~0.92 on press, springs back on release.</summary>
    public static void PressScale(FrameworkElement el, Func<bool>? enabled = null)
    {
        var visual = Anim.VisualOf(el);
        var (spring, set) = Value(visual.Compositor, Motion.Press, 1);
        CentreOrigin(el);
        visual.StartAnimation("Scale", Anim.Expr(visual.Compositor, "Vector3(p.v, p.v, 1)", ("p", set)));
        el.PointerPressed += (_, _) => { if (enabled?.Invoke() != false) spring.SetTarget(Motion.ButtonPressScale, Motion.Press); };
        el.PointerReleased += (_, _) => spring.SetTarget(1, Motion.Press);
        el.PointerExited += (_, _) => spring.SetTarget(1, Motion.Press);
        el.PointerCaptureLost += (_, _) => spring.SetTarget(1, Motion.Press);
    }

    /// <summary>When layout moves <paramref name="el"/> (a reorder, a neighbour removed), it glides to its new spot.</summary>
    public static void SlideIntoPlace(UIElement el, double ms = 260)
    {
        var v = Anim.VisualOf(el);
        var c = v.Compositor;
        var offset = c.CreateVector3KeyFrameAnimation();
        offset.Target = "Offset";
        offset.InsertExpressionKeyFrame(1, "this.FinalValue", c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.2f, 0.9f), new System.Numerics.Vector2(0.3f, 1f)));
        offset.Duration = TimeSpan.FromMilliseconds(ms);
        var set = c.CreateImplicitAnimationCollection();
        set["Offset"] = offset;
        v.ImplicitAnimations = set;
    }

    /// <summary>
    /// Like <see cref="SlideIntoPlace"/>, but the glide is a spring (a natural-motion animation, so an interrupted glide
    /// keeps its speed and turns around smoothly). Its period and damping come from <paramref name="preset"/> after the
    /// feel / speed settings (<see cref="Motion.Tune"/>).
    /// </summary>
    public static void SpringIntoPlace(UIElement el, SpringPreset preset)
    {
        // The spring's 0 → 1 curve as expression keyframes between where the visual is (StartingValue) and where layout
        // put it (FinalValue): it always lands on the new spot, from wherever an earlier glide had got to. (A natural-motion
        // implicit animation without an explicit FinalValue doesn't follow layout and can leave the visual behind.)
        var v = Anim.VisualOf(el);
        var c = v.Compositor;
        var model = new SpringModel(preset, 0) { Precision = 0.5 };
        model.SetTarget(1);
        double d = Math.Max(0.05, model.SettleDuration());
        double start = SpringModel.Now;
        var linear = c.CreateLinearEasingFunction();
        var glide = c.CreateVector3KeyFrameAnimation();
        glide.Target = "Offset";
        const int keys = 30;
        for (int i = 1; i < keys; i++)
        {
            float t = (float)i / keys;
            glide.InsertExpressionKeyFrame(t, $"this.StartingValue + (this.FinalValue - this.StartingValue) * {Anim.F(model.ValueAt(start + d * t))}", linear);
        }
        glide.InsertExpressionKeyFrame(1, "this.FinalValue", linear);
        glide.Duration = TimeSpan.FromSeconds(d);
        var set = c.CreateImplicitAnimationCollection();
        set["Offset"] = glide;
        v.ImplicitAnimations = set;
    }

    /// <summary>
    /// Hover lift: the element rises <paramref name="dy"/> DIPs (a spring on Translation.Y) while the pointer is over it,
    /// and settles back when it leaves or is pressed. <paramref name="enabled"/> is read on each hover (e.g. the
    /// animation intensity), so turning it off never leaves an element lifted.
    /// </summary>
    public static void HoverLift(UIElement el, Func<double> dy, Func<bool>? enabled = null)
    {
        var visual = VisualWithTranslation(el);
        var (spring, set) = Value(visual.Compositor, Motion.Hover, 0, precision: 10);
        visual.StartAnimation("Translation", Anim.Expr(visual.Compositor, "Vector3(0, -p.v, 0)", ("p", set)));
        el.PointerEntered += (_, _) => { if (enabled?.Invoke() != false) spring.SetTarget(dy(), Motion.Hover); };
        el.PointerExited += (_, _) => spring.SetTarget(0, Motion.Hover);
        el.PointerCaptureLost += (_, _) => spring.SetTarget(0, Motion.Hover);
        el.PointerPressed += (_, _) => spring.SetTarget(0, Motion.Press);
    }

    private static Visual VisualWithTranslation(UIElement el) => Anim.VisualOf(el, translation: true);

    /// <summary>A hover fill whose opacity springs 0 ⇄ 1 while <paramref name="source"/> is under the pointer.</summary>
    public static CompSpring HoverFade(UIElement source, UIElement fill, Func<bool>? enabled = null)
    {
        fill.IsHitTestVisible = false;
        var visual = Anim.VisualOf(fill);
        var (spring, set) = Value(visual.Compositor, Motion.Hover, 0);
        visual.StartAnimation("Opacity", Anim.Expr(visual.Compositor, "Clamp(p.v, 0, 1)", ("p", set)));
        source.PointerEntered += (_, _) => { if (enabled?.Invoke() != false) spring.SetTarget(1, Motion.Hover); };
        source.PointerExited += (_, _) => spring.SetTarget(0, Motion.Hover);
        return spring;
    }

    /// <summary>Pops an element in from slightly above, small and transparent (list items appearing).</summary>
    public static CompSpring PopIn(FrameworkElement el, double delaySeconds = 0)
    {
        var visual = Anim.VisualOf(el, translation: true);
        var c = visual.Compositor;
        var (spring, set) = Value(c, Motion.Pop, 0);
        CentreOrigin(el);
        visual.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        visual.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.88 + 0.12 * p.v, 0.88 + 0.12 * p.v, 1)", ("p", set)));
        var t = Anim.Expr(c, "Vector3(0, (1 - p.v) * -S, 0)", ("p", set));
        t.SetScalarParameter("S", (float)Theme.S2);
        visual.StartAnimation("Translation", t);
        spring.SetTarget(1, Motion.Pop, delaySeconds);
        return spring;
    }

    /// <summary>Fades and shrinks an element out, quickly (a list item leaving).</summary>
    public static void Leave(FrameworkElement el)
    {
        el.IsHitTestVisible = false;
        var visual = Anim.VisualOf(el);
        var c = visual.Compositor;
        var (spring, set) = Value(c, Motion.FadeOut, 1);
        CentreOrigin(el);
        visual.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        visual.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.8 + 0.2 * p.v, 0.8 + 0.2 * p.v, 1)", ("p", set)));
        spring.SetTarget(0, Motion.FadeOut);
    }
}

/// <summary>
/// Staggered entrances: blocks fade and rise in by order, <see cref="Motion.StaggerStepMs"/> apart, and
/// fade out together (faster) on close. The stagger is a start delay baked into each block's spring,
/// so the whole entrance is scheduled in one go on the compositor.
/// </summary>
public sealed class StaggerGroup
{
    private sealed record Item(double Order, CompSpring Spring, Func<bool>? Hold, bool Layered, SpringPreset? Preset);
    private readonly List<Item> _items = new();

    /// <summary>
    /// Adds a block (a plain wrapper element: its visual's Opacity and Translation belong to the stagger, and its Scale
    /// too when <paramref name="scaleFrom"/> &lt; 1).
    /// </summary>
    /// <param name="scaleFrom">The block also grows in from this scale (about its centre).</param>
    /// <param name="hold">While true, the block skips the fade: it's shown at once when the notch starts opening
    /// (<see cref="Prime"/>) and stays while it closes (a shared element flying in and out carries it instead).</param>
    /// <param name="layered">Closing, layered blocks leave in reverse order (last in, first out) instead of all at once.</param>
    /// <param name="dx">Where the block comes from horizontally (DIPs; negative = from the left).</param>
    /// <param name="dy">Where it comes from vertically (DIPs; default <see cref="Motion.StaggerRise"/>, a small rise; negative = from above).</param>
    /// <param name="preset">Its own spring (default <see cref="Motion.StaggerIn"/>), e.g. a pop with a little overshoot.</param>
    /// <returns>The block's property set ("v", 0..1): the caller may bind more to it (a clip reveal).</returns>
    public CompositionPropertySet Add(FrameworkElement el, double order, double scaleFrom = 1, Func<bool>? hold = null, bool layered = false,
                                      double dx = 0, double? dy = null, SpringPreset? preset = null)
    {
        var visual = Anim.VisualOf(el, translation: true);
        var c = visual.Compositor;
        var (spring, set) = Motions.Value(c, Motion.FadeIn, 0);
        visual.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        var t = Anim.Expr(c, "Vector3((1 - p.v) * X, (1 - p.v) * R, 0)", ("p", set));
        t.SetScalarParameter("X", (float)dx);
        t.SetScalarParameter("R", (float)(dy ?? Motion.StaggerRise));
        visual.StartAnimation("Translation", t);
        if (scaleFrom < 1)
        {
            Motions.CentreOrigin(el);
            var s = Anim.Expr(c, "Vector3(S + (1 - S) * Clamp(p.v, 0, 1), S + (1 - S) * Clamp(p.v, 0, 1), 1)", ("p", set));
            s.SetScalarParameter("S", (float)scaleFrom);
            visual.StartAnimation("Scale", s);
        }
        _items.Add(new Item(order, spring, hold, layered, preset));
        _items.Sort((a, b) => a.Order.CompareTo(b.Order));
        return set;
    }

    /// <summary>Raised when the entrance starts (true) or the exit starts (false), for motion outside the blocks.</summary>
    public event Action<bool>? Played;

    /// <summary>The notch started opening: held blocks show at once (their shared-element flight starts now).</summary>
    public void Prime()
    {
        foreach (var i in _items) if (i.Hold?.Invoke() == true) i.Spring.Snap(1);
    }

    public void Show()
    {
        if (_items.Count == 0) return;
        double first = _items[0].Order;
        foreach (var i in _items)
        {
            if (i.Hold?.Invoke() == true && i.Spring.Target >= 1) continue;
            // Performance mode: no stagger and no overshoot (StaggerScale is 0; plain critically damped fades).
            var preset = Motion.LowPower ? Motion.StaggerIn : i.Preset ?? Motion.StaggerIn;
            double delay = (i.Order - first) * Motion.StaggerStepMs / 1000.0 * Motion.StaggerScale;
            i.Spring.SetTarget(1, preset, delay);
        }
        Played?.Invoke(true);
    }

    public void Hide()
    {
        double last = _items.Where(i => i.Layered).Select(i => i.Order).DefaultIfEmpty(0).Max();
        foreach (var i in _items)
        {
            if (i.Hold?.Invoke() == true) continue;
            double delay = i.Layered ? (last - i.Order) * Motion.StaggerHideStepMs / 1000.0 * Motion.StaggerScale : 0;
            i.Spring.SetTarget(0, Motion.FadeOut, delay);
        }
        Played?.Invoke(false);
    }
}
