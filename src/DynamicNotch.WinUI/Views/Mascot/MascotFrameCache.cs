using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.UI;

namespace DynamicNotch.Mascots;

/// <summary>
/// Mascot frames baked once into GPU surfaces (one pixel per sprite pixel) and shown through nearest-neighbour surface
/// brushes, so a sprite stays pixel-crisp at any size and a tick only swaps a cached brush (no drawing, no allocation
/// once a frame has been seen). Frames are baked lazily by <see cref="MascotFrameKey"/> and redrawn if the graphics
/// device is lost. One cache per compositor (<see cref="For"/>).
/// </summary>
public sealed class MascotFrameCache
{
    private static readonly Dictionary<Compositor, MascotFrameCache> Caches = new();

    public static MascotFrameCache For(Compositor c)
    {
        if (!Caches.TryGetValue(c, out var cache)) Caches[c] = cache = new MascotFrameCache(c);
        return cache;
    }

    private readonly Compositor _c;
    private readonly CompositionGraphicsDevice _device;
    private readonly Dictionary<MascotFrameKey, (CompositionDrawingSurface Surface, CompositionSurfaceBrush Brush)> _frames = new();
    private readonly Dictionary<(int W, int H), (PixelCanvas Canvas, byte[] Bytes)> _scratch = new();

    private MascotFrameCache(Compositor c)
    {
        _c = c;
        _device = CanvasComposition.CreateCompositionGraphicsDevice(c, CanvasDevice.GetSharedDevice());
        _device.RenderingDeviceReplaced += (_, _) =>
        {
            foreach (var (key, f) in _frames) try { Draw(key, f.Surface); } catch { }
        };
    }

    public int Count => _frames.Count;

    /// <summary>The frame's brush (baked on first use).</summary>
    public CompositionSurfaceBrush Get(in MascotFrameKey key)
    {
        if (_frames.TryGetValue(key, out var f)) return f.Brush;
        var surface = _device.CreateDrawingSurface(new Size(key.W, key.H),
            Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
        Draw(key, surface);
        var brush = _c.CreateSurfaceBrush(surface);
        brush.Stretch = CompositionStretch.Fill;
        brush.BitmapInterpolationMode = CompositionBitmapInterpolationMode.NearestNeighbor;
        _frames[key] = (surface, brush);
        return brush;
    }

    private void Draw(MascotFrameKey key, CompositionDrawingSurface surface)
    {
        if (!_scratch.TryGetValue((key.W, key.H), out var s))
            _scratch[(key.W, key.H)] = s = (new PixelCanvas(key.W, key.H), new byte[key.W * key.H * 4]);
        MascotPainter.Paint(key, s.Canvas);
        MascotPainter.ToBgra(s.Canvas, s.Bytes);
        var device = CanvasComposition.GetCanvasDevice(_device);
        using var bmp = CanvasBitmap.CreateFromBytes(device, s.Bytes, key.W, key.H, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
        using var ds = CanvasComposition.CreateDrawingSession(surface);
        ds.Clear(Color.FromArgb(0, 0, 0, 0));
        ds.DrawImage(bmp, new Rect(0, 0, key.W, key.H), bmp.Bounds, 1, CanvasImageInterpolation.NearestNeighbor);
    }
}

/// <summary>
/// The shared sprite tick (125 ms, 8 fps) and its counter <see cref="T"/>, the spec's <c>t</c>. It runs only while
/// something listens; with <see cref="MascotMotion.Static"/> it doesn't run (sprites hold frame 0).
/// </summary>
public static class MascotClock
{
    private static Microsoft.UI.Dispatching.DispatcherQueueTimer? _timer;
    private static readonly List<Action> Listeners = new();
    private static Action[] _snapshot = Array.Empty<Action>();

    public static int T { get; private set; }

    public static void Add(Action onTick)
    {
        if (Listeners.Contains(onTick)) return;
        Listeners.Add(onTick);
        _snapshot = Listeners.ToArray();
        Update();
    }

    public static void Remove(Action onTick)
    {
        if (!Listeners.Remove(onTick)) return;
        _snapshot = Listeners.ToArray();
        Update();
    }

    /// <summary>Starts or stops the tick (call when <see cref="MascotMotion.Static"/> may have changed).</summary>
    public static void Update()
    {
        bool run = Listeners.Count > 0 && !MascotMotion.Static;
        if (run && _timer == null)
        {
            _timer = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(MascotMotion.TickMs);
            _timer.Tick += (_, _) =>
            {
                T++;
                foreach (var a in _snapshot) a();
            };
        }
        if (_timer == null) return;
        if (run && !_timer.IsRunning) _timer.Start();
        else if (!run && _timer.IsRunning) _timer.Stop();
    }
}
