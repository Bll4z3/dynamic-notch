namespace DynamicNotch.Mascots;

/// <summary>The spec's easing functions (EASING + MARQUEE section) and the CSS cubic-béziers it uses.</summary>
public static class MascotEasing
{
    public static double OutQuint(double x) => 1 - Math.Pow(1 - x, 5);
    public static double OutCubic(double x) => 1 - Math.Pow(1 - x, 3);
    public static double InOutCubic(double x) => x < .5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;
    public static double InOutSine(double x) => -(Math.Cos(Math.PI * x) - 1) / 2;
    public static double Smooth(double x) => x * x * (3 - 2 * x);
    public static double Cl(double x) => Math.Max(0, Math.Min(1, x));

    /// <summary>cubic-bezier(.22,1,.36,1): the panel, list and row transitions and the tag's ping.</summary>
    public static readonly CubicBezier Out = new(0.22, 1, 0.36, 1);
    /// <summary>CSS <c>ease</c> = cubic-bezier(.25,.1,.25,1): the list and row opacity.</summary>
    public static readonly CubicBezier Ease = new(0.25, 0.1, 0.25, 1);
}

/// <summary>A CSS cubic-bézier timing function (solved like browsers do: Newton steps, then bisection).</summary>
public sealed class CubicBezier
{
    private readonly double _cx, _bx, _ax, _cy, _by, _ay;
    public readonly double X1, Y1, X2, Y2;

    public CubicBezier(double x1, double y1, double x2, double y2)
    {
        X1 = x1; Y1 = y1; X2 = x2; Y2 = y2;
        _cx = 3 * x1; _bx = 3 * (x2 - x1) - _cx; _ax = 1 - _cx - _bx;
        _cy = 3 * y1; _by = 3 * (y2 - y1) - _cy; _ay = 1 - _cy - _by;
    }

    private double X(double t) => ((_ax * t + _bx) * t + _cx) * t;
    private double Y(double t) => ((_ay * t + _by) * t + _cy) * t;
    private double Dx(double t) => (3 * _ax * t + 2 * _bx) * t + _cx;

    public double Ease(double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double t = x;
        for (int i = 0; i < 8; i++)
        {
            double e = X(t) - x;
            if (Math.Abs(e) < 1e-7) return Y(t);
            double d = Dx(t);
            if (Math.Abs(d) < 1e-6) break;
            t -= e / d;
        }
        double lo = 0, hi = 1;
        t = x;
        while (lo < hi)
        {
            double v = X(t);
            if (Math.Abs(v - x) < 1e-7) break;
            if (x > v) lo = t; else hi = t;
            t = (lo + hi) / 2;
            if (hi - lo < 1e-9) break;
        }
        return Y(t);
    }
}

/// <summary>
/// One CSS transition on a number, as browsers run it: a change starts from the value shown now with the full duration,
/// and a change back to where a running transition started is shortened by how far it got (the CSS "reversing
/// shortening factor"), so flipping mid-way never snaps or slows down. A struct with no allocations.
/// </summary>
public struct CssTransition
{
    private double _from, _to, _start, _dur, _factor, _revStart;
    private readonly double _duration;
    private readonly CubicBezier _ease;

    public CssTransition(double value, double duration, CubicBezier ease)
    {
        _from = _to = _revStart = value;
        _start = 0;
        _dur = 0;
        _factor = 1;
        _duration = duration;
        _ease = ease;
    }

    public readonly double Target => _to;

    public readonly bool Running(double now) => _dur > 0 && now < _start + _dur;

    public readonly double Value(double now)
    {
        if (_dur <= 0 || now >= _start + _dur) return _to;
        double p = Math.Max(0, (now - _start) / _dur);
        return _from + (_to - _from) * _ease.Ease(p);
    }

    /// <summary>Starts a transition to <paramref name="to"/> (nothing when that's already the target).</summary>
    public void Set(double to, double now, bool instant = false)
    {
        if (to == _to && !instant) return;
        if (instant || _duration <= 0) { _from = _to = _revStart = to; _dur = 0; _factor = 1; return; }
        double current = Value(now);
        if (Running(now) && Math.Abs(to - _revStart) < 1e-9)
        {
            double portion = _from == _to ? 1 : Math.Abs((current - _from) / (_to - _from));
            _factor = MascotEasing.Cl(portion * _factor + (1 - _factor));
            _revStart = _to;
        }
        else
        {
            _factor = 1;
            _revStart = current;
        }
        _from = current;
        _to = to;
        _start = now;
        _dur = _duration * _factor;
        if (_dur <= 0) _from = to;
    }
}
