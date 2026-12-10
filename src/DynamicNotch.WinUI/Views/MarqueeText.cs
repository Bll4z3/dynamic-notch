using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// One line of text that cross-fades (with a small rise) when it changes and, when it is wider than its room, scrolls
/// slowly to its end and back: a pause, a constant glide, a pause, then a quick fade back to the start. The scroll runs on
/// the compositor (no per-frame work). The ends fade into the notch's black while the line is cut off. With
/// <see cref="Plain"/> (or <see cref="ClaudeMotion.Plain"/>) it never scrolls and trims with an ellipsis instead.
/// <para>
/// Each line sits on its own canvas (so it keeps its natural width and isn't cut to the layout slot): the cross-fade
/// moves the canvas, the scroll moves the text inside it, so the two never fight over the same property. Give the
/// control a height; it takes whatever width it's given.
/// </para>
/// </summary>
public sealed class MarqueeText : Grid
{
    private readonly TextBlock _a = new(), _b = new();
    private readonly Canvas _ha = new(), _hb = new();
    private readonly Rectangle _fadeLeft = Edge(left: true), _fadeRight = Edge(left: false);
    private readonly RectangleGeometry _clip = new();
    private bool _aFront = true;
    private string _text = "";
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _cleanup;
    private readonly CompSpring _oa, _ob, _ya, _yb;

