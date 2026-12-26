using System.Numerics;
using Microsoft.UI.Composition;
namespace DynamicNotch.Animation;

/// <summary>The app's keyframe easings (springs cover interactive motion). Cached per compositor.</summary>
public static class Ease
{
    private static Compositor? _c;
    private static CompositionEasingFunction? _out, _inOut, _standard, _linear;
    private static void Bind(Compositor c) { if (!ReferenceEquals(_c, c)) { _c = c; _out = _inOut = _standard = _linear = null; } }
    /// <summary>Anything entering, leaving, or sweeping to a rest (the default).</summary>
    public static CompositionEasingFunction Out(Compositor c) { Bind(c); return _out ??= c.CreateCubicBezierEasingFunction(new Vector2(OutX1, 1f), new Vector2(OutX2, 1f)); }
    private const float OutX1 = 0.23f, OutX2 = 0.32f;
    /// <summary><see cref="Out"/> as plain maths, so the app knows where such an animation is: its progress (0..1) and slope
    /// at <paramref name="t"/> (0..1 of the duration).</summary>
    public static (double value, double slope) OutAt(double t)
    {
        if (t <= 0) return (0, 1 / OutX1);
        if (t >= 1) return (1, 0);
        // x(u) = 3(1-u)²u·X1 + 3(1-u)u²·X2 + u³ rises steadily: bisect for u, then y(u) with both control points at 1.
        double lo = 0, hi = 1, u = t;
        for (int i = 0; i < 40; i++)
        {
            u = (lo + hi) / 2;
            double x = 3 * (1 - u) * (1 - u) * u * OutX1 + 3 * (1 - u) * u * u * OutX2 + u * u * u;
            if (x < t) lo = u; else hi = u;
        }
        double m = 1 - u;
        double dx = 3 * m * m * OutX1 + 6 * m * u * (OutX2 - OutX1) + 3 * u * u * (1 - OutX2);
        return (1 - m * m * m, 3 * m * m / dx);
    }
    /// <summary>On-screen movement between two resting places.</summary>
    public static CompositionEasingFunction InOut(Compositor c) { Bind(c); return _inOut ??= c.CreateCubicBezierEasingFunction(new Vector2(0.77f, 0f), new Vector2(0.175f, 1f)); }
    /// <summary>Colour, hover and small state changes (CSS "ease").</summary>
    public static CompositionEasingFunction Standard(Compositor c) { Bind(c); return _standard ??= c.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1f)); }
    /// <summary>Loops, marquees and progress sweeps.</summary>
    public static CompositionEasingFunction Linear(Compositor c) { Bind(c); return _linear ??= c.CreateLinearEasingFunction(); }
}
