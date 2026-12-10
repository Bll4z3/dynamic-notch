using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace DynamicNotch.Mascots;

/// <summary>How a role sprite bobs and blinks: the spec's role cards (sections 1–2) or its orbit agents.</summary>
public enum MascotPattern { Card, Orbit }

/// <summary>
/// One mascot as a pure Composition visual (so the orbit can move it without layout): two sprite visuals showing cached
/// frames from <see cref="MascotFrameCache"/>, the second used for the 150 ms cross-fade when the state or role changes
/// (the outgoing sprite keeps animating while it fades). Size = grid × <see cref="PixelSize"/> DIPs, nearest-neighbour.
/// Call <see cref="Tick"/> on each <see cref="MascotClock"/> tick.
/// </summary>
public sealed class MascotVisual
{
    private readonly Compositor _c;
    private readonly MascotFrameCache _cache;
    private readonly SpriteVisual _a, _b;
    private readonly CompositionSurfaceBrush _brushA, _brushB;
    private bool _aFront = true;
    private Look _cur, _prev;
    private long _fadeEnds;
    private CompositionEasingFunction? _ease;

    private struct Look
    {
        public bool IsState;
        public MascotRole Role;
        public MascotState State;
        public MascotPattern Pattern;
        public int Index;
    }

    public MascotVisual(Compositor c, int columns, int rows, double pixelSize)
    {
        _c = c;
        _cache = MascotFrameCache.For(c);
        Columns = columns;
        Rows = rows;
        Root = c.CreateContainerVisual();
        _a = c.CreateSpriteVisual();
        _a.Brush = _brushA = _cache.CreateBrush();
        _b = c.CreateSpriteVisual();
        _b.Brush = _brushB = _cache.CreateBrush();
        _b.Opacity = 0;
        Root.Children.InsertAtTop(_a);
        Root.Children.InsertAtTop(_b);
        PixelSize = pixelSize;
    }

    public ContainerVisual Root { get; }
    public int Columns { get; }
    public int Rows { get; }

    /// <summary>DIPs per sprite pixel.</summary>
    public double PixelSize
    {
        get => _pixel;
        set
        {
            _pixel = value;
            var size = new Vector2((float)(Columns * value), (float)(Rows * value));
            _a.Size = _b.Size = Root.Size = size;
            Place(Front, _cur);
            Place(Back, _prev);
            if (_set) Tick(); // the cell transform follows the new size
        }
    }
    private double _pixel;

    /// <summary>
    /// Centred: the root's origin is the mascot's anchor (place and scale the root there, centre point 0). The anchor is
    /// the middle of the ghost's own body at rest, not its canvas or its animation (hats, props, bobs and jumps don't
    /// move it), except for the laptop sprites (the main ghost Coding, the Coder agent), which keep the spec's placement
    /// because the laptop balances them. Off (default): the canvas's top-left is the origin, as in the spec's cards.
    /// </summary>
    public bool Centered
    {
        get => _centered;
        set { _centered = value; Place(Front, _cur); Place(Back, _prev); }
    }
    private bool _centered;

    /// <summary>The ghost's body at rest (oy 4): columns 2–13, rows 7–17 of the canvas, so its middle is (8, 12.5).</summary>
    public static readonly Vector2 BodyCentre = new(8, 12.5f);

    /// <summary>Where a look is anchored, in sprite pixels (see <see cref="Centered"/>).</summary>
    private Vector2 Anchor(in Look l)
    {
        // The spec's placements: main canvas centre 2 px above the orbit centre (translate(CX−55, CY−52)); agents at (20, 26).
        if (l.IsState && l.State == MascotState.Coding) return new Vector2(Columns / 2f, Rows / 2f + 2 / (float)_pixel);
        if (!l.IsState && l.Role == MascotRole.Coder) return Columns == MascotPainter.AgentW ? new Vector2(10, 13) : new Vector2(Columns / 2f, Rows / 2f);
        return BodyCentre;
    }

    private void Place(SpriteVisual v, in Look l)
    {
        var a = _centered ? Anchor(l) * (float)_pixel : Vector2.Zero;
        v.Offset = new Vector3(-a.X, -a.Y, 0);
    }

    public Vector2 Size => Root.Size;
    public bool IsState => _cur.IsState;
    public MascotState State => _cur.State;
    public MascotRole Role => _cur.Role;

    /// <summary>Shows a subagent role (pattern and index choose the bob and blink phase).</summary>
    public void SetRole(MascotRole role, MascotPattern pattern, int index, bool animate = false) =>
        Change(new Look { Role = role, Pattern = pattern, Index = index }, animate);

    /// <summary>Shows a main-ghost state.</summary>
    public void SetState(MascotState state, bool animate = false) => Change(new Look { IsState = true, State = state }, animate);

    private bool _set;

