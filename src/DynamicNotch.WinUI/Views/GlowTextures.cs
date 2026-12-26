using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// The music glow's textures, baked once with Win2D so nothing is blurred or generated per frame:
/// <list type="bullet">
/// <item>White alpha masks (soft disc, feathered ring, sharp and soft particle) whose alpha follows a smooth curve to
/// exactly zero at the edge, with ±1 level of triangular noise in the alpha so large gradients never band. Each glow
/// shape is a colour brush seen through one of these (a CompositionMaskBrush), so its colour stays a cheap,
/// animatable brush colour.</item>
/// <item>The blurred album art (per track): the cover drawn at 320 px, Gaussian-blurred heavily, given a soft round
/// fade so its edges never show, and dithered the same way.</item>
/// </list>
/// Everything is redrawn if the graphics device is lost.
/// </summary>
internal sealed class GlowTextures
{
    // ---- Tuning ----
    private const int ArtSize = 320;        // the blurred art's resolution (it's scaled up a lot; blur hides that)
    private const float ArtBlur = 22f;      // Gaussian blur radius at that size (≈ 7% of the cover)
    private const float ArtFadeFrom = 0.5f; // where (0 = centre, 1 = edge) the art starts fading to transparent
    private const float ArtLiftTo = 0.32f;  // coloured areas are lifted toward this-or-brighter (colour boost on dark covers)
    private const float ArtSaturation = 1.2f, VividSaturation = 1.75f; // the normal and the vivid (high-energy) cover

    private readonly Compositor _c;
    private readonly CompositionGraphicsDevice _device;
    private readonly List<Action> _redraw = new(); // the masks
    private readonly List<(Action Draw, IDisposable[] Owned)> _arts = new();
    private const int ArtsKept = 3; // the two the glow fades between, and the one being replaced

    public GlowTextures(Compositor c)
    {
        _c = c;
        _device = CanvasComposition.CreateCompositionGraphicsDevice(c, SharedCanvas.Device);
        _device.RenderingDeviceReplaced += (_, _) =>
        {
            foreach (var r in _redraw) try { r(); } catch { }
            foreach (var a in _arts) try { a.Draw(); } catch { }
            foreach (var s in _soft) try { s.Draw(); } catch { }
        };
        Disc = Mask(256, r => MathF.Pow(1 - r * r, 2.6f));
        Ring = Mask(256, r => r >= 1 ? 0 : MathF.Exp(-MathF.Pow((r - 0.74f) / 0.1f, 2)) * Math.Clamp((1 - r) / 0.08f, 0, 1));
        Sharp = Mask(64, r => r >= 1 ? 0 : r < 0.2f ? 1 : MathF.Pow(1 - (r - 0.2f) / 0.8f, 2.4f));
        Soft = Mask(64, r => MathF.Pow(1 - r * r, 2));
        // The scrim: a flat core then a long smooth fall.
        Scrim = Mask(256, r => { float t = Math.Clamp((r - 0.5f) / 0.5f, 0, 1); return 1 - t * t * (3 - 2 * t); });
    }

    public CompositionSurfaceBrush Disc { get; }
    public CompositionSurfaceBrush Ring { get; }
    public CompositionSurfaceBrush Sharp { get; }
    public CompositionSurfaceBrush Soft { get; }
    public CompositionSurfaceBrush Scrim { get; }

    /// <summary>A colour seen through a mask (the colour brush can be shared and animated).</summary>
    public CompositionMaskBrush Tinted(CompositionColorBrush colour, CompositionSurfaceBrush mask)
    {
        var b = _c.CreateMaskBrush();
        b.Source = colour;
        b.Mask = mask;
        return b;
    }

    private CompositionSurfaceBrush Mask(int size, Func<float, float> profile)
    {
        var surface = _device.CreateDrawingSurface(new Size(size, size),
            Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
        void Draw()
        {
            var rng = new Random(size * 31 + 7);
            var bytes = new byte[size * size * 4];
            float half = size / 2f;
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = (x + 0.5f - half) / half, dy = (y + 0.5f - half) / half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                float a = r >= 1 ? 0 : Math.Clamp(profile(r), 0, 1);
                byte v = a <= 0 ? (byte)0 : Dither(a * 255, rng);
                int o = (y * size + x) * 4;
                bytes[o] = bytes[o + 1] = bytes[o + 2] = bytes[o + 3] = v; // premultiplied white
            }
            Upload(surface, bytes, size, size);
        }
        Draw();
        _redraw.Add(Draw);
        var brush = _c.CreateSurfaceBrush(surface);
        brush.Stretch = CompositionStretch.Fill;
        return brush;
    }

