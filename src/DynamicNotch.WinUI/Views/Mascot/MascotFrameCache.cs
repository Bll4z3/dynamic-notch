using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Windows.Foundation;
using Windows.UI;

namespace DynamicNotch.Mascots;

/// <summary>
/// Mascot frames baked into GPU texture atlases, one per sprite and canvas size, holding every frame that sprite can
/// show (all phases of its animation, blink and bob variants; one pixel per sprite pixel, 1 px gutters). A sprite visual
/// shows its cell through a nearest-neighbour surface brush, so it stays pixel-crisp at any size, and a tick only moves
/// the brush to another cell (no drawing, no new surface, no allocation). Atlases are baked once per process, ahead of
/// time where possible (<see cref="Prewarm"/>, at idle priority), and redrawn if the graphics device is lost. One cache
/// per compositor (<see cref="For"/>).
/// </summary>
public sealed class MascotFrameCache
{
    private static readonly Dictionary<Compositor, MascotFrameCache> Caches = new();

    public static MascotFrameCache For(Compositor c)
    {
        if (!Caches.TryGetValue(c, out var cache)) Caches[c] = cache = new MascotFrameCache(c);
        return cache;
    }

    /// <summary>One sprite's frames: the surface and where each key's cell starts (DIPs = surface pixels).</summary>
    public sealed class Atlas
    {
        public required CompositionDrawingSurface Surface;
        public required Dictionary<MascotFrameKey, System.Numerics.Vector2> Cells;
        public required List<MascotFrameKey> Keys;
        public required int Width, Height;
    }

    private readonly Compositor _c;
    private readonly CompositionGraphicsDevice _device;
    private readonly Dictionary<(byte Sprite, byte W, byte H), Atlas> _atlases = new();

    private MascotFrameCache(Compositor c)
    {
        _c = c;
        _device = CanvasComposition.CreateCompositionGraphicsDevice(c, Views.SharedCanvas.Device);
        _device.RenderingDeviceReplaced += (_, _) =>
        {
            foreach (var a in _atlases.Values) try { Draw(a); } catch { }
        };
    }

    /// <summary>Dev: frames baked in this process (all compositors).</summary>
    public static int TotalBaked { get; private set; }

    /// <summary>The atlas holding <paramref name="key"/>'s sprite (baked on first use) and the key's cell in it.</summary>
    public Atlas? AtlasFor(in MascotFrameKey key) => AtlasFor(key.Sprite, key.W, key.H);

    /// <summary>The sprite's atlas, or null while the graphics device can't draw (it's retried a moment later, and every
    /// atlas is redrawn when the device comes back): a sprite then just keeps its last frame.</summary>
    public Atlas? AtlasFor(byte sprite, byte w, byte h)
    {
        if (_atlases.TryGetValue((sprite, w, h), out var a)) return a;
        if (Environment.TickCount64 < _retryAt) return null;
        try { return Bake(sprite, w, h); }
        catch (Exception ex)
        {
            _retryAt = Environment.TickCount64 + 2000;
            if (!_failureLogged) { _failureLogged = true; App.LogError(new InvalidOperationException("Mascot frames couldn't be drawn (graphics device busy or lost); retrying", ex)); }
            return null;
        }
    }

    private long _retryAt;
    private bool _failureLogged;

    private Atlas Bake(byte sprite, byte w, byte h)
    {
        Atlas a;
        var keys = MascotPainter.AllKeys(sprite, w, h).Distinct().ToList();
        int cw = w + 1, ch = h + 1; // 1 px transparent gutter: nearest-neighbour never samples a neighbour
        int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(keys.Count * (double)ch / cw)));
        int rows = (keys.Count + cols - 1) / cols;
        var cells = new Dictionary<MascotFrameKey, System.Numerics.Vector2>(keys.Count);
        for (int i = 0; i < keys.Count; i++) cells[keys[i]] = new System.Numerics.Vector2(i % cols * cw, i / cols * ch);
        var surface = _device.CreateDrawingSurface(new Size(cols * cw, rows * ch),
            Microsoft.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, Microsoft.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
        a = new Atlas { Surface = surface, Cells = cells, Keys = keys, Width = cols * cw, Height = rows * ch };
        Draw(a);
        TotalBaked += keys.Count;
        _atlases[(sprite, w, h)] = a;
        return a;
    }

    /// <summary>A brush for showing atlas cells (each sprite visual has its own; it only ever moves between cells).</summary>
    public CompositionSurfaceBrush CreateBrush()
    {
        var b = _c.CreateSurfaceBrush();
        b.Stretch = CompositionStretch.None;
        b.HorizontalAlignmentRatio = 0;
        b.VerticalAlignmentRatio = 0;
        b.BitmapInterpolationMode = CompositionBitmapInterpolationMode.NearestNeighbor;
        return b;
    }

    /// <summary>
    /// Bakes these sprites' atlases one at a time at idle priority (so opening the Claude page never bakes anything
    /// while it animates).
    /// </summary>
    public void Prewarm(IEnumerable<(byte Sprite, byte W, byte H)> sprites)
    {
        var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        var queue = new Queue<(byte, byte, byte)>(sprites);
        void Next()
        {
            if (queue.Count == 0) { Views.SharedCanvas.TrimSoon(); return; }
            var (s, w, h) = queue.Dequeue();
            try { AtlasFor(s, w, h); } catch (Exception ex) { App.LogError(ex); }
            q.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Next);
        }
        q.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Next);
    }

    private void Draw(Atlas a)
    {
        var bytes = new byte[a.Width * a.Height * 4];
        var first = a.Keys[0];
        var canvas = new PixelCanvas(first.W, first.H);
        foreach (var key in a.Keys)
        {
            MascotPainter.Paint(key, canvas);
            var at = a.Cells[key];
            int ox = (int)at.X, oy = (int)at.Y;
            for (int y = 0; y < canvas.H; y++)
                for (int x = 0; x < canvas.W; x++)
                {
                    uint p = canvas.Px[y * canvas.W + x];
                    if (p == 0) continue;
                    int o = ((oy + y) * a.Width + ox + x) * 4;
                    bytes[o] = (byte)p; bytes[o + 1] = (byte)(p >> 8); bytes[o + 2] = (byte)(p >> 16); bytes[o + 3] = (byte)(p >> 24);
                }
        }
        // The bitmap is made on the drawing session's own device (looking the device up separately failed at start-up).
        using var ds = CanvasComposition.CreateDrawingSession(a.Surface);
        using var bmp = CanvasBitmap.CreateFromBytes(ds.Device, bytes, a.Width, a.Height, Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized);
        ds.Clear(Color.FromArgb(0, 0, 0, 0));
        ds.DrawImage(bmp, new Rect(0, 0, a.Width, a.Height), bmp.Bounds, 1, CanvasImageInterpolation.NearestNeighbor);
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
