using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;

namespace DynamicNotch.Views;

/// <summary>How the open notch changes page (saved as "depth", "slide" or "smooth").</summary>
public enum PageStyle { Depth, Slide, Smooth }

/// <summary>
/// How the open notch changes page (Settings ▸ Customisation ▸ Motion ▸ Page change), and every number of the "depth" and
/// "smooth" changes. Depth: the old page shrinks a little, drifts back against the move, blurs and fades out quickly; the
/// new page glides in from the side you're heading to and comes into focus as it fades in. Smooth: the same idea, calmer
/// and without any sideways movement: the old page softly fades back, the new one comes into focus. Slide: the original
/// full-width pager.
/// </summary>
public static class PageMotion
{
    /// <summary>The depth change's spring: the new page's glide, fade and focus, and the old page's drift and shrink.</summary>
    public static readonly SpringPreset Spring = SpringPreset.FromResponse(0.45, 0.92);
    /// <summary>The old page's fade and blur: critically damped and about twice as quick, so it's gone early.</summary>
    public static readonly SpringPreset ExitFade = SpringPreset.FromResponse(0.2, 1.0);
    /// <summary>The old page shrinks to this (about the viewport's centre).</summary>
    public const double ExitScale = 0.92;
    /// <summary>How far the old page drifts against the move (DIPs).</summary>
    public const double ExitDrift = 40;
    /// <summary>How far away the new page starts, on the side you're moving to (DIPs).</summary>
    public const double EnterGlide = 100;
    /// <summary>The focus blur (DIPs at Standard strength): how blurred a page is as it leaves and before it has arrived.</summary>
    public static double Blur => Style == PageStyle.Smooth ? SmoothBlur : 15;
    /// <summary>The most blur a page change ever draws (DIPs), at any blur strength.</summary>
    public static double MaxBlur => Style == PageStyle.Smooth ? BlurTuning.Cap : 15;
    /// <summary>The blur layers show only above this much blur (DIPs). Smooth draws a light blur, so its layer stays until
    /// the new page is really in focus.</summary>
    public static double BlurFloor => Style == PageStyle.Smooth ? 0.25 : BlurTuning.SlideFloor;

    // ---- Smooth: timed, every part on Ease.Out (ms at 1x; the style and speed settings scale them) ----
    /// <summary>The old page shrinks to this and the new one grows from it (about the viewport's centre).</summary>
    public const double SmoothScale = 0.98;
    public const double SmoothBlur = 5;
    /// <summary>The old page, starting at once.</summary>
    public const double SmoothOutFadeMs = 220, SmoothOutScaleMs = 240, SmoothOutBlurMs = 200;
    /// <summary>The new page, every part after <see cref="SmoothInDelayMs"/>. The blur clears just after the fade, so it
    /// comes into focus.</summary>
    public const double SmoothInDelayMs = 80, SmoothInFadeMs = 340, SmoothInScaleMs = 440, SmoothInBlurMs = 420;

    /// <summary>A page fainter than this counts as gone: arriving again, it starts from the side instead of where it was.</summary>
    public const double HiddenBelow = 0.02;

    private static PageStyle _saved = PageStyle.Depth;
    /// <summary>Dev (`--pages depth|slide|smooth`): overrides the saved choice for this run (never saved).</summary>
    public static PageStyle? DevOverride { get; set; }
    /// <summary>The page change in use.</summary>
    public static PageStyle Style => DevOverride ?? _saved;
    /// <summary>Depth and smooth: the pages are stacked on the viewport and each places itself (<see cref="PageDepth"/>),
    /// instead of sitting side by side in the sliding strip.</summary>
    public static bool Stacked => Style != PageStyle.Slide;

    /// <summary>The style for a saved value, or null when it isn't one.</summary>
    public static PageStyle? Parse(string? mode) => mode switch
    {
        "depth" => PageStyle.Depth, "slide" => PageStyle.Slide, "smooth" => PageStyle.Smooth, _ => null,
    };

    public static void SetMode(string? mode) => _saved = Parse(mode) ?? PageStyle.Depth;

    /// <summary>The spring the pager's fractional "Page" follows (glow, page dots' neighbours, Ask / palette as pages).</summary>
    public static SpringPreset PagerSpring => Stacked ? Spring : Motion.Page;
}

/// <summary>
/// The depth and smooth page changes. Each page has its own values (X offset, Scale, Opacity, Blur 0..1) on its own
/// property set, and its visual reads them by expression, so the compositor plays everything. A change of page only
/// retargets them from wherever they are (depth: springs, keeping their velocity; smooth: timed eases): changing page
/// again mid-way carries on from there, never jumps. While the slide is chosen (N.Stacked = 0) the same expressions leave
/// every page untouched.
/// </summary>
public sealed class PageDepth
{
    private sealed class State
    {
        public required CompositionPropertySet P;
        public required CompSpring X, S, O, B;
        public FrameworkElement? View;
        public Microsoft.UI.Composition.Visual? Visual;
    }