    /// <summary>
    /// The cover, blurred heavily with a soft round fade, as a brush (null if it can't be drawn). Called once per track.
    /// </summary>
    public (CompositionSurfaceBrush Normal, CompositionSurfaceBrush Vivid)? BlurredArt(SoftwareBitmap art)
    {
        try
        {
            CompositionDrawingSurface NewSurface() => _device.CreateDrawingSurface(new Size(ArtSize, ArtSize),
                Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
            var normal = NewSurface();
            var vivid = NewSurface();
            var source = art.BitmapPixelFormat == BitmapPixelFormat.Bgra8 && art.BitmapAlphaMode == BitmapAlphaMode.Premultiplied
                ? art : SoftwareBitmap.Convert(art, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            void Draw()
            {
                var device = CanvasComposition.GetCanvasDevice(_device);
                using var bmp = CanvasBitmap.CreateFromSoftwareBitmap(device, source);
                using var target = new CanvasRenderTarget(device, ArtSize, ArtSize, 96);
                using (var scaled = new CanvasCommandList(device))
                {
                    using (var ds = scaled.CreateDrawingSession()) ds.DrawImage(bmp, new Rect(0, 0, ArtSize, ArtSize), bmp.Bounds);
                    using var blur = new GaussianBlurEffect { Source = scaled, BlurAmount = ArtBlur, BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Quality };
                    using var ds2 = target.CreateDrawingSession();
                    ds2.Clear(Color.FromArgb(255, 0, 0, 0));
                    ds2.DrawImage(blur);
                }
                var blurred = target.GetPixelBytes();
                Upload(normal, Grade(blurred, ArtSaturation, ArtLiftTo, seed: 11), ArtSize, ArtSize);
                Upload(vivid, Grade(blurred, VividSaturation, ArtLiftTo + 0.1f, seed: 13), ArtSize, ArtSize);
            }
            Draw();
            SharedCanvas.TrimSoon();
            CompositionSurfaceBrush Brush(CompositionDrawingSurface s) { var b = _c.CreateSurfaceBrush(s); b.Stretch = CompositionStretch.Fill; b.BitmapInterpolationMode = CompositionBitmapInterpolationMode.MagLinearMinLinearMipLinear; return b; }
            var brushes = (Normal: Brush(normal), Vivid: Brush(vivid));
            _arts.Add((Draw, new IDisposable[] { brushes.Normal, brushes.Vivid, normal, vivid }));
            while (_arts.Count > ArtsKept)
            {
                foreach (var d in _arts[0].Owned) try { d.Dispose(); } catch { }
                _arts.RemoveAt(0);
            }
            return brushes;
        }
        catch (Exception ex) { App.LogError(new InvalidOperationException("Blurred album art unavailable", ex)); return null; }
    }

    private readonly List<(SoftwareBitmap Art, float Px, CompositionDrawingSurface Surface, CompositionSurfaceBrush Brush, Action Draw)> _soft = new();
    private const int SoftKept = 3;

    /// <summary>
    /// The cover lightly blurred for the media player's track change (motion blur, technique C): centre-cropped to a
    /// square like the art's UniformToFill, drawn at <see cref="BlurTuning.SoftArtPx"/> and Gaussian-blurred by
    /// <paramref name="blurPx"/> (texture pixels), with no grade and no fade. Drawn straight into the surface (no read
    /// back), cached per cover; the latest few are kept. Null if it can't be drawn.
    /// </summary>
    public CompositionSurfaceBrush? SoftArt(SoftwareBitmap art, float blurPx)
    {
        foreach (var s in _soft)
            if (ReferenceEquals(s.Art, art) && s.Px == blurPx) return s.Brush;
        try
        {
            int size = BlurTuning.SoftArtPx;
            var surface = _device.CreateDrawingSurface(new Size(size, size),
                Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
            var source = art.BitmapPixelFormat == BitmapPixelFormat.Bgra8 && art.BitmapAlphaMode == BitmapAlphaMode.Premultiplied
                ? art : SoftwareBitmap.Convert(art, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            void Draw()
            {
                var device = CanvasComposition.GetCanvasDevice(_device);
                using var bmp = CanvasBitmap.CreateFromSoftwareBitmap(device, source);
                var b = bmp.Bounds;
                double side = Math.Min(b.Width, b.Height);
                var crop = new Rect(b.X + (b.Width - side) / 2, b.Y + (b.Height - side) / 2, side, side);
                using var scaled = new CanvasCommandList(device);
                using (var ds = scaled.CreateDrawingSession()) ds.DrawImage(bmp, new Rect(0, 0, size, size), crop);
                using var blur = new GaussianBlurEffect { Source = scaled, BlurAmount = Math.Max(0, blurPx), BorderMode = EffectBorderMode.Hard, Optimization = EffectOptimization.Quality };
                using var target = CanvasComposition.CreateDrawingSession(surface);
                target.Clear(Color.FromArgb(0, 0, 0, 0));
                target.DrawImage(blur);
            }
            Draw();
            SharedCanvas.TrimSoon();
            var brush = _c.CreateSurfaceBrush(surface);
            brush.Stretch = CompositionStretch.Fill;
            brush.BitmapInterpolationMode = CompositionBitmapInterpolationMode.MagLinearMinLinearMipLinear;
            _soft.Add((art, blurPx, surface, brush, Draw));
            while (_soft.Count > SoftKept)
            {
                var old = _soft[0];
                _soft.RemoveAt(0);
                try { old.Brush.Dispose(); old.Surface.Dispose(); } catch { }
            }
            return brush;
        }
        catch (Exception ex) { App.LogError(new InvalidOperationException("Soft album art unavailable", ex)); return null; }
    }

    /// <summary>
    /// Colour-grades the blurred cover (no effects at run time): saturation × <paramref name="saturation"/> around each
    /// pixel's luminance, the coloured parts lifted toward a glowing brightness (by how saturated they are, so blacks
    /// and greys stay dark: a dark cover's colours glow instead of turning brown), the soft round fade, and dithering.
    /// Output is valid premultiplied alpha (colour never above alpha).
    /// </summary>
    private static byte[] Grade(byte[] src, float saturation, float liftTo, int seed) // seed: kept so callers read the same (no noise any more)
    {
        var bytes = new byte[src.Length];
        float half = ArtSize / 2f;
        for (int y = 0; y < ArtSize; y++)
        for (int x = 0; x < ArtSize; x++)
        {
            float dx = (x + 0.5f - half) / half, dy = (y + 0.5f - half) / half;
            float t = Math.Clamp((MathF.Sqrt(dx * dx + dy * dy) - ArtFadeFrom) / (1 - ArtFadeFrom), 0, 1);
            float fade = 1 - t * t * (3 - 2 * t);
            int o = (y * ArtSize + x) * 4;
            if (fade <= 0) continue; // fully transparent
            float b = src[o] / 255f, g = src[o + 1] / 255f, r = src[o + 2] / 255f;
            float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
            r = Math.Clamp(luma + (r - luma) * saturation, 0, 1);
            g = Math.Clamp(luma + (g - luma) * saturation, 0, 1);
            b = Math.Clamp(luma + (b - luma) * saturation, 0, 1);
            float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b));
            float sat = max <= 0 ? 0 : (max - min) / max;
            float lifted = max + (liftTo + (1 - liftTo) * MathF.Sqrt(max) - max) * Math.Clamp(sat * 1.4f, 0, 1);
            float gain = max > 0.004f ? lifted / max : 1;
            // No per-pixel dither here: this texture is stretched ~4x across the notch, so noise at its own resolution showed as
            // blocks while the glow faded in. The bilinear stretch already smooths any banding.
            byte a = (byte)Math.Round(255 * fade);
            bytes[o] = Math.Min(a, (byte)Math.Round(Math.Min(1, b * gain) * 255 * fade));
            bytes[o + 1] = Math.Min(a, (byte)Math.Round(Math.Min(1, g * gain) * 255 * fade));
            bytes[o + 2] = Math.Min(a, (byte)Math.Round(Math.Min(1, r * gain) * 255 * fade));
            bytes[o + 3] = a;
        }
        return bytes;
    }

    /// <summary>Rounds with ±1 level of triangular noise: smooth gradients without visible steps.</summary>
    private static byte Dither(float v, Random rng)
    {
        float n = (float)(rng.NextDouble() - rng.NextDouble()); // triangular, -1..1
        return (byte)Math.Clamp(MathF.Round(v + n), 0, 255);
    }

    private void Upload(CompositionDrawingSurface surface, byte[] bytes, int w, int h)
    {
        var device = CanvasComposition.GetCanvasDevice(_device);
        using var bmp = CanvasBitmap.CreateFromBytes(device, bytes, w, h, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
        using var ds = CanvasComposition.CreateDrawingSession(surface);
        ds.Clear(Color.FromArgb(0, 0, 0, 0));
        ds.DrawImage(bmp);
    }
}
