using System.IO;
using System.Numerics;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.Views;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI;

namespace DynamicNotch.Animation;

/// <summary>
/// Motion blur that only FOLLOWS the animations (docs/BLUR-PLAN.md). A layer is a backdrop Gaussian blur sprite whose
/// amount is an ExpressionAnimation over values the animations already write (the notch set "N", StaggerGroup blocks'
/// visual Opacity, CompSpring sets), so the compositor computes it every frame and the UI thread does nothing per frame.
/// A layer is shown when its spring is retargeted (<see cref="CompSpring.Changed"/>) and hidden by one timer once the
/// spring settles (<see cref="SpringModel.RemainingDuration"/>), so it costs nothing at rest. No spring, timing or curve
/// is touched here.
/// <para>
/// Off whenever <see cref="ClaudeMotion.Plain"/> holds (performance mode, Windows animations off, the Reduced feel) and
/// when Settings ▸ Customisation ▸ Motion ▸ Blur effects is off. The strength and the switch apply live through one
/// global scalar ("MB.K") that every layer's expression reads.
/// </para>
/// </summary>
public static class MotionBlur
{
    private static bool _pref = true;
    private static string _strength = "standard";
    private static bool _lastEnabled;
    private static readonly Dictionary<Compositor, CompositionPropertySet> Sets = new();
    private static readonly Dictionary<(Compositor, bool, bool), CompositionEffectFactory> Factories = new();
    private static readonly Dictionary<Compositor, BlurPool> Pools = new();
    private static readonly List<WeakReference<BlurLayer>> Layers = new();

    /// <summary>Dev (`--blur off|subtle|standard|strong`): overrides the saved setting for this session (never saved).</summary>
    public static string? DevOverride { get; set; }
    /// <summary>Dev (`--blur-debug`): tints every live layer and logs each show / hide to logs\blur.log.</summary>
    public static bool Debug { get; set; }

    /// <summary>The saved (or overridden) "Blur effects" switch.</summary>
    public static bool Preference => DevOverride switch { "off" => false, null => _pref, _ => true };
    /// <summary>The saved (or overridden) strength: subtle | standard | strong.</summary>
    public static string Strength => DevOverride is "subtle" or "standard" or "strong" ? DevOverride : _strength;

    /// <summary>Blur draws at all: the switch is on and motion isn't plain. Same rule as <see cref="ClaudeMotion.Plain"/>.</summary>
    public static bool Enabled => Gate(Preference, Motion.LowPower, Anim.Enabled, Motion.Feel);

    /// <summary>The pure rule behind <see cref="Enabled"/> (the selftest checks it against ClaudeMotion.Plain).</summary>
    public static bool Gate(bool preference, bool lowPower, bool animations, string feel) =>
        preference && !lowPower && animations && feel != "reduced";

    /// <summary>The scalar every layer multiplies by: the strength factor, or 0 when blur is off.</summary>
    public static double K => Enabled ? BlurTuning.Factor(Strength) : 0;

    /// <summary>The Customisation values changed (ThemeService): applies them live.</summary>
    public static void SetPreference(bool on, string? strength)
    {
        _pref = on;
        _strength = strength is "subtle" or "strong" ? strength : "standard";
        Refresh();
    }

    /// <summary>
    /// Re-reads everything <see cref="Enabled"/> depends on (called after the Customisation values, performance mode or
    /// Windows' animation setting change): updates MB.K and hides every live layer at once when blur turned off.
    /// </summary>
    public static void Refresh()
    {
        bool on = Enabled;
        float k = (float)K;
        foreach (var s in Sets.Values) s.InsertScalar("K", k);
        if (!on)
            foreach (var w in Layers.ToArray())
                if (w.TryGetTarget(out var layer)) layer.Hide();
        if (on && !_lastEnabled)
            foreach (var c in Sets.Keys.ToArray()) WarmFactories(c);
        if (on != _lastEnabled) Log($"blur {(on ? "on" : "off")} (setting={Preference}, strength={Strength}, lowPower={Motion.LowPower}, animations={Anim.Enabled}, feel={Motion.Feel})");
        _lastEnabled = on;
        Layers.RemoveAll(w => !w.TryGetTarget(out _));
    }

