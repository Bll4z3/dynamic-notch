using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// A selection pill that glides between items (the Claude page's session tabs, the question card's chips), drawn on the
/// compositor behind them. Its left and right edges are two springs: moving to another item the edge in front leads and
/// the one behind trails, so it stretches and catches up like the page navigator's jelly
/// (<see cref="NavigatorTuning.LeadEdge"/> / <see cref="NavigatorTuning.TrailEdge"/>). Put it in the same panel space as
/// the items (x = the item's ActualOffset.X) and call <see cref="MoveTo"/> after layout; repeated calls to the same spot
/// do nothing.
/// </summary>
internal sealed class ClaudeGlidePill : Canvas
{
    private readonly CompSpring _l, _r, _o;
    private readonly CompositionColorBrush _fill, _stroke;
    private double _toL = double.NaN, _toR = double.NaN;

    public ClaudeGlidePill(double height)
    {
        IsHitTestVisible = false;
        Height = height;
        var c = Anim.VisualOf(this).Compositor;
        var p = c.CreatePropertySet();
        _l = new CompSpring(p, "l", NavigatorTuning.LeadEdge, 0, precision: 10);
        _r = new CompSpring(p, "r", NavigatorTuning.LeadEdge, 0, precision: 10);
        _o = new CompSpring(p, "o", Motion.FadeIn, 0);
        float h = (float)height;
        var shapes = c.CreateShapeVisual();
        shapes.Size = new Vector2(4000, h);
        var geo = c.CreateRoundedRectangleGeometry();
        geo.CornerRadius = new Vector2(h / 2 - 0.5f);
        geo.StartAnimation("Offset", Anim.Expr(c, "Vector2(p.l + 0.5, 0.5)", ("p", p)));
        var size = Anim.Expr(c, "Vector2(Max(0, p.r - p.l - 1), H - 1)", ("p", p));
        size.SetScalarParameter("H", h);
        geo.StartAnimation("Size", size);
        _fill = c.CreateColorBrush(Theme.TileBrush.Color);
        _stroke = c.CreateColorBrush(Theme.TileBorderBrush.Color);
        var shape = c.CreateSpriteShape(geo);
        shape.FillBrush = _fill;
        shape.StrokeBrush = _stroke;
        shape.StrokeThickness = 1;
        shapes.Shapes.Add(shape);
        shapes.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.o, 0, 1)", ("p", p)));
        ElementCompositionPreview.SetElementChildVisual(this, shapes);
    }

    /// <summary>The pill's fill and border (read on every move, so a theme change is picked up).</summary>
    public Func<Color> FillColor { get; set; } = () => Theme.TileBrush.Color;
    public Func<Color> StrokeColor { get; set; } = () => Theme.TileBorderBrush.Color;

    public void MoveTo(double left, double right, bool animate)
    {
        if (Math.Abs(left - _toL) < 0.5 && Math.Abs(right - _toR) < 0.5 && _o.Target >= 1) return;
        _fill.Color = FillColor();
        _stroke.Color = StrokeColor();
        animate &= !ClaudeMotion.Plain;
        bool appear = double.IsNaN(_toL) || _o.Value < 0.05;
        if (!animate || appear)
        {
            _l.Snap(left);
            _r.Snap(right);
            if (animate) _o.SetTarget(1, Motion.FadeIn); else _o.Snap(1);
        }
        else
        {
            // Moving right the right edge leads (and the left one trails); a width change in place moves both together.
            bool moved = Math.Abs(left - _toL) >= 0.5;
            bool right_ = left > _toL;
            var lead = ClaudeMotion.Spring(NavigatorTuning.LeadEdge);
            var trail = moved ? ClaudeMotion.Spring(NavigatorTuning.TrailEdge) : lead;
            _l.SetTarget(left, right_ ? trail : lead);
            _r.SetTarget(right, right_ ? lead : trail);
            _o.SetTarget(1, Motion.FadeIn);
        }
        _toL = left;
        _toR = right;
    }

    public void Hide(bool animate)
    {
        if (_o.Target > 0) { if (animate && !ClaudeMotion.Plain) _o.SetTarget(0, Motion.FadeOut); else _o.Snap(0); }
        _toL = _toR = double.NaN;
    }
}