    private void Change(Look look, bool animate)
    {
        if (_set && look.IsState == _cur.IsState && look.Role == _cur.Role && look.State == _cur.State
            && look.Pattern == _cur.Pattern && look.Index == _cur.Index) return;
        bool first = !_set;
        _set = true;
        if (first || !animate || MascotMotion.Static)
        {
            _cur = look;
            _fadeEnds = 0;
            Place(Front, _cur);
            Front.StopAnimation("Opacity");
            Back.StopAnimation("Opacity");
            Front.Opacity = 1;
            Back.Opacity = 0;
            Tick();
            return;
        }
        // A change mid-fade: settle the running fade first (states hold ≥ 600 ms, so this is rare).
        if (Environment.TickCount64 < _fadeEnds) { Back.StopAnimation("Opacity"); Front.StopAnimation("Opacity"); Back.Opacity = 0; Front.Opacity = 1; }
        _prev = _cur;
        _cur = look;
        _aFront = !_aFront; // the old front becomes the back (fading out, where it was)
        Place(Front, _cur);
        _fadeEnds = Environment.TickCount64 + MascotMotion.CrossFadeMs;
        Tick();
        _ease ??= _c.CreateCubicBezierEasingFunction(new Vector2(0.25f, 0.1f), new Vector2(0.25f, 1f));
        Fade(Front, 0, 1);
        Fade(Back, 1, 0);
    }

    private void Fade(SpriteVisual v, float from, float to)
    {
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, from);
        a.InsertKeyFrame(1, to, _ease!);
        a.Duration = TimeSpan.FromMilliseconds(MascotMotion.CrossFadeMs);
        v.StartAnimation("Opacity", a);
    }

    private SpriteVisual Front => _aFront ? _a : _b;
    private SpriteVisual Back => _aFront ? _b : _a;

    /// <summary>Shows the frame for the clock's current tick (t = 0 when static).</summary>
    public void Tick()
    {
        int t = MascotMotion.Static ? 0 : MascotClock.T;
        SetFrame(Front, _cur, t);
        if (_fadeEnds != 0 && Environment.TickCount64 < _fadeEnds) SetFrame(Back, _prev, t);
    }

    private void SetFrame(SpriteVisual v, in Look l, int t)
    {
        bool still = MascotMotion.Static;
        MascotFrameKey key = l.IsState ? MascotPainter.StateKey(l.State, t, Columns, Rows)
            : l.Pattern == MascotPattern.Card ? MascotPainter.RoleKey(l.Role, t, still ? 4 : (t + l.Index * 3) / 6 % 2 != 0 ? 3 : 4,
                !still && (t + l.Index * 7) % 34 < 2, Columns, Rows)
            : MascotPainter.RoleKey(l.Role, t, 4, !still && (t + l.Index * 7) % 34 < 2, Columns, Rows);
        if (still && l.IsState && key.Blink && l.State != MascotState.Sleeping) key = key with { Blink = false };
        // The sprite's atlas (baked once) and the key's cell in it: the brush only moves.
        var brush = ReferenceEquals(v, _a) ? _brushA : _brushB;
        if (_cache.AtlasFor(key) is not { } atlas) return; // the graphics device is busy: keep the last frame
        if (!ReferenceEquals(brush.Surface, atlas.Surface)) brush.Surface = atlas.Surface;
        var cell = atlas.Cells[key];
        float s = (float)_pixel;
        var m = System.Numerics.Matrix3x2.CreateTranslation(-cell.X, -cell.Y) * System.Numerics.Matrix3x2.CreateScale(s);
        if (brush.TransformMatrix != m) brush.TransformMatrix = m;
    }
}

/// <summary>
/// A mascot as a XAML control, for use anywhere: a role (<see cref="Role"/>) or a main-ghost state (<see cref="State"/>)
/// at <see cref="PixelSize"/> DIPs per sprite pixel on the spec's 22×20 grid. It animates at 8 fps while it's in the
/// tree and <see cref="Live"/>; with Windows animations off it shows a still frame.
/// </summary>
public sealed class MascotSprite : Grid
{
    private readonly MascotVisual _v;
    private bool _loaded, _live = true;

    public MascotSprite(double pixelSize = 6, int columns = MascotPainter.MainW, int rows = MascotPainter.MainH)
    {
        IsHitTestVisible = false;
        var c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _v = new MascotVisual(c, columns, rows, pixelSize);
        ElementCompositionPreview.SetElementChildVisual(this, _v.Root);
        Width = columns * pixelSize;
        Height = rows * pixelSize;
        _v.SetState(MascotState.Idle);
        Loaded += (_, _) => { _loaded = true; Sync(); };
        Unloaded += (_, _) => { _loaded = false; Sync(); };
    }

    public MascotVisual Visual => _v;

    public double PixelSize
    {
        get => _v.PixelSize;
        set { _v.PixelSize = value; Width = _v.Columns * value; Height = _v.Rows * value; }
    }

    public void ShowRole(MascotRole role, int index = 0, MascotPattern pattern = MascotPattern.Card) => _v.SetRole(role, pattern, index);

    public void ShowState(MascotState state, bool animate = true) => _v.SetState(state, animate);

    /// <summary>Animating (default true); false holds the current frame.</summary>
    public bool Live { get => _live; set { _live = value; Sync(); } }

    private void Sync()
    {
        if (_loaded && _live) MascotClock.Add(_v.Tick); else MascotClock.Remove(_v.Tick);
    }
}