    /// <summary>The global set ("MB") with "K" for this compositor.</summary>
    public static CompositionPropertySet Props(Compositor c)
    {
        if (!Sets.TryGetValue(c, out var s))
        {
            s = c.CreatePropertySet();
            s.InsertScalar("K", (float)K);
            Sets[c] = s;
        }
        return s;
    }

    /// <summary>Compiles the blur effects now (start-up), so the first layer never costs a frame.</summary>
    public static void Warm(Compositor c)
    {
        Props(c);
        _lastEnabled = Enabled;
        if (_lastEnabled) WarmFactories(c);
    }

    private static void WarmFactories(Compositor c)
    {
        try { Factory(c, hard: true); Factory(c, hard: false); Factory(c, hard: false, speed: true); }
        catch (Exception ex) { App.LogError(new InvalidOperationException("Motion blur effects unavailable", ex)); }
    }

    /// <summary>
    /// The cached backdrop-blur factory: Gaussian blur named "Blur" over the source "backdrop", animatable
    /// "Blur.BlurAmount". <paramref name="hard"/>: Hard borders (surface layers: the edge never fades to transparent
    /// black, so no rim on the see-through window); otherwise Soft (padded item layers on opaque fills).
    /// Blur layers use Balanced: Speed pre-scales even at small radii, which showed as a doubled, shifted copy of text
    /// near the end of a slide (a radius of a few DIPs at full opacity). <paramref name="speed"/>: the permission
    /// card's fixed ClearBlur keeps its original Speed look.
    /// </summary>
    public static CompositionEffectFactory Factory(Compositor c, bool hard, bool speed = false)
    {
        if (Factories.TryGetValue((c, hard, speed), out var f)) return f;
        var effect = new GaussianBlurEffect
        {
            Name = "Blur",
            BlurAmount = 0f,
            BorderMode = hard ? EffectBorderMode.Hard : EffectBorderMode.Soft,
            Optimization = speed ? EffectOptimization.Speed : EffectOptimization.Balanced,
            Source = new CompositionEffectSourceParameter("backdrop"),
        };
        f = c.CreateEffectFactory(effect, new[] { "Blur.BlurAmount" });
        Factories[(c, hard, speed)] = f;
        return f;
    }

    /// <summary>The shared pool of item layers for this compositor.</summary>
    public static BlurPool Pool(Compositor c)
    {
        if (!Pools.TryGetValue(c, out var p)) Pools[c] = p = new BlurPool(c);
        return p;
    }

    internal static void Register(BlurLayer layer) => Layers.Add(new WeakReference<BlurLayer>(layer));

    private static readonly string LogPath = Path.Combine(SettingsService.DataFolder, "logs", "blur.log");

    /// <summary>One line in logs\blur.log (only with `--blur-debug`).</summary>
    internal static void Log(string line)
    {
        if (!Debug) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }
}

/// <summary>
/// The blur terms, written once (docs/BLUR-PLAN.md "Driver shapes"). Each returns expression text that is 0 (sharp) or
/// up to 1 (full radius); a layer multiplies it by MB.K and its radius. The *Value methods are the same maths in C#
/// for the selftest.
/// </summary>
public static class BlurExpr
{
    /// <summary>0 hidden … 1 shown: blurred while arriving, sharp once there (overshoot past 1 stays sharp).</summary>
    public static string Appear(string x) => $"(1 - Clamp({x}, 0, 1))";
    /// <summary>0 … 1 between two shown states: sharp at both ends, most blurred halfway.</summary>
    public static string Between(string x) => $"Clamp(4 * ({x}) * (1 - ({x})), 0, 1)";
    /// <summary>The pager's fractional page on set <paramref name="n"/>: sharp on a page, most blurred halfway between two.</summary>
    public static string Page(string n) => $"Clamp(2 * Abs({n}.Page - Floor({n}.Page + 0.5)), 0, 1)";
    /// <summary>How close the pager on set <paramref name="n"/> is to the page index stored in <c>{n}.{idx}</c>: 1 on it,
    /// 0 a slot or more away (and 0 when the index is negative: that page isn't in the strip).</summary>
    public static string Near(string n, string idx) => $"({n}.{idx} >= 0 ? 1 - Clamp(Abs({n}.Page - {n}.{idx}), 0, 1) : 0)";
    /// <summary>The average of several 0..1 values (e.g. block visuals' Opacity).</summary>
    public static string Avg(IReadOnlyList<string> xs) => xs.Count == 0 ? "1" : $"(({string.Join(" + ", xs)}) / {xs.Count})";
    /// <summary>The largest of several terms.</summary>
    public static string Max(params string[] terms) => terms.Length == 0 ? "0" : terms.Aggregate((a, b) => $"Max({a}, {b})");

