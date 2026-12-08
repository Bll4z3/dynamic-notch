using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace DynamicNotch.Views;

/// <summary>
/// The pill's number: when it changes, the old value rolls out and the new one rolls in (upwards when the value rises,
/// downwards when it falls), clipped to the number's slot. Moves on the compositor (Translation + Opacity), so the text
/// is never scaled and stays sharp. Reduced motion: a plain ~150 ms cross-fade.
/// </summary>
internal sealed class RollingNumber : Grid
{
    private readonly TextBlock _a, _b;
    private bool _aFront = true;
    private string _text = "";
    private double _shift = 8;

    public RollingNumber(Brush foreground)
    {
        _a = Make(foreground);
        _b = Make(foreground);
        Children.Add(_a);
        Children.Add(_b);
        Anim.VisualOf(_b).Opacity = 0;
        var v = Anim.VisualOf(this);
        // The roll is clipped to the pill's height (top and bottom) only: sideways there's generous room, so the first and
        // last glyphs' edges are never trimmed.
        var clip = v.Compositor.CreateRectangleClip();
        v.Clip = clip;
        SizeChanged += (_, e) =>
        {
            float pad = (float)Math.Max(4, e.NewSize.Height);
            clip.Left = -pad;
            clip.Top = 0;
            clip.Right = (float)e.NewSize.Width + pad;
            clip.Bottom = (float)e.NewSize.Height;
        };
        IsHitTestVisible = false;
    }

    private static TextBlock Make(Brush fg)
    {
        var t = new TextBlock
        {
            FontFamily = Theme.NumberFontFor(FontWeights.SemiBold),
            FontWeight = FontWeights.SemiBold,
            TextLineBounds = TextLineBounds.Tight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Foreground = fg,
            IsHitTestVisible = false,
        };
        Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        Typography.SetNumeralStyle(t, FontNumeralStyle.Lining);
        Anim.VisualOf(t, translation: true);
        return t;
    }

    public void SetFontSize(double size)
    {
        _a.FontSize = _b.FontSize = size;
        _shift = size * 0.9;
    }

    public string Text => _text;

    /// <param name="direction">+1 rising (rolls up), -1 falling (rolls down), 0 no roll (placed).</param>
    public void SetText(string text, int direction, bool reduced)
    {
        if (text == _text) return;
        _text = text;
        var front = _aFront ? _a : _b;
        var back = _aFront ? _b : _a;
        if (direction == 0 || front.Text.Length == 0)
        {
            front.Text = text;
            Place(front, 1);
            Place(back, 0);
            return;
        }
        _aFront = !_aFront;
        back.Text = text;
        var c = Anim.VisualOf(this).Compositor;
        int ms = reduced ? ProgressPalette.Pill.ReducedMs : ProgressPalette.Pill.RollMs;
        float d = reduced ? 0 : (float)(_shift * direction);
        Run(c, back, from: d, to: 0, opacity: 1, ms);
        Run(c, front, from: null, to: -d, opacity: 0, ms);
    }

    private static void Place(TextBlock t, float opacity)
    {
        var v = Anim.VisualOf(t);
        v.StopAnimation("Opacity");
        v.StopAnimation("Translation");
        v.Opacity = opacity;
        v.Properties.InsertVector3("Translation", Vector3.Zero);
    }

    private static void Run(Compositor c, TextBlock t, float? from, float to, float opacity, int ms)
    {
        var v = Anim.VisualOf(t);
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.215f, 0.61f), new Vector2(0.355f, 1f));
        var move = c.CreateVector3KeyFrameAnimation();
        if (from is { } f) move.InsertKeyFrame(0, new Vector3(0, f, 0));
        move.InsertKeyFrame(1, new Vector3(0, to, 0), ease);
        move.Duration = TimeSpan.FromMilliseconds(ms);
        var fade = c.CreateScalarKeyFrameAnimation();
        if (from != null) fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, opacity, ease);
        fade.Duration = move.Duration;
        v.StartAnimation("Translation", move);
        v.StartAnimation("Opacity", fade);
    }
}