    public MarqueeText()
    {
        Clip = _clip;
        foreach (var (t, host) in new[] { (_a, _ha), (_b, _hb) })
        {
            t.TextWrapping = TextWrapping.NoWrap;
            t.IsHitTestVisible = false;
            host.IsHitTestVisible = false;
            host.Children.Add(t);
            Children.Add(host);
            t.SizeChanged += (_, _) => Centre(t, host);
            host.SizeChanged += (_, _) => Centre(t, host);
        }
        Children.Add(_fadeLeft);
        Children.Add(_fadeRight);
        Anim.VisualOf(_fadeLeft).Opacity = 0;
        Anim.VisualOf(_fadeRight).Opacity = 0;
        (_oa, _ya) = Bind(_ha, 1);
        (_ob, _yb) = Bind(_hb, 0);
        IsHitTestVisible = false;
        SizeChanged += (_, e) =>
        {
            _clip.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) Restart();
        };
        Loaded += (_, _) => Restart();
        Unloaded += (_, _) => StopScroll(Front);
    }

    /// <summary>No scrolling (ellipsis instead).</summary>
    public bool Plain { get; set; }

    public void SetStyle(Action<TextBlock> style) { style(_a); style(_b); }

    public Brush Foreground { set { _a.Foreground = _b.Foreground = value; } }

    private TextBlock Front => _aFront ? _a : _b;
    private TextBlock Back => _aFront ? _b : _a;
    private Canvas HostOf(TextBlock t) => ReferenceEquals(t, _a) ? _ha : _hb;

    /// <summary>The swap: how far the lines rise (DIPs) and their springs (the outgoing line leaves quicker than the new one arrives).</summary>
    private const double Rise = 8;
    private static readonly SpringPreset TextIn = SpringPreset.FromResponse(0.36, 0.8), TextOut = SpringPreset.FromResponse(0.26, 1.0);
    private static readonly SpringPreset TextFadeIn = SpringPreset.FromResponse(0.3, 1.0), TextFadeOut = SpringPreset.FromResponse(0.2, 1.0);

    private (CompSpring o, CompSpring y) SpringsOf(TextBlock t) => ReferenceEquals(t, _a) ? (_oa, _ya) : (_ob, _yb);

    /// <summary>The line's canvas follows its two springs: opacity "o" and rise "y".</summary>
    private static (CompSpring o, CompSpring y) Bind(Canvas host, double opacity)
    {
        var v = Anim.VisualOf(host, translation: true);
        var c = v.Compositor;
        var set = c.CreatePropertySet();
        var o = new CompSpring(set, "o", Motion.FadeIn, opacity, precision: 0.5);
        var y = new CompSpring(set, "y", Motion.FadeIn, 0, precision: 10);
        v.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.o, 0, 1)", ("p", set)));
        v.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, p.y, 0)", ("p", set)));
        return (o, y);
    }

    private static void Centre(TextBlock t, Canvas host) => Canvas.SetTop(t, Math.Round((host.ActualHeight - t.ActualHeight) / 2));

    public string Text
    {
        get => _text;
        set
        {
            value ??= "";
            if (value == _text) return;
            _text = value;
            if (!IsLoaded || Front.Text.Length == 0)
            {
                Front.Text = value;
                var (o, y) = SpringsOf(Front);
                o.Snap(1);
                y.Snap(0);
                Restart();
                return;
            }
            var outgoing = Front;
            StopScroll(outgoing, keepPosition: true);
            _aFront = !_aFront;
            var incoming = Front;
            var (io, iy) = SpringsOf(incoming);
            var (oo, oy) = SpringsOf(outgoing);
            // A change while the previous one is still fading out: that oldest line goes at once (its text is about to be
            // replaced); the line that was arriving turns around from wherever it is.
            if (io.Value > 0.02) io.Snap(0);
            incoming.Text = value;
            StopScroll(incoming);
            if (ClaudeMotion.Plain)
            {
                io.Snap(1); iy.Snap(0);
                oo.Snap(0); oy.Snap(0);
            }
            else
            {
                iy.Snap(Rise);
                iy.SetTarget(0, ClaudeMotion.Spring(TextIn));
                io.SetTarget(1, TextFadeIn);
                oy.SetTarget(-Rise, TextOut);
                oo.SetTarget(0, TextFadeOut);
            }
            _cleanup ??= DispatcherQueue.CreateTimer();
            _cleanup.Stop();
            _cleanup.Interval = TimeSpan.FromMilliseconds(450);
            _cleanup.IsRepeating = false;
            _cleanup.Tick -= OnCleanup;
            _cleanup.Tick += OnCleanup;
            _cleanup.Start();
            Restart();
        }
    }

    private void OnCleanup(Microsoft.UI.Dispatching.DispatcherQueueTimer t, object e)
    {
        t.Stop();
        var back = Back;
        back.Text = "";
        var v = Anim.VisualOf(back, translation: true);
        v.StopAnimation("Translation.X");
        v.StopAnimation("Opacity");
        v.Properties.InsertVector3("Translation", Vector3.Zero);
        v.Opacity = 1;
    }

    /// <summary>Measures the front line and starts (or stops) its scroll, after this layout pass.</summary>
    private void Restart()
    {
        if (!IsLoaded) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, StartScroll);
    }

    private void StartScroll()
    {
        var front = Front;
        StopScroll(front);
        double room = ActualWidth;
        front.MaxWidth = double.PositiveInfinity;
        front.TextTrimming = TextTrimming.None;
        front.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double overflow = front.DesiredSize.Width - room;
        if (room <= 0 || overflow <= 1 || Plain || ClaudeMotion.Plain)
        {
            if (room > 0) front.MaxWidth = room;
            front.TextTrimming = overflow > 1 ? TextTrimming.CharacterEllipsis : TextTrimming.None;
            return;
        }

        double travel = overflow + ClaudeMotion.EdgeFade;
        double hold = ClaudeMotion.Seconds(ClaudeMotion.MarqueeHold);
        double glide = ClaudeMotion.Seconds(travel / ClaudeMotion.MarqueeSpeed);
        const double back = 0.36;
        double total = hold + glide + hold + back;
        float K(double t) => (float)Math.Clamp(t / total, 0, 1);
        double home = hold + glide + hold + back / 2; // faded out: jump back to the start here

        var v = Anim.VisualOf(front, translation: true);
        var c = v.Compositor;
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0), new Vector2(0.58f, 1));
        var linear = c.CreateLinearEasingFunction();
        var step = c.CreateStepEasingFunction();
        var duration = TimeSpan.FromSeconds(total);

        ScalarKeyFrameAnimation Loop(params (double t, double v, CompositionEasingFunction? e)[] keys)
        {
            var a = c.CreateScalarKeyFrameAnimation();
            foreach (var (t, val, e) in keys)
                if (e is null) a.InsertKeyFrame(K(t), (float)val); else a.InsertKeyFrame(K(t), (float)val, e);
            a.Duration = duration;
            a.IterationBehavior = AnimationIterationBehavior.Forever;
            return a;
        }

        v.StartAnimation("Translation.X", Loop((0, 0, null), (hold, 0, linear), (hold + glide, -travel, ease),
            (home, -travel, linear), (home + 0.001, 0, step), (total, 0, linear)));
        v.StartAnimation("Opacity", Loop((0, 1, null), (hold + glide + hold, 1, linear), (home, 0, linear), (total, 1, linear)));
        // The left fade only while the start is out of view; the right one until the end has come in.
        Anim.VisualOf(_fadeLeft).StartAnimation("Opacity", Loop((0, 0, null), (hold, 0, linear), (hold + 0.25, 1, linear),
            (home, 1, linear), (home + 0.001, 0, step), (total, 0, linear)));
        Anim.VisualOf(_fadeRight).StartAnimation("Opacity", Loop((0, 1, null), (hold + glide - 0.25, 1, linear),
            (hold + glide, 0, linear), (home, 0, linear), (home + 0.001, 1, step), (total, 1, linear)));
    }

    private void StopScroll(TextBlock t, bool keepPosition = false)
    {
        var v = Anim.VisualOf(t, translation: true);
        if (!keepPosition)
        {
            v.StopAnimation("Translation.X");
            v.StopAnimation("Opacity");
            v.Properties.InsertVector3("Translation", Vector3.Zero);
            v.Opacity = 1;
        }
        var l = Anim.VisualOf(_fadeLeft);
        var r = Anim.VisualOf(_fadeRight);
        l.StopAnimation("Opacity");
        r.StopAnimation("Opacity");
        l.Opacity = r.Opacity = 0;
    }

    private static Rectangle Edge(bool left)
    {
        var transparent = Color.FromArgb(0, Theme.NotchColor.R, Theme.NotchColor.G, Theme.NotchColor.B);
        return new Rectangle
        {
            Width = ClaudeMotion.EdgeFade,
            HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            IsHitTestVisible = false,
            Fill = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(left ? 0 : 1, 0),
                EndPoint = new Windows.Foundation.Point(left ? 1 : 0, 0),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Theme.NotchColor },
                    new GradientStop { Offset = 1, Color = transparent },
                },
            },
        };
    }
}