    public static double AppearValue(double x) => 1 - Math.Clamp(x, 0, 1);
    public static double BetweenValue(double x) => Math.Clamp(4 * x * (1 - x), 0, 1);
    public static double PageValue(double page) => Math.Clamp(2 * Math.Abs(page - Math.Floor(page + 0.5)), 0, 1);
    public static double NearValue(double page, double idx) => idx >= 0 ? 1 - Math.Clamp(Math.Abs(page - idx), 0, 1) : 0;
    /// <summary>The blur a layer draws for a term (what its expression computes).</summary>
    public static double Amount(double k, double radius, double term) => Math.Min(BlurTuning.Cap, k * radius * term);
}

/// <summary>
/// The open notch's surface terms over the notch set (Page, AskIdx, PalIdx, AskOv, PalOv, FrameOpen), as expression
/// text and the same maths in C# for the selftest. Each is 0 at every resting position.
/// </summary>
public static class BlurTerms
{
    private static string NearOverlay(string n) => $"Max({BlurExpr.Near(n, "AskIdx")}, {BlurExpr.Near(n, "PalIdx")})";

    /// <summary>1 while the pager is within a slot of Ask or the palette as a page (their layers slide with the pager
    /// there and cover everything), else 0. It flips only on a whole page, where the Page term is 0.</summary>
    public static string OverlayMask(string n) => $"({NearOverlay(n)} > 0 ? 1 : 0)";

    /// <summary>
    /// The overlay layer (over Ask and the palette): their slide in / out as header-icon overlays (sharp at both ends),
    /// a page slide to or from them as pages (the same radius as any page slide), and the fade as the notch closes
    /// with one up (sharp at both ends: this layer doesn't fade with them and sits above the closed notch's layers).
    /// </summary>
    public static string Overlay(string n) => BlurExpr.Max(
        BlurExpr.Between($"{n}.AskOv"),
        BlurExpr.Between($"{n}.PalOv"),
        $"({BlurExpr.Page(n)} * {OverlayMask(n)} * {Anim.F(BlurTuning.Page / BlurTuning.Overlay)})",
        $"({BlurExpr.Between($"{n}.FrameOpen")} * Clamp(Max(Max({n}.AskOv, {n}.PalOv), {NearOverlay(n)}), 0, 1))");

    /// <summary>The pager's page-slide term (relative to its Entrance radius), left to the overlay layer next to Ask /
    /// the palette so nothing blurs twice.</summary>
    public static string PagerSlide(string n) =>
        $"({BlurExpr.Page(n)} * (1 - {OverlayMask(n)}) * {Anim.F(BlurTuning.Page / BlurTuning.Entrance)})";

    private static double NearOverlayValue(double page, double askIdx, double palIdx) =>
        Math.Max(BlurExpr.NearValue(page, askIdx), BlurExpr.NearValue(page, palIdx));
    public static double OverlayMaskValue(double page, double askIdx, double palIdx) => NearOverlayValue(page, askIdx, palIdx) > 0 ? 1 : 0;

    public static double OverlayValue(double page, double askIdx, double palIdx, double askOv, double palOv, double frameOpen) =>
        new[]
        {
            BlurExpr.BetweenValue(askOv),
            BlurExpr.BetweenValue(palOv),
            BlurExpr.PageValue(page) * OverlayMaskValue(page, askIdx, palIdx) * BlurTuning.Page / BlurTuning.Overlay,
            BlurExpr.BetweenValue(frameOpen) * Math.Clamp(Math.Max(Math.Max(askOv, palOv), NearOverlayValue(page, askIdx, palIdx)), 0, 1),
        }.Max();