    private readonly CompositionPropertySet _n;
    private readonly Dictionary<PageId, State> _states = new();

    public PageDepth(CompositionPropertySet notch)
    {
        _n = notch;
        notch.InsertScalar("Stacked", PageMotion.Stacked ? 1 : 0);
    }

    /// <summary>The page's property set (X, S, O, B, I), e.g. for Ask's and the palette's own layers.</summary>
    public CompositionPropertySet Props(PageId id) => Get(id).P;

    private State Get(PageId id)
    {
        if (_states.TryGetValue(id, out var s)) return s;
        var p = _n.Compositor.CreatePropertySet();
        p.InsertScalar("I", 0);
        s = new State
        {
            P = p,
            X = new CompSpring(p, "X", PageMotion.Spring, 0, precision: 100),
            S = new CompSpring(p, "S", PageMotion.Spring, 1),
            O = new CompSpring(p, "O", PageMotion.Spring, 0),
            B = new CompSpring(p, "B", PageMotion.Spring, 1),
        };
        _states[id] = s;
        return s;
    }

    /// <summary>The page is in the pager at <paramref name="index"/>: its visual follows its springs (when stacked).</summary>
    public void Bind(PageId id, FrameworkElement view, int index)
    {
        var s = Get(id);
        s.P.InsertScalar("I", index);
        if (s.View == view) return;
        if (s.View != null) Unbind(id);
        s.View = view;
        var v = s.Visual = Anim.VisualOf(view, translation: true);
        var c = v.Compositor;
        v.CenterPoint = _centre;
        // Stacked: every page sits on the viewport (minus its slot in the strip) plus its own offset.
        v.StartAnimation("Translation", Anim.Expr(c, "Vector3(N.Stacked > 0.5 ? P.X - P.I * N.Slot : 0, 0, 0)", ("N", _n), ("P", s.P)));
        v.StartAnimation("Opacity", Anim.Expr(c, "N.Stacked > 0.5 ? Clamp(P.O, 0, 1) : 1", ("N", _n), ("P", s.P)));
        v.StartAnimation("Scale", Anim.Expr(c, "Vector3(N.Stacked > 0.5 ? P.S : 1, N.Stacked > 0.5 ? P.S : 1, 1)", ("N", _n), ("P", s.P)));
    }

    /// <summary>The page left the pager (it went to the header pop-up): its visual is left alone again.</summary>
    public void Unbind(PageId id)
    {
        if (!_states.TryGetValue(id, out var s) || s.View == null || s.Visual == null) return;
        s.Visual.StopAnimation("Translation");
        s.Visual.StopAnimation("Opacity");
        s.Visual.StopAnimation("Scale");
        s.Visual.Properties.InsertVector3("Translation", System.Numerics.Vector3.Zero);
        s.Visual.Opacity = 1;
        s.Visual.Scale = System.Numerics.Vector3.One;
        s.View.IsHitTestVisible = true;
        s.View = null;
        s.Visual = null;
    }

    /// <summary>The scale's centre for every page in the pager (the viewport's centre).</summary>
    public void SetCentre(double width, double height)
    {
        var centre = new System.Numerics.Vector3((float)width / 2, (float)height / 2, 0);
        foreach (var s in _states.Values) if (s.Visual != null) s.Visual.CenterPoint = centre;
        _centre = centre;
    }

    private System.Numerics.Vector3 _centre;

    /// <summary>
    /// <paramref name="next"/> is now the current page, reached from <paramref name="prev"/> moving <paramref name="dir"/>
    /// (+1 forward, -1 back). Without <paramref name="animate"/> every page simply snaps to rest.
    /// </summary>
    public void Go(PageId? prev, PageId next, int dir, bool animate)
    {
        _n.InsertScalar("Stacked", PageMotion.Stacked ? 1 : 0);
        if (!animate || !PageMotion.Stacked) { SnapTo(next); return; }
        if (PageMotion.Style == PageStyle.Smooth) { GoSmooth(prev, next); return; }
        var n = Get(next);
        if (n.O.Value < PageMotion.HiddenBelow)
        {
            // Gone (or never shown): it starts out on the side you're heading to, blurred.
            n.X.Snap(dir * PageMotion.EnterGlide);
            n.S.Snap(1);
            n.B.Snap(1);
            n.O.Snap(0);
        }
        // Otherwise it was still on its way out: it turns round from exactly where it is.
        n.X.SetTarget(0, PageMotion.Spring);
        n.S.SetTarget(1, PageMotion.Spring);
        n.O.SetTarget(1, PageMotion.Spring);
        n.B.SetTarget(0, PageMotion.Spring);
        if (prev is { } p && p != next)
        {
            var o = Get(p);
            o.X.SetTarget(-dir * PageMotion.ExitDrift, PageMotion.Spring);
            o.S.SetTarget(PageMotion.ExitScale, PageMotion.Spring);
            o.O.SetTarget(0, PageMotion.ExitFade);
            o.B.SetTarget(1, PageMotion.ExitFade);
        }
        // Any other page still leaving from an earlier change carries on as it was.
        UpdateHitTest(next);
    }

