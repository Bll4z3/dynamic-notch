using System.Numerics;
using DynamicNotch.Animation;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// Small one-shot compositor effects for the Claude Code surfaces: the completion particle burst, the confirm ripple,
/// the entrance blur and the card's edge glow. Each one-shot builds its visuals on demand and removes them when its
/// animation ends (a scoped batch), so nothing stays drawn or running afterwards. Callers check
/// <see cref="ClaudeMotion.Rich"/> first.
/// </summary>
internal static class ClaudeEffects
{
    private static readonly Random Rng = new();

    /// <summary>
    /// A tiny burst of <paramref name="count"/> dots from <paramref name="centre"/> (in <paramref name="host"/>'s space):
    /// they fly out mostly sideways (the closed notch is short and clips its content), shrink and fade.
    /// </summary>
    public static void Burst(ContainerVisual host, Vector2 centre, Color color, int count, double delayMs = 0)
    {
        if (count <= 0) return;
        var c = host.Compositor;
        var shapes = c.CreateShapeVisual();
        shapes.Size = new Vector2(400, 400);
        shapes.Offset = new Vector3(centre.X - 200, centre.Y - 200, 0);
        var mid = new Vector2(200, 200);
        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.15f, 0.7f), new Vector2(0.3f, 1f));
        var linear = c.CreateLinearEasingFunction();
        var duration = TimeSpan.FromMilliseconds(ClaudeMotion.Seconds(ClaudeMotion.ParticleMs / 1000.0) * 1000);
        var delay = TimeSpan.FromMilliseconds(delayMs);
        for (int i = 0; i < count; i++)
        {
            double angle = 2 * Math.PI * (i + 0.5) / count + (Rng.NextDouble() - 0.5) * 0.5;
            double dist = ClaudeMotion.ParticleMin + Rng.NextDouble() * (ClaudeMotion.ParticleMax - ClaudeMotion.ParticleMin);
            var dir = new Vector2((float)Math.Cos(angle), (float)(Math.Sin(angle) * 0.45));
            float r = (float)(1 + Rng.NextDouble() * 0.6);
            var geo = c.CreateEllipseGeometry();
            geo.Radius = new Vector2(r);
            var brush = c.CreateColorBrush(Color.FromArgb(0, color.R, color.G, color.B));
            var shape = c.CreateSpriteShape(geo);
            shape.FillBrush = brush;
            shape.Offset = mid;
            shapes.Shapes.Add(shape);

            var move = c.CreateVector2KeyFrameAnimation();
            move.InsertKeyFrame(0, mid);
            move.InsertKeyFrame(1, mid + dir * (float)dist, ease);
            move.Duration = duration;
            move.DelayTime = delay;
            move.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            shape.StartAnimation("Offset", move);
            var shrink = c.CreateVector2KeyFrameAnimation();
            shrink.InsertKeyFrame(0, Vector2.One);
            shrink.InsertKeyFrame(1, new Vector2(0.35f), linear);
            shrink.Duration = duration;
            shrink.DelayTime = delay;
            shape.StartAnimation("Scale", shrink);
            var fade = c.CreateColorKeyFrameAnimation();
            fade.InsertKeyFrame(0, Color.FromArgb(230, color.R, color.G, color.B));
            fade.InsertKeyFrame(0.45f, Color.FromArgb(200, color.R, color.G, color.B), linear);
            fade.InsertKeyFrame(1, Color.FromArgb(0, color.R, color.G, color.B), linear);
            fade.Duration = duration;
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            brush.StartAnimation("Color", fade);
        }
        host.Children.InsertAtTop(shapes);
        batch.End();
        batch.Completed += (_, _) => { host.Children.Remove(shapes); shapes.Dispose(); };
    }

    /// <summary>
    /// A soft ring of <paramref name="color"/> spreading from <paramref name="centre"/> to <paramref name="radius"/> and
    /// fading (~380 ms): the Allow confirm.
    /// </summary>
    public static void Ripple(ContainerVisual host, Vector2 centre, double radius, Color color)
    {
        var c = host.Compositor;
        float size = (float)(radius * 2);
        var sprite = c.CreateSpriteVisual();
        sprite.Size = new Vector2(size);
        sprite.Offset = new Vector3(centre.X - size / 2, centre.Y - size / 2, 0);
        sprite.CenterPoint = new Vector3(size / 2, size / 2, 0);
        var brush = c.CreateRadialGradientBrush();
        brush.ColorStops.Add(c.CreateColorGradientStop(0, Color.FromArgb(0x55, color.R, color.G, color.B)));
        brush.ColorStops.Add(c.CreateColorGradientStop(0.7f, Color.FromArgb(0x30, color.R, color.G, color.B)));
        brush.ColorStops.Add(c.CreateColorGradientStop(1, Color.FromArgb(0, color.R, color.G, color.B)));
        sprite.Brush = brush;
        var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
        var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.8f), new Vector2(0.3f, 1f));
        var ms = TimeSpan.FromMilliseconds(ClaudeMotion.Seconds(0.38) * 1000);
        var grow = c.CreateVector3KeyFrameAnimation();
        grow.InsertKeyFrame(0, new Vector3(0.15f, 0.15f, 1));
        grow.InsertKeyFrame(1, Vector3.One, ease);
        grow.Duration = ms;
        sprite.StartAnimation("Scale", grow);
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 1);
        fade.InsertKeyFrame(1, 0, ease);
        fade.Duration = ms;
        sprite.StartAnimation("Opacity", fade);
        host.Children.InsertAtTop(sprite);
        batch.End();
        batch.Completed += (_, _) => { host.Children.Remove(sprite); sprite.Dispose(); };
    }

    /// <summary>
    /// The entrance blur: a sprite over <paramref name="el"/> blurs what's under it from <paramref name="amount"/> to sharp
    /// over <paramref name="ms"/>, then removes itself. Falls back to nothing if effects aren't available.
    /// </summary>
    public static void ClearBlur(FrameworkElement el, double amount, double ms)
    {
        if (el.ActualWidth <= 0 || el.ActualHeight <= 0) return;
        try
        {
            var visual = Anim.VisualOf(el);
            var c = visual.Compositor;
            var effect = new GaussianBlurEffect
            {
                Name = "Blur",
                BlurAmount = (float)amount,
                BorderMode = EffectBorderMode.Soft,
                Optimization = EffectOptimization.Speed,
                Source = new CompositionEffectSourceParameter("backdrop"),
            };
            var brush = c.CreateEffectFactory(effect, new[] { "Blur.BlurAmount" }).CreateBrush();
            brush.SetSourceParameter("backdrop", c.CreateBackdropBrush());
            var sprite = c.CreateSpriteVisual();
            sprite.Brush = brush;
            sprite.Size = new Vector2((float)el.ActualWidth, (float)el.ActualHeight);
            var host = ElementCompositionPreview.GetElementChildVisual(el) as ContainerVisual;
            bool own = host == null;
            if (own)
            {
                host = c.CreateContainerVisual();
                ElementCompositionPreview.SetElementChildVisual(el, host);
            }
            host!.Children.InsertAtTop(sprite);
            var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
            var clear = c.CreateScalarKeyFrameAnimation();
            clear.InsertKeyFrame(0, (float)amount);
            clear.InsertKeyFrame(1, 0, c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.6f), new Vector2(0.3f, 1f)));
            clear.Duration = TimeSpan.FromMilliseconds(ClaudeMotion.Seconds(ms / 1000) * 1000);
            brush.Properties.StartAnimation("Blur.BlurAmount", clear);
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0, 1);
            fade.InsertKeyFrame(0.7f, 1);
            fade.InsertKeyFrame(1, 0);
            fade.Duration = clear.Duration;
            sprite.StartAnimation("Opacity", fade);
            batch.End();
            batch.Completed += (_, _) =>
            {
                host.Children.Remove(sprite);
                sprite.Dispose();
                if (own && host.Children.Count == 0) ElementCompositionPreview.SetElementChildVisual(el, null);
            };
        }
        catch (Exception ex) { App.LogError(ex); }
    }
}