    public static double PagerSlideValue(double page, double askIdx, double palIdx) =>
        BlurExpr.PageValue(page) * (1 - OverlayMaskValue(page, askIdx, palIdx)) * BlurTuning.Page / BlurTuning.Entrance;

    /// <summary>
    /// The closed activity pill (Phase B): its reveal / hide on <c>{n}.Act</c>, and the kind swap of the three-block view
    /// (the average of the block visuals' Opacity), counted only while <paramref name="gate"/> (a 0 / 1 scalar) says that
    /// view is the one showing: the other views (Next song, sign-in code, pairing, phone message) leave its blocks
    /// wherever they were.
    /// </summary>
    public static string Activity(string n, IReadOnlyList<string> blocks, string gate) =>
        BlurExpr.Max(BlurExpr.Appear($"{n}.Act"), $"({BlurExpr.Appear(BlurExpr.Avg(blocks))} * {gate})");

    public static double ActivityValue(double act, double blocksAverage, double gate) =>
        Math.Max(BlurExpr.AppearValue(act), BlurExpr.AppearValue(blocksAverage) * gate);
}

/// <summary>
/// How long a stagger entrance or exit runs, worked out read-only from the same numbers <see cref="StaggerGroup"/>
/// uses (its Show / Hide delays and presets), so a layer that follows it hides once its last block has settled.
/// Nothing here starts or changes a real spring.
/// </summary>
public static class BlurTiming
{
    /// <summary>One stagger block as the blur sees it (its order, whether it leaves layered, its own preset).</summary>
    public readonly record struct Block(double Order, bool Layered = false, SpringPreset? Preset = null);

    /// <summary>Seconds a spring with <paramref name="preset"/> takes from <paramref name="from"/> to rest at
    /// <paramref name="to"/> (same tuning as the real ones; a throwaway model, never bound to anything).</summary>
    public static double Settle(SpringPreset preset, double from = 0, double to = 1)
    {
        var m = new SpringModel(preset, from);
        m.SetTarget(to, preset);
        return m.SettleDuration();
    }

    /// <summary>Entrance: the latest block's delay (as StaggerGroup.Show) plus its settle time.</summary>
    public static double ShowTail(IEnumerable<Block> blocks, double first)
    {
        double step = Motion.StaggerStepMs / 1000.0 * Motion.StaggerScale, tail = 0;
        foreach (var b in blocks)
        {
            var preset = Motion.LowPower ? Motion.StaggerIn : b.Preset ?? Motion.StaggerIn;
            tail = Math.Max(tail, Math.Max(0, b.Order - first) * step + Settle(preset));
        }
        return tail;
    }

    /// <summary>Exit: the latest block's delay (as StaggerGroup.Hide: layered blocks leave in reverse) plus the fade out.</summary>
    public static double HideTail(IEnumerable<Block> blocks, double lastLayered)
    {
        double step = Motion.StaggerHideStepMs / 1000.0 * Motion.StaggerScale, fade = Settle(Motion.FadeOut, 1, 0), tail = 0;
        foreach (var b in blocks)
            tail = Math.Max(tail, (b.Layered ? Math.Max(0, lastLayered - b.Order) * step : 0) + fade);
        return tail;
    }
}

/// <summary>
/// One backdrop-blur layer for one moving surface. Built once on its first <see cref="Arm"/> (the factory is already
/// compiled) and afterwards only shown and hidden; its expressions stay bound (cheap scalar maths), the blur itself is
/// drawn only while the sprite is visible.
/// </summary>
public sealed class BlurLayer
{
    private readonly Compositor _c;
    private readonly bool _hard;
    private SpriteVisual? _sprite;
    private CompositionEffectBrush? _brush;
    private ContainerVisual? _host;
    private DispatcherQueueTimer? _timer;
    private bool _failed;
    private double _until, _shownAt;
    private string? _term;
    private double _radius;
    private (string name, CompositionObject obj)[] _refs = Array.Empty<(string, CompositionObject)>();
    private Vector3 _offset;
    private Vector2 _size;
    private ExpressionAnimation? _sizeExpr;
    private CompositionClip? _clip;

