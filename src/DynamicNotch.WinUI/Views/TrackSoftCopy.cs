using System.Numerics;
using DynamicNotch.Animation;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace DynamicNotch.Views;

/// <summary>
/// One line of the media player's track text with a soft copy for the track change (docs/BLUR-PLAN.md Phase C,
/// technique B, the lyrics' <c>EnsureSoft</c> recipe): the text's alpha mask through a <see cref="DropShadow"/>, cross-faded
/// against the sharp text while the new song slides in. No backdrop.
/// <para>
/// The text's own Opacity already carries the track slide's fade, so the sharp text dims through a plain wrapper
/// (<c>_dim</c>) instead; the soft copy sits in a sibling host over the same cell and follows the text's slide and fade
/// by expression. The line measures and arranges exactly like the bare text (trimming and alignment unchanged). At
/// rest, and whenever blur is off, the dimmer is exactly 1 and the copy is hidden.
/// </para>
/// </summary>
internal sealed class SoftTextLine : Grid
{
    private readonly Border _dim = new(), _softHost = new() { IsHitTestVisible = false };
    private SpriteVisual? _sprite;
    private DropShadow? _shadow;
    private bool _bound, _failed;
    private BlurCopies? _copies;
    private string _term = "0", _slide = "Vector3(0, 0, 0)";
    private (string name, CompositionObject obj)[] _refs = Array.Empty<(string, CompositionObject)>();

    public SoftTextLine(TextBlock text)
    {
        Text = text;
        _dim.Child = text;
        Children.Add(_dim);
        Children.Add(_softHost);
        Loaded += (_, _) => { if (MotionBlur.Enabled) EnsureBuilt(); };
    }

    public TextBlock Text { get; }

    /// <summary>
    /// What the copy follows: <paramref name="term"/> (0 sharp … 1 soft) and the text's slide <paramref name="slide"/>
    /// (a Vector3 expression, the same maths as the text's own Translation), over <paramref name="refs"/>. The text's
    /// visual is "x" and the global blur set "MB" (don't use those names). <paramref name="copies"/> shows / hides it.
    /// </summary>
    public void Bind(BlurCopies copies, string term, string slide, params (string name, CompositionObject obj)[] refs)
    {
        if (_bound) return;
        _bound = true;
        _copies = copies;
        _term = term;
        _slide = slide;
        _refs = refs;
        var c = Anim.VisualOf(this).Compositor;
        // The sharp text gives way to the copy (1 at rest, and 1 with blur off: MB.K = 0).
        Anim.VisualOf(_dim).StartAnimation("Opacity", Expr(c, $"1 - {Anim.F(BlurTuning.SoftTextDim)} * Clamp({term}, 0, 1) * (MB.K > 0 ? 1 : 0)")); // blur
        copies.Showing += RefreshColour;
        if (IsLoaded && MotionBlur.Enabled) EnsureBuilt();
    }

    /// <summary>Builds the copy now if it isn't yet (call before arming; normally done on Loaded).</summary>
    public void EnsureBuilt()
    {
        if (_sprite != null || _failed || !_bound || _copies == null) return;
        try
        {
            var c = Anim.VisualOf(this).Compositor;
            var root = c.CreateContainerVisual();
            root.RelativeSizeAdjustment = Vector2.One;
            var sprite = c.CreateSpriteVisual();
            sprite.RelativeSizeAdjustment = Vector2.One; // the host has the text's box: same cell, same size
            var shadow = c.CreateDropShadow();
            shadow.Mask = Text.GetAlphaMask(); // a live brush owned by XAML (follows the text): never disposed
            shadow.Offset = Vector3.Zero;
            shadow.Color = ColourOf(Text);
            double radius = BlurTuning.SoftTextBase + BlurTuning.SoftTextPerPt * Text.FontSize;
            shadow.StartAnimation("BlurRadius", Expr(c, $"Min({Anim.F(BlurTuning.Cap)}, MB.K * {Anim.F(radius)} * Clamp({_term}, 0, 1))")); // blur
            shadow.StartAnimation("Opacity", Expr(c, $"x.Opacity * {Anim.F(BlurTuning.SoftTextOpacity)} * Clamp(({_term}) * {Anim.F(BlurTuning.SoftTextRise)}, 0, 1)")); // blur
            sprite.Shadow = shadow;
            sprite.StartAnimation("Offset", Expr(c, _slide)); // blur: follows the text's own slide
            root.Children.InsertAtTop(sprite);
            ElementCompositionPreview.SetElementChildVisual(_softHost, root);
            _sprite = sprite;
            _shadow = shadow;
            _copies.Add(root);
        }
        catch (Exception ex)
        {
            _failed = true;
            App.LogError(new InvalidOperationException("Soft track text unavailable", ex));
        }
    }

    private void RefreshColour()
    {
        if (_shadow != null) _shadow.Color = ColourOf(Text);
    }

    private static Windows.UI.Color ColourOf(TextBlock t) =>
        t.Foreground is SolidColorBrush b ? b.Color : Windows.UI.Color.FromArgb(255, 245, 245, 247);

    private ExpressionAnimation Expr(Compositor c, string text)
    {
        var e = c.CreateExpressionAnimation(text);
        e.SetReferenceParameter("MB", MotionBlur.Props(c));
        e.SetReferenceParameter("x", Anim.VisualOf(Text));
        foreach (var (name, obj) in _refs) e.SetReferenceParameter(name, obj);
        return e;
    }
}

/// <summary>
/// The album art's soft copy for the track change (technique C): a cover blurred once with Win2D
/// (<see cref="GlowTextures.SoftArt"/>), as the art image's child visual, so it slides, fades, scales and clips with it.
/// The cover is opaque, so its opacity alone cross-fades sharp ⇄ soft. No backdrop, nothing per frame.
/// </summary>
internal sealed class SoftArtCopy
{
    private readonly SpriteVisual _sprite;
    private CompositionSurfaceBrush? _brush;

    /// <param name="term">0 sharp … 1 soft, over <paramref name="refs"/> (the global blur set is "MB").</param>
    public SoftArtCopy(FrameworkElement image, BlurCopies copies, string term, params (string name, CompositionObject obj)[] refs)
    {
        var c = Anim.VisualOf(image).Compositor;
        _sprite = c.CreateSpriteVisual();
        _sprite.RelativeSizeAdjustment = Vector2.One;
        var e = c.CreateExpressionAnimation($"Clamp({term}, 0, 1) * (MB.K > 0 ? 1 : 0)");
        e.SetReferenceParameter("MB", MotionBlur.Props(c));
        foreach (var (name, obj) in refs) e.SetReferenceParameter(name, obj);
        _sprite.StartAnimation("Opacity", e); // blur
        ElementCompositionPreview.SetElementChildVisual(image, _sprite);
        copies.Add(_sprite);
    }

    /// <summary>The baked soft cover (null: none, so nothing draws over the art).</summary>
    public CompositionSurfaceBrush? Brush
    {
        get => _brush;
        set { _brush = value; _sprite.Brush = value; }
    }
}