    /// <summary>The smooth change: the old page fades back on the spot, the new one fades in and comes into focus a beat later.</summary>
    private void GoSmooth(PageId? prev, PageId next)
    {
        var n = Get(next);
        double delay = PageMotion.SmoothInDelayMs;
        if (n.O.Value < PageMotion.HiddenBelow)
        {
            n.X.Snap(0);
            n.S.Snap(PageMotion.SmoothScale);
            n.B.Snap(1);
            n.O.Snap(0);
        }
        else delay = 0; // still on its way out: it turns round from where it is, at once (waiting would freeze it half-faded)
        n.O.EaseTo(1, PageMotion.SmoothInFadeMs, delay);
        n.S.EaseTo(1, PageMotion.SmoothInScaleMs, delay);
        n.B.EaseTo(0, PageMotion.SmoothInBlurMs, delay);
        if (prev is { } p && p != next)
        {
            var o = Get(p);
            o.O.EaseTo(0, PageMotion.SmoothOutFadeMs);
            o.S.EaseTo(PageMotion.SmoothScale, PageMotion.SmoothOutScaleMs);
            o.B.EaseTo(1, PageMotion.SmoothOutBlurMs);
        }
        UpdateHitTest(next);
    }

    /// <summary>Every page at rest: <paramref name="current"/> shown, the rest gone.</summary>
    public void SnapTo(PageId current)
    {
        _n.InsertScalar("Stacked", PageMotion.Stacked ? 1 : 0);
        Get(current);
        foreach (var (id, s) in _states)
        {
            bool on = id == current;
            s.X.Snap(0);
            s.S.Snap(1);
            s.O.Snap(on ? 1 : 0);
            s.B.Snap(on ? 0 : 1);
        }
        UpdateHitTest(current);
    }

    /// <summary>Stacked, only the current one takes clicks (in slide mode all do, as before).</summary>
    private void UpdateHitTest(PageId current)
    {
        foreach (var (id, s) in _states)
            if (s.View != null) s.View.IsHitTestVisible = !PageMotion.Stacked || id == current;
    }

    /// <summary>The page is visible at all right now (when stacked).</summary>
    public bool IsShowing(PageId id) => PageMotion.Stacked && _states.TryGetValue(id, out var s) && s.O.Value >= PageMotion.HiddenBelow;

    /// <summary>
    /// The focus blur term (0 sharp … 1 = <see cref="PageMotion.Blur"/>) over <paramref name="ids"/>: each page's blur
    /// weighted by how visible it is. Sharp at rest (the current page is sharp, the rest invisible), most blurred mid-change.
    /// One radius covers every page: the old page blurs while it fades, the new one sharpens as it arrives.
    /// </summary>
    public string Focus(IReadOnlyList<PageId> ids, string prefix, List<(string, CompositionObject)> refs)
    {
        if (ids.Count == 0) return "0";
        var sum = new List<string>();
        var weight = new List<string>();
        for (int i = 0; i < ids.Count; i++)
        {
            string name = $"{prefix}{i}";
            refs.Add((name, Get(ids[i]).P));
            sum.Add($"Clamp({name}.O, 0, 1) * Clamp({name}.B, 0, 1)");
            weight.Add($"Clamp({name}.O, 0, 1)");
        }
        return $"(({string.Join(" + ", sum)}) / Max({string.Join(" + ", weight)}, 0.001))";
    }

    /// <summary>The same maths as <see cref="Focus"/> at <paramref name="time"/> (seconds on SpringModel's clock).</summary>
    public double FocusAt(IReadOnlyList<PageId> ids, double time)
    {
        double sum = 0, weight = 0;
        foreach (var id in ids)
        {
            if (!_states.TryGetValue(id, out var s)) continue;
            double o = Math.Clamp(s.O.Model.ValueAt(time), 0, 1), b = Math.Clamp(s.B.Model.ValueAt(time), 0, 1);
            sum += o * b;
            weight += o;
        }
        return sum / Math.Max(weight, 0.001);
    }

    /// <summary>Seconds until every page's fade and focus have settled.</summary>
    public double Remaining => _states.Values.Select(s => Math.Max(s.O.Model.RemainingDuration, s.B.Model.RemainingDuration)).DefaultIfEmpty(0).Max();

    /// <summary>
    /// The stretch (seconds from now) during which <paramref name="amountOf"/>(the focus term) is at least
    /// <paramref name="floor"/> DIPs, sampled from the springs' own closed forms (read-only), or null if it never is.
    /// </summary>
    public (double Start, double End)? Window(IReadOnlyList<PageId> ids, Func<double, double> amountOf, double floor)
    {
        double now = SpringModel.Now, span = Remaining, step = 1 / 240.0;
        double? start = null, end = null;
        for (double t = 0; t <= span + step; t += step)
        {
            if (amountOf(FocusAt(ids, now + t)) < floor) continue;
            start ??= t;
            end = t;
        }
        return start is { } s && end is { } e ? (s, e + step) : null;
    }
}