    /// <param name="hard">Hard borders (surface layers) or Soft (padded item layers).</param>
    public BlurLayer(Compositor c, string name, bool hard = true)
    {
        _c = c;
        Name = name;
        _hard = hard;
        MotionBlur.Register(this);
    }

    public string Name { get; }
    public Compositor Compositor => _c;
    public bool IsShown => _sprite?.IsVisible == true;
    /// <summary>Raised when the layer hides (its motion settled, or blur turned off).</summary>
    public event Action? Hidden;

    /// <summary>Puts the layer on top of <paramref name="host"/>'s children (it blurs what is drawn under it there).</summary>
    public void Attach(ContainerVisual host)
    {
        if (_host == host) return;
        Detach();
        _host = host;
        if (_sprite != null) host.Children.InsertAtTop(_sprite);
    }

    public void Detach()
    {
        if (_host != null && _sprite?.Parent == _host) _host.Children.Remove(_sprite);
        _host = null;
    }

    /// <summary>Fixed position and size in the host's space.</summary>
    public void SetBounds(Vector3 offset, Vector2 size)
    {
        _offset = offset;
        _size = size;
        _sizeExpr = null;
        if (_sprite == null) return;
        _sprite.StopAnimation("Size");
        _sprite.Offset = offset;
        _sprite.Size = size;
    }

    /// <summary>A size that follows an expression (e.g. the notch's own W / H), at a fixed offset.</summary>
    public void SetSize(ExpressionAnimation size, Vector3 offset)
    {
        _sizeExpr = size;
        _offset = offset;
        if (_sprite == null) return;
        _sprite.Offset = offset;
        _sprite.StartAnimation("Size", size);
    }

    /// <summary>The layer's own clip (in its own space), on top of whatever clips its host.</summary>
    public void SetClip(CompositionClip? clip)
    {
        _clip = clip;
        if (_sprite != null) _sprite.Clip = clip;
    }

    /// <summary>Clips the layer's edges in by these amounts (DIPs): e.g. a band excluded at the bottom. Follows the
    /// layer's size, also when it comes from an expression.</summary>
    public void ClipInsets(float left, float top, float right, float bottom)
    {
        var clip = _clip as InsetClip ?? _c.CreateInsetClip();
        clip.LeftInset = left;
        clip.TopInset = top;
        clip.RightInset = right;
        clip.BottomInset = bottom;
        SetClip(clip);
    }

    /// <summary>Clips to a rounded rectangle of <paramref name="size"/> at <paramref name="offset"/> (layer space).</summary>
    public void ClipRounded(Vector2 offset, Vector2 size, float radius)
    {
        var geo = _c.CreateRoundedRectangleGeometry();
        geo.Offset = offset;
        geo.Size = size;
        geo.CornerRadius = new Vector2(Math.Min(radius, Math.Min(size.X, size.Y) / 2));
        SetClip(_c.CreateGeometricClip(geo));
    }

    /// <summary>
    /// What the blur follows: <paramref name="term"/> (a <see cref="BlurExpr"/> string, 0..1) over the named references,
    /// times MB.K and <paramref name="radius"/> (DIPs at Standard), capped. Reference names must not be MB, Cap, R or Ramp.
    /// </summary>
    public void Drive(string term, double radius, params (string name, CompositionObject obj)[] refs)
    {
        _term = term;
        _radius = radius;
        _refs = refs;
        if (_sprite != null) Bind();
    }

    /// <summary>Shows the layer for <paramref name="seconds"/> (+ <see cref="BlurTuning.Slack"/>); a later Arm can only
    /// extend it. No-op when blur is off.</summary>
    public void Arm(double seconds)
    {
        if (!MotionBlur.Enabled || _failed || _host == null || _term == null) return;
        if (!EnsureBuilt()) return;
        double now = SpringModel.Now, until = now + Math.Max(0, seconds) + BlurTuning.Slack;
        if (!_sprite!.IsVisible)
        {
            _sprite.IsVisible = true;
            _shownAt = now;
            _until = until;
            MotionBlur.Log($"show {Name} ({seconds * 1000:0} ms)");
        }
        else _until = Math.Max(_until, until);
        Schedule();
    }

    /// <summary>Shows the layer whenever <paramref name="spring"/> starts moving, until it settles (+ <paramref name="extra"/> s).
    /// <paramref name="when"/>: only while this holds (e.g. the pager only while the notch is open).</summary>
    public void Follow(CompSpring spring, double extra = 0, Func<bool>? when = null)
    {
        spring.Changed += () =>
        {
            if (when != null && !when()) return;
            double d = spring.Model.RemainingDuration;
            if (d > 0.001) Arm(d + extra);
        };
    }

    /// <summary>
    /// Leaves <paramref name="hole"/> (layer space) unblurred: the clip is a huge rectangle minus the hole, so only the
    /// layer's own bounds limit the rest. <paramref name="offset"/> (a Vector2 expression) moves the hole, e.g. with a
    /// page that slides under the layer. Replaces any other clip; <see cref="SetClip"/>(null) removes it.
    /// </summary>
    public void ClipHole(Windows.Foundation.Rect hole, ExpressionAnimation? offset)
    {
        const float big = 100_000f;
        using var b = new CanvasPathBuilder(CanvasDevice.GetSharedDevice());
        b.SetFilledRegionDetermination(CanvasFilledRegionDetermination.Alternate);
        void Rect(float l, float t, float r, float btm)
        {
            b.BeginFigure(new Vector2(l, t));
            b.AddLine(new Vector2(r, t));
            b.AddLine(new Vector2(r, btm));
            b.AddLine(new Vector2(l, btm));
            b.EndFigure(CanvasFigureLoop.Closed);
        }
        Rect(-big, -big, big, big);
        Rect((float)hole.Left, (float)hole.Top, (float)hole.Right, (float)hole.Bottom);
        var geo = _c.CreatePathGeometry(new CompositionPath(CanvasGeometry.CreatePath(b)));
        var clip = _c.CreateGeometricClip(geo);
        if (offset != null) clip.StartAnimation("Offset", offset);
        SetClip(clip);
    }

    public void Hide()
    {
        _timer?.Stop();
        if (_sprite == null || !_sprite.IsVisible) return;
        _sprite.IsVisible = false;
        MotionBlur.Log($"hide {Name} after {(SpringModel.Now - _shownAt) * 1000:0} ms");
        Hidden?.Invoke();
    }

    private void Schedule()
    {
        if (_timer == null)
        {
            _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                if (SpringModel.Now + 0.002 < _until) Schedule();
                else Hide();
            };
        }
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(Math.Max(0.001, _until - SpringModel.Now));
        _timer.Start();
    }

    private bool EnsureBuilt()
    {
        if (_sprite != null) return true;
        try
        {
            _brush = MotionBlur.Factory(_c, _hard).CreateBrush();
            _brush.SetSourceParameter("backdrop", _c.CreateBackdropBrush());
            _brush.Properties.InsertScalar("Blur.BlurAmount", 0f);
            var sprite = _c.CreateSpriteVisual();
            sprite.Brush = _brush;
            sprite.IsVisible = false;
            sprite.Opacity = 0;
            sprite.Offset = _offset;
            if (_sizeExpr != null) sprite.StartAnimation("Size", _sizeExpr); else sprite.Size = _size;
            sprite.Clip = _clip;
            if (MotionBlur.Debug)
            {
                var tint = _c.CreateSpriteVisual();
                tint.RelativeSizeAdjustment = Vector2.One;
                tint.Brush = _c.CreateColorBrush(Color.FromArgb(BlurTuning.DebugTintAlpha, 0xFF, 0x30, 0x30));
                sprite.Children.InsertAtTop(tint);
            }
            _sprite = sprite;
            _host?.Children.InsertAtTop(sprite);
            if (_term != null) Bind();
            return true;
        }
        catch (Exception ex)
        {
            _failed = true;
            _sprite = null;
            App.LogError(new InvalidOperationException($"Motion blur layer '{Name}' unavailable", ex));
            return false;
        }
    }

    private void Bind()
    {
        if (_sprite == null || _brush == null || _term == null) return;
        string amount = $"Min(Cap, MB.K * R * ({_term}))";
        var a = Expression(amount);
        _brush.Properties.StartAnimation("Blur.BlurAmount", a);
        var o = Expression($"Clamp({amount} / Ramp, 0, 1)");
        o.SetScalarParameter("Ramp", (float)BlurTuning.Ramp);
        _sprite.StartAnimation("Opacity", o);
    }

    private ExpressionAnimation Expression(string text)
    {
        var e = _c.CreateExpressionAnimation(text);
        e.SetReferenceParameter("MB", MotionBlur.Props(_c));
        e.SetScalarParameter("Cap", (float)BlurTuning.Cap);
        e.SetScalarParameter("R", (float)_radius);
        foreach (var (name, obj) in _refs) e.SetReferenceParameter(name, obj);
        return e;
    }
}

/// <summary>
/// A few pre-built item layers (<see cref="BlurTuning.PoolSize"/>) lent to single moving items: a new tile, a leaving
/// row, the dropped screenshot, a chat bubble. The layer rides on the item (its child visual), so it moves, scales and
/// fades with it; when every layer is busy the item simply stays sharp.
/// </summary>
public sealed class BlurPool
{
    private sealed class Item
    {
        public required BlurLayer Layer;
        public UIElement? Element;
        public ContainerVisual? OwnHost;
    }

    private readonly Compositor _c;
    private readonly List<Item> _items = new();

    public BlurPool(Compositor c)
    {
        _c = c;
        for (int i = 0; i < BlurTuning.PoolSize; i++)
        {
            var item = new Item { Layer = new BlurLayer(c, $"item{i}", hard: false) };
            item.Layer.Hidden += () => Release(item);
            _items.Add(item);
        }
    }

    /// <summary>
    /// Lends a layer to <paramref name="element"/> for <paramref name="seconds"/>. <paramref name="term"/> may read the
    /// element's own visual as "e" (e.g. <c>BlurExpr.Appear("e.Opacity")</c>). Returns null (the item stays sharp) when
    /// blur is off, the element isn't laid out, it already has a child visual we can't add to, or every layer is busy.
    /// </summary>
    public BlurLayer? Rent(FrameworkElement element, string term, double radius, double seconds, double cornerRadius = 0,
                           params (string name, CompositionObject obj)[] refs)
    {
        if (!MotionBlur.Enabled || element.ActualWidth <= 0 || element.ActualHeight <= 0) return null;
        var item = _items.FirstOrDefault(i => i.Element == element) ?? _items.FirstOrDefault(i => i.Element == null);
        if (item == null) { MotionBlur.Log("pool full: item stays sharp"); return null; }
        if (item.Element == null)
        {
            var existing = ElementCompositionPreview.GetElementChildVisual(element);
            ContainerVisual? host = existing as ContainerVisual;
            if (existing == null)
            {
                host = _c.CreateContainerVisual();
                ElementCompositionPreview.SetElementChildVisual(element, host);
                item.OwnHost = host;
            }
            if (host == null) return null; // a child visual we can't draw over: leave it alone
            item.Element = element;
            item.Layer.Attach(host);
        }
        float pad = (float)BlurTuning.ItemPad;
        var size = new Vector2((float)element.ActualWidth + 2 * pad, (float)element.ActualHeight + 2 * pad);
        item.Layer.SetBounds(new Vector3(-pad, -pad, 0), size);
        item.Layer.ClipRounded(Vector2.Zero, size, (float)cornerRadius + pad);
        var all = new (string, CompositionObject)[refs.Length + 1];
        all[0] = ("e", ElementCompositionPreview.GetElementVisual(element));
        refs.CopyTo(all, 1);
        item.Layer.Drive(term, radius, all);
        item.Layer.Arm(seconds);
        if (!item.Layer.IsShown) { Release(item); return null; }
        return item.Layer;
    }

    private void Release(Item item)
    {
        item.Layer.Detach();
        if (item.Element != null && item.OwnHost != null && item.OwnHost.Children.Count == 0
            && ElementCompositionPreview.GetElementChildVisual(item.Element) == item.OwnHost)
            ElementCompositionPreview.SetElementChildVisual(item.Element, null);
        item.Element = null;
        item.OwnHost = null;
    }
}
