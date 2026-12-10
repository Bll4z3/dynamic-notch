using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using Microsoft.UI.Composition;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using T = DynamicNotch.Views.NavigatorTuning;

namespace DynamicNotch.Views;

/// <summary>
/// The open notch's page navigator. At rest it's a small capsule of dots (the current page's dot is a wider, bright
/// pill); hovering it opens it into a near-black bar of page icons, the dots gliding out into the icons, and it folds
/// back into dots a moment after the pointer leaves. Pages and icons come from the <see cref="PageRegistry"/> (order
/// and on/off from Settings ▸ Layout).
///
/// Everything moves on the compositor thread. The selection pill is a <see cref="CompositionRoundedRectangleGeometry"/>
/// in a <see cref="ShapeVisual"/> behind the icons (never a scaled XAML border, so its ends stay perfect semicircles;
/// its corner radius is always half its current height). Its left and right edges are two values ("L", "R", in page
/// slots) on a property set, each on its own spring: the edge on the side it moves towards leads on a stiff spring, the
/// other trails on a looser one, so the pill stretches towards the target, squashes a little, and the back catches up
/// with a wobble. The springs are <see cref="CompSpring"/>s (the app's compositor springs), which retarget from the
/// current position AND velocity, so clicks, keys and scrolls can interrupt at any moment and it keeps flowing. One more
/// spring, "Open", morphs the whole thing between dots and bar; every position is an expression over these few values.
///
/// Also: a faint hover pill that follows the pointer (the page-name label above it is off), an icon pop on selection, press feedback (the
/// button squashes and bounces back, a soft light blooms under the finger, the pill under it gives a little), wheel /
/// touchpad paging, "something new" badges (<see cref="PageBadges"/>) and keyboard focus rings. Performance mode or
/// reduced motion: short critically damped springs and plain fades (<see cref="NavigatorTuning.Reduced"/>).
/// Tuning: <see cref="NavigatorTuning"/>.
/// </summary>
public sealed class PageNavigator : Grid
{
    private sealed class Slot
    {
        public required PageId Page;
        public required string Name;
        public required NavButton Button;
        public required FrameworkElement Icon;
        public required Ellipse Badge, Bloom;
        public bool BadgeShown;
    }

    private readonly Compositor _c;
    /// <summary>
    /// Springs: L, R (pill edges, in slots), Open (0 dots .. 1 bar), HX, TX (hover pill / label, in slots), PS, PH (press on the
    /// selection / hover pill). Measured: Cx, Cy (bar centre), M (middle slot), Pitch (slot spacing when open), RestW, RestH,
    /// FullW, FullH (the open bar), ClosedW, TipW, TipH, Squash (1 / 0). The rest are derived by expressions.
    /// </summary>
    private readonly CompositionPropertySet _p;
    private readonly CompSpring _left, _right, _open, _hx, _tx, _pressSel, _pressHover;
    private readonly ContainerVisual _layers, _hoverGroup;
    private readonly ShapeVisual _barVisual, _dotsVisual, _hoverVisual, _selVisual, _activeDotVisual;
    private readonly CompositionColorBrush _selFill, _activeDotFill;
    private readonly Border _shapeHost = new() { IsHitTestVisible = false };
    private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = T.ButtonGap, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Canvas _tipLayer = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Width = 0, Height = 0 };
    private readonly Border _tip = new();
    private readonly TextBlock _tipText = new();
    private readonly List<Slot> _slots = new();
    private readonly HashSet<PageId> _badges = new();

    private int _selected = -1;     // index into _slots
    private int _hovered = -1;      // the icon under the pointer (-1: none)
    private bool _measured;         // the measured values are valid
    private bool _isOpen, _forceOpen, _pointerInside, _keyboardInside;
    private bool _hoverShown, _tipShown;
    private long _hoverHiddenAt = long.MinValue / 2, _tipHiddenAt = long.MinValue / 2;
    private bool _accentTint;

    // Wheel / touchpad
    private int _wheelAccum;
    private long _lastWheelTick = long.MinValue / 2, _lastSwitchTick = long.MinValue / 2;
    private bool _waitGestureEnd;

    /// <param name="notch">The notch's property set (its compositor is used; the navigator keeps its own state).</param>
    public PageNavigator(CompositionPropertySet notch)
    {
        _c = notch.Compositor;
        Height = T.ButtonHeight;
        Padding = new Thickness(T.HitPadding, 0, T.HitPadding, 0);
        Background = Theme.TransparentBrush; // the whole box is the hover target, and takes the wheel between icons

        _p = _c.CreatePropertySet();
        foreach (var k in new[] { "Cx", "M", "FullW", "ClosedW", "TipW", "TipH" }) _p.InsertScalar(k, 0);
        _p.InsertScalar("Cy", (float)T.ButtonHeight / 2);
        _p.InsertScalar("Pitch", (float)(T.ButtonWidth + T.ButtonGap));
        _p.InsertScalar("RestW", (float)(T.ButtonWidth - 2 * T.PillInset));
        _p.InsertScalar("RestH", (float)(T.ButtonHeight - 2 * T.PillInset));
        _p.InsertScalar("FullH", (float)T.ButtonHeight);
        _p.InsertScalar("Squash", 1);
        _left = new CompSpring(_p, "L", T.LeadEdge, 0);
        _right = new CompSpring(_p, "R", T.LeadEdge, 0);
        _open = new CompSpring(_p, "Open", T.Open, 0);
        _hx = new CompSpring(_p, "HX", T.HoverSlide, 0);
        _tx = new CompSpring(_p, "TX", T.HoverSlide, 0);
        _pressSel = new CompSpring(_p, "PS", T.PillPress, 0);
        _pressHover = new CompSpring(_p, "PH", T.PillPress, 0);

        // ---- Derived values (chained expressions on the same set; one long inline expression is more than the compositor takes) ----
        string F(double v) => Anim.F(v);
        foreach (var k in new[] { "O", "K", "EO", "HW", "HH", "PL", "PR", "W", "H", "BW", "BH" }) _p.InsertScalar(k, 0);
        Chain("O", "Clamp(P.Open, 0, 1)");
        Chain("K", $"{F(T.DotPitch)} + (P.Pitch - {F(T.DotPitch)}) * P.O");                       // slot spacing: dots → icons
        // Closed, the pill's slot is wider than a dot's by this much; the dots either side of it stand that much further
        // apart (half each way), so every gap stays exactly DotGap. Open, every slot is a button: no extra.
        Chain("EO", $"{F(T.ActiveDotWidth - T.DotSize)} * (1 - P.O)");
        Chain("HW", $"{F(T.ActiveDotWidth / 2)} + (P.RestW / 2 - {F(T.ActiveDotWidth / 2)}) * P.O"); // pill half-width at rest
        Chain("HH", $"{F(T.DotSize)} + (P.RestH - {F(T.DotSize)}) * P.O");                         // pill height at rest
        Chain("PL", "P.Cx + (P.L - P.M) * P.K - P.HW");
        Chain("PR", "P.Cx + (P.R - P.M) * P.K + P.HW");
        Chain("W", $"Max(P.PR - P.PL, P.HH) * (1 - {F(T.PillPressShrink)} * P.PS)");             // never narrower than a circle
        // Squash while stretched (kept vertically centred), scaled with the size so the dot form squashes in proportion.
        Chain("H", $"(P.HH - Clamp((P.PR - P.PL - 2 * P.HW) / {F(T.SquashDivisor)}, 0, {F(T.SquashMax)}) * P.Squash * P.HH / P.RestH) * (1 - {F(T.PillPressShrink)} * P.PS)");
        Chain("BW", "P.ClosedW + (P.FullW - P.ClosedW) * P.Open");                                 // the bar overshoots a touch as it opens
        Chain("BH", $"{F(T.ClosedBarHeight)} + (P.FullH - {F(T.ClosedBarHeight)}) * P.Open");

        // ---- Bar ----
        var barGeo = _c.CreateRoundedRectangleGeometry();
        string t = F(T.BarBorderThickness);
        BindGeo(barGeo, "Offset", $"Vector2(P.Cx - (P.BW - {t}) / 2, P.Cy - (P.BH - {t}) / 2)");
        BindGeo(barGeo, "Size", $"Vector2(P.BW - {t}, P.BH - {t})");
        BindGeo(barGeo, "CornerRadius", $"Vector2((P.BH - {t}) / 2, (P.BH - {t}) / 2)");
        var bar = _c.CreateSpriteShape(barGeo);
        bar.FillBrush = _c.CreateColorBrush(T.BarColor);
        bar.StrokeBrush = _c.CreateColorBrush(T.BarBorderColor);
        bar.StrokeThickness = (float)T.BarBorderThickness;
        _barVisual = _c.CreateShapeVisual();
        _barVisual.Shapes.Add(bar);

        // ---- Dots (rebuilt per page set), fading out as they glide into the icons ----
        _dotsVisual = _c.CreateShapeVisual();
        _dotsVisual.StartAnimation("Opacity", Anim.Expr(_c, "1 - Clamp(P.Open * 2, 0, 1)", ("P", _p)));

        // ---- Hover pill (fainter, follows the pointer; only in the open bar) ----
        var hoverGeo = _c.CreateRoundedRectangleGeometry();
        string hw = $"(P.RestW * (1 - {F(T.PillPressShrink)} * P.PH))", hh = $"(P.RestH * (1 - {F(T.PillPressShrink)} * P.PH))";
        BindGeo(hoverGeo, "Offset", $"Vector2(P.Cx + (P.HX - P.M) * P.K - {hw} / 2, P.Cy - {hh} / 2)");
        BindGeo(hoverGeo, "Size", $"Vector2({hw}, {hh})");
        BindGeo(hoverGeo, "CornerRadius", $"Vector2({hh} / 2, {hh} / 2)");
        var hover = _c.CreateSpriteShape(hoverGeo);
        var hoverFill = _c.CreateColorBrush(T.HoverPillColor);
        var hoverColor = Anim.Expr(_c, "ColorLerp(A, B, Clamp(P.PH, 0, 1))", ("P", _p)); // brighter while pressed
        hoverColor.SetColorParameter("A", T.HoverPillColor);
        hoverColor.SetColorParameter("B", T.HoverPillPressedColor);
        hoverFill.StartAnimation("Color", hoverColor);
        hover.FillBrush = hoverFill;
        _hoverVisual = _c.CreateShapeVisual();
        _hoverVisual.Shapes.Add(hover);
        _hoverVisual.Opacity = 0;
        _hoverGroup = _c.CreateContainerVisual();
        _hoverGroup.Children.InsertAtTop(_hoverVisual);
        _hoverGroup.StartAnimation("Opacity", Anim.Expr(_c, "Clamp(P.Open * 2 - 1, 0, 1)", ("P", _p)));

        // ---- Selection pill: the jelly (two layers on the same shape: the soft bar pill, and the bright dot it is when closed) ----
        _selFill = _c.CreateColorBrush(T.PillColor);
        var lit = _c.CreateLinearGradientBrush(); // top-lit hairline
        lit.StartPoint = new Vector2(0, 0);
        lit.EndPoint = new Vector2(0, 1);
        lit.ColorStops.Add(_c.CreateColorGradientStop(0, T.PillBorderColor));
        lit.ColorStops.Add(_c.CreateColorGradientStop(T.PillBorderFadeAt, Color.FromArgb(0, 0xFF, 0xFF, 0xFF)));
        _selVisual = PillLayer(_selFill, lit);
        _activeDotFill = _c.CreateColorBrush(T.ActiveDotColor);
        _activeDotVisual = PillLayer(_activeDotFill, null);
        _activeDotVisual.StartAnimation("Opacity", Anim.Expr(_c, "1 - Clamp(P.Open * 1.6, 0, 1)", ("P", _p)));

        _layers = _c.CreateContainerVisual();
        foreach (var layer in new Visual[] { _barVisual, _dotsVisual, _hoverGroup, _selVisual, _activeDotVisual }) _layers.Children.InsertAtTop(layer);
        _layers.Opacity = 0; // until measured
        ElementCompositionPreview.SetElementChildVisual(_shapeHost, _layers);
        _shapeHost.SizeChanged += (_, e) => ResizeLayers(e.NewSize);

        // ---- Tooltip (above the icons: below them would be outside the notch's clip) ----
        _tipText.FontSize = T.TooltipFontSize;
        _tipText.Foreground = Theme.PrimaryText;
        _tipText.FontFamily = Theme.FontSemiBold;
        _tip.Child = _tipText;
        _tip.Background = new SolidColorBrush(T.TooltipColor);
        _tip.BorderBrush = new SolidColorBrush(T.TooltipBorderColor);
        _tip.BorderThickness = new Thickness(0.5);
        _tip.CornerRadius = new CornerRadius(T.TooltipRadius);
        _tip.Padding = new Thickness(T.TooltipPadX, T.TooltipPadY, T.TooltipPadX, T.TooltipPadY);
        _tipLayer.Children.Add(_tip);
        var tipVisual = Anim.VisualOf(_tip, translation: true);
        tipVisual.Opacity = 0;
        tipVisual.StartAnimation("Translation", Anim.Expr(_c,
            $"Vector3(P.Cx + (P.TX - P.M) * P.K - P.TipW / 2, P.Cy - P.FullH / 2 - P.TipH - {F(T.TooltipGap)}, 0)", ("P", _p)));
        _tip.SizeChanged += (_, e) =>
        {
            _p.InsertScalar("TipW", (float)e.NewSize.Width);
            _p.InsertScalar("TipH", (float)e.NewSize.Height);
            tipVisual.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height, 0); // grows from its bottom centre
        };

        // The shapes span the whole box (padding included), the icons sit in the middle.
        _shapeHost.Margin = new Thickness(-T.HitPadding, 0, -T.HitPadding, 0);
        _tipLayer.Margin = new Thickness(-T.HitPadding, 0, 0, 0);
        _row.IsHitTestVisible = false; // closed: the icons can't be clicked until the bar opens
        Children.Add(_shapeHost);
        Children.Add(_row);
        Children.Add(_tipLayer);

        // ---- Relayout triggers (placed without animating) ----
        SizeChanged += (_, _) => Place();
        _row.SizeChanged += (_, _) => Place();
        Loaded += (_, _) => { if (XamlRoot != null) XamlRoot.Changed += OnXamlRootChanged; Place(); };
        Unloaded += (_, _) => { if (XamlRoot != null) XamlRoot.Changed -= OnXamlRootChanged; };

        // ---- Pointer: open on hover, close a moment after leaving ----
        PointerEntered += (_, _) => { _pointerInside = true; SetOpen(true); };
        // PointerExited bubbles up from each icon: only leaving the box itself counts (crossing the gap between two icons
        // keeps the hover pill and the label up, so they slide instead of blinking).
        PointerExited += (_, e) =>
        {
            if (IsInside(e.GetCurrentPoint(this).Position)) return;
            _pointerInside = false;
            Unhover();
            if (!_keyboardInside) SetOpen(false, e.Pointer.PointerDeviceType == PointerDeviceType.Touch ? T.TouchCloseDelayMs : T.CloseDelayMs);
        };
        PointerCanceled += (_, e) =>
        {
            _pointerInside = false;
            Unhover();
            if (!_keyboardInside) SetOpen(false, e.Pointer.PointerDeviceType == PointerDeviceType.Touch ? T.TouchCloseDelayMs : T.CloseDelayMs);
        };
        PointerWheelChanged += OnWheel;

        PageBadges.Changed += (page, on) => SetBadge(page, on);
        Theme.AccentChanged += () => { if (_accentTint) ApplyTint(); };
    }

    /// <summary>Raised with the enabled-page index when the user asks for a page (click, tap, wheel, Enter on a focused icon).</summary>
    public event Action<int>? PageClicked;

    /// <summary>Rebuild for the enabled pages (in order). Hidden when there's only one.</summary>
    public void SetPages(IReadOnlyList<PageDefinition> pages)
    {
        var selectedPage = _selected >= 0 && _selected < _slots.Count ? _slots[_selected].Page : (PageId?)null;
        _row.Children.Clear();
        _slots.Clear();
        _hovered = -1;
        HideHover(animate: false);
        HideTip(animate: false);
        _measured = false;
        Visibility = pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        int n = pages.Count;
        _p.InsertScalar("M", (float)((n - 1) / 2.0));
        _p.InsertScalar("ClosedW", (float)(Math.Max(0, n - 1) * T.DotPitch + T.ActiveDotWidth + 2 * T.ClosedBarPadding));
        BuildDots(n);
        for (int i = 0; i < n; i++)
        {
            var def = pages[i];
            int index = i;
            var slot = BuildSlot(def, i);
            slot.Button.Click += (_, _) => PageClicked?.Invoke(index);
            slot.Button.PointerEntered += (_, _) => Hover(index);
            _row.Children.Add(slot.Button);
            _slots.Add(slot);
        }
        // Keep the same page selected (its index may have moved); ExpandedFrame re-selects right after anyway.
        _selected = selectedPage is { } sp ? _slots.FindIndex(s => s.Page == sp) : -1;
        for (int i = 0; i < _slots.Count; i++) SetIconOpacity(i, animate: false);
        foreach (var s in _slots) ShowBadge(s, _badges.Contains(s.Page) && !IsSelected(s), animate: false);
        // A reorder can keep the row's size (no SizeChanged): measure once the new layout is done.
        PlaceAfterLayout();
    }

    /// <summary>
    /// Selects the page at <paramref name="index"/>. Animated: the pill jelly-stretches over (as a dot when the bar is
    /// closed) and the icon pops; otherwise it's placed straight away (layout changes, the first show).
    /// </summary>
    public void SetSelected(int index, bool animate)
    {
        if (index < 0 || index >= _slots.Count) { _selected = -1; return; }
        int from = _selected;
        _selected = index;
        for (int i = 0; i < _slots.Count; i++) SetIconOpacity(i, animate);
        foreach (var s in _slots) ShowBadge(s, _badges.Contains(s.Page) && !IsSelected(s), animate);
        if (_hovered == index) HideHover(animate);
        else if (_hovered >= 0) ShowHover(_hovered);
        if (!_measured) return; // placed (without animating) once measured
        if (!animate || from < 0 || from == index) { PlacePill(); return; }
        MovePill(from, index);
        if (_isOpen) Pop(_slots[index]);
    }

    /// <summary>Tints the selection pill with the accent (Settings ▸ Customisation ▸ Colour) instead of white.</summary>
    public void SetAccentTint(bool on)
    {
        _accentTint = on;
        ApplyTint();
    }

    /// <summary>Re-measures and re-places everything without animating (notch scale, monitor or DPI changes).</summary>
    public void Relayout() => PlaceAfterLayout();

    /// <summary>The "something new" dot on a page's icon (mirrors <see cref="PageBadges"/>).</summary>
    public void SetBadge(PageId page, bool on)
    {
        if (on ? !_badges.Add(page) : !_badges.Remove(page)) return;
        foreach (var s in _slots)
            if (s.Page == page) ShowBadge(s, on && !IsSelected(s), animate: true);
    }

    /// <summary>Shows or clears the "something new" dot on <paramref name="page"/>'s icon, in every navigator.</summary>
    public static void SetPageBadge(PageId page, bool on) => PageBadges.SetPageBadge(page, on);

    /// <summary>Dev (`--nav-icons`): keep the bar open without a hover.</summary>
    public void ShowIcons()
    {
        _forceOpen = true;
        SetOpen(true);
    }

    // ============================================================================================================
    // Opening and closing
    // ============================================================================================================
    private void SetOpen(bool open, double delayMs = 0)
    {
        if (_forceOpen) open = true;
        bool changed = open != _isOpen;
        _isOpen = open;
        _row.IsHitTestVisible = open;
        if (!changed && open) return;
        var preset = T.Reduced ? T.ReducedSpring : open ? T.Open : T.Close;
        _open.SetTarget(open ? 1 : 0, preset, open ? 0 : delayMs / 1000);
    }

    // ============================================================================================================
    // Building
    // ============================================================================================================
    private ShapeVisual PillLayer(CompositionBrush fill, CompositionBrush? stroke)
    {
        var geo = _c.CreateRoundedRectangleGeometry();
        BindGeo(geo, "Offset", "Vector2((P.PL + P.PR) / 2 - P.W / 2, P.Cy - P.H / 2)");
        BindGeo(geo, "Size", "Vector2(P.W, P.H)");
        BindGeo(geo, "CornerRadius", "Vector2(P.H / 2, P.H / 2)"); // ends always perfect semicircles
        var shape = _c.CreateSpriteShape(geo);
        shape.FillBrush = fill;
        if (stroke != null) { shape.StrokeBrush = stroke; shape.StrokeThickness = (float)T.PillBorderThickness; }
        var v = _c.CreateShapeVisual();
        v.Shapes.Add(shape);
        return v;
    }

    private void BuildDots(int n)
    {
        _dotsVisual.Shapes.Clear();
        var fill = _c.CreateColorBrush(T.DotColor);
        for (int i = 0; i < n; i++)
        {
            var geo = _c.CreateEllipseGeometry();
            geo.Radius = new Vector2((float)T.DotSize / 2);
            // A dot sits at its slot (pushed aside by the pill's wider slot) and glides out to its icon's spot as the bar opens.
            BindGeo(geo, "Center", $"Vector2(P.Cx + ({i} - P.M) * P.K + {SlotShift(i)}, P.Cy)");
            var dot = _c.CreateSpriteShape(geo);
            dot.FillBrush = fill;
            _dotsVisual.Shapes.Add(dot);
        }
    }

    private Slot BuildSlot(PageDefinition def, int i)
    {
        var root = new Grid { Width = T.ButtonWidth, Height = T.ButtonHeight, Background = Theme.TransparentBrush };
        var ring = new Border
        {
            CornerRadius = new CornerRadius(T.ButtonHeight / 2), BorderBrush = Theme.AccentReadableBrush,
            BorderThickness = new Thickness(T.FocusRingThickness), IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        root.Children.Add(ring);
        // Touch / press light, under the icon.
        var bloom = new Ellipse
        {
            Width = T.BloomSize, Height = T.BloomSize, Fill = Theme.PrimaryText, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        root.Children.Add(bloom);
        var bloomVisual = Anim.VisualOf(bloom);
        bloomVisual.Opacity = 0;
        bloomVisual.CenterPoint = new Vector3((float)T.BloomSize / 2, (float)T.BloomSize / 2, 0);
        // morph: grows and fades in as the bar opens (from the middle outwards); icon: its state opacity and the pop.
        var morph = new Grid
        {
            Width = T.IconSize, Height = T.IconSize, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        var icon = new Grid { Width = T.IconSize, Height = T.IconSize, IsHitTestVisible = false };
        // The Claude page shows the Claude logo; the other pages (Ask too) their line icon.
        string glyph = def.UseClaudeLogo ? Icons.Sparkle : def.Icon;
        icon.Children.Add(def.Id == PageId.Claude ? ClaudeLogo.ForPage(def, T.IconSize, Theme.PrimaryText) : new VectorIcon { Data = glyph, Size = T.IconSize, Foreground = Theme.PrimaryText });
        morph.Children.Add(icon);
        root.Children.Add(morph);
        Motions.CentreOrigin(morph);
        Motions.CentreOrigin(icon); // the pop scales and tilts around the icon's centre
        var mv = Anim.VisualOf(morph);
        string s = $"({Anim.F(T.IconClosedScale)} + {Anim.F(1 - T.IconClosedScale)} * P.O)";
        mv.StartAnimation("Scale", Anim.Expr(_c, $"Vector3({s}, {s}, 1)", ("P", _p)));
        mv.StartAnimation("Opacity", Anim.Expr(_c, $"Clamp(P.O * 1.8 - 0.5 - 0.04 * Abs({i} - P.M), 0, 1)", ("P", _p)));

        var badge = new Ellipse
        {
            Width = T.BadgeSize, Height = T.BadgeSize, Fill = Theme.AccentBrush,
            Stroke = new SolidColorBrush(T.BarColor), StrokeThickness = T.BadgeRingThickness, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            // Centred on the icon's top-right corner (pulled in by a pixel so it overlaps the glyph a little).
            Margin = new Thickness((T.ButtonWidth + T.IconSize - T.BadgeSize) / 2 - 1, (T.ButtonHeight - T.IconSize - T.BadgeSize) / 2 + 1, 0, 0),
        };
        root.Children.Add(badge);
        var bv = Anim.VisualOf(badge, translation: true);
        bv.CenterPoint = new Vector3((float)T.BadgeSize / 2, (float)T.BadgeSize / 2, 0);
        bv.Scale = new Vector3(0, 0, 1);
        bv.Opacity = 0;
        // Closed, the badge hugs its dot instead of the (hidden) icon's corner.
        bv.StartAnimation("Translation", Anim.Expr(_c, "Vector3(-(1 - P.O) * 5, (1 - P.O) * 6, 0)", ("P", _p)));

        var button = new NavButton(root, ring) { Width = T.ButtonWidth, Height = T.ButtonHeight };
        AutomationProperties.SetName(button, def.Name);
        button.KeyboardFocusChanged += focused =>
        {
            _keyboardInside = focused;
            if (focused) SetOpen(true);
            else if (!_pointerInside) SetOpen(false, T.CloseDelayMs);
        };
        // The button glides between its dot's spot (closed) and its own (open).
        var btnVisual = Anim.VisualOf(button, translation: true);
        btnVisual.StartAnimation("Translation", Anim.Expr(_c, $"Vector3(({i} - P.M) * (P.K - P.Pitch) + {SlotShift(i)}, 0, 0)", ("P", _p)));
        var slot = new Slot { Page = def.Id, Name = def.Name, Button = button, Icon = icon, Badge = badge, Bloom = bloom };
        AttachPress(slot, i);
        return slot;
    }

    /// <summary>
    /// How far slot <paramref name="i"/> stands aside for the pill's wider slot in the closed form (an expression). The
    /// pill spans slots L..R (its two edge springs). A slot left of it shifts left by half the extra width and a slot right
    /// of it shifts right by half, so the gap to the pill equals the gap between two dots; a slot the pill passes over
    /// slides across with it, linearly, so nothing ever jumps. With the pill resting on slot k:
    /// shift(i) = EO · (Clamp((i − k + 1) / 2, 0, 1) − ½), i.e. −EO/2 left of it, 0 under it, +EO/2 right of it. The
    /// content (n − 1 dots, the pill, n − 1 gaps) is then exactly ClosedW − 2 · padding wide and centred, whichever page
    /// is selected, so both end paddings are equal.
    /// </summary>
    private static string SlotShift(int i) =>
        $"P.EO * ((Clamp(({i} - P.L + 1) / 2, 0, 1) + Clamp(({i} - P.R + 1) / 2, 0, 1)) / 2 - 0.5)";

    private void Chain(string name, string expression) => _p.StartAnimation(name, Anim.Expr(_c, expression, ("P", _p)));

    private void BindGeo(CompositionGeometry geo, string property, string expression) =>
        geo.StartAnimation(property, Anim.Expr(_c, expression, ("P", _p)));

    private void ResizeLayers(Size size)
    {
        var v = new Vector2((float)size.Width, (float)size.Height);
        _layers.Size = _hoverGroup.Size = v;
        foreach (var s in new[] { _barVisual, _dotsVisual, _hoverVisual, _selVisual, _activeDotVisual }) s.Size = v;
    }

    private void ApplyTint()
    {
        var a = Theme.AccentColor;
        _selFill.Color = _accentTint ? Color.FromArgb(T.PillAccentAlpha, a.R, a.G, a.B) : T.PillColor;
        _activeDotFill.Color = _accentTint ? Theme.Palette.Readable : T.ActiveDotColor;
    }

    private bool IsSelected(Slot s) => _selected >= 0 && _selected < _slots.Count && ReferenceEquals(_slots[_selected], s);

    private bool IsInside(Point p) => p.X >= 0 && p.Y >= 0 && p.X < ActualWidth && p.Y < ActualHeight;

    // ============================================================================================================
    // Measuring and placing (no animation)
    // ============================================================================================================
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs e) => PlaceAfterLayout(); // DPI / monitor changes

    private bool _placeQueued;

    private void PlaceAfterLayout()
    {
        if (_placeQueued) return;
        _placeQueued = true;
        _row.LayoutUpdated += OnLayoutUpdatedOnce;
        _row.InvalidateArrange();
    }

    private void OnLayoutUpdatedOnce(object? sender, object e)
    {
        _row.LayoutUpdated -= OnLayoutUpdatedOnce;
        _placeQueued = false;
        Place();
    }

    /// <summary>Icon centres in this element's DIPs (TransformToVisual ignores compositor transforms, as wanted).</summary>
    private bool Measure()
    {
        if (_slots.Count == 0 || XamlRoot == null || Visibility != Visibility.Visible) return false;
        var first = _slots[0].Button;
        var last = _slots[^1].Button;
        if (first.ActualWidth <= 0 || first.ActualHeight <= 0) return false;
        Point a, b;
        try
        {
            // Layout slots only: TransformToVisual on a button would include its own Translation (the closed glide and
            // the pill's spacing shift), so go through the row and each button's layout offset instead.
            var row = _row.TransformToVisual(this);
            var fo = first.ActualOffset;
            var lo = last.ActualOffset;
            a = row.TransformPoint(new Point(fo.X + first.ActualWidth / 2, fo.Y + first.ActualHeight / 2));
            b = row.TransformPoint(new Point(lo.X + last.ActualWidth / 2, lo.Y + last.ActualHeight / 2));
        }
        catch { return false; }
        // The shapes host and the tooltip layer reach out over the padding to this element's own origin, so these
        // coordinates are theirs too.
        _p.InsertScalar("Cx", (float)((a.X + b.X) / 2));
        _p.InsertScalar("Cy", (float)a.Y);
        _p.InsertScalar("Pitch", (float)(_slots.Count > 1 ? (b.X - a.X) / (_slots.Count - 1) : T.ButtonWidth + T.ButtonGap));
        _p.InsertScalar("RestW", (float)(first.ActualWidth - 2 * T.PillInset));
        _p.InsertScalar("RestH", (float)(first.ActualHeight - 2 * T.PillInset));
        _p.InsertScalar("FullW", (float)(_row.ActualWidth));
        _p.InsertScalar("FullH", (float)first.ActualHeight);
        return true;
    }

    private void Place()
    {
        _measured = Measure();
        if (!_measured) return;
        PlacePill();
        if (_hovered >= 0 && _hovered < _slots.Count)
        {
            _hx.Snap(_hovered);
            _tx.Snap(_hovered);
        }
        _layers.Opacity = 1;
    }

    private void PlacePill()
    {
        if (!_measured || _selected < 0 || _selected >= _slots.Count) return;
        _left.Snap(_selected);
        _right.Snap(_selected);
    }

    // ============================================================================================================
    // Motion
    // ============================================================================================================
    private static double TimeScale => 1 / Math.Max(0.1, Motion.Speed * Motion.DevSlowdown);
    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(Math.Max(1, ms * TimeScale));

    private CompositionEasingFunction? _easeOut;
    private CompositionEasingFunction EaseOut => _easeOut ??= _c.CreateCubicBezierEasingFunction(new Vector2(0.1f, 0.9f), new Vector2(0.2f, 1f));

    private ScalarKeyFrameAnimation Ease(float to, double ms)
    {
        var a = _c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, to, EaseOut); // no key at 0: starts from the current (animated) value
        a.Duration = Ms(ms);
        return a;
    }

    private Vector3KeyFrameAnimation EaseV3(Vector3 to, double ms)
    {
        var a = _c.CreateVector3KeyFrameAnimation();
        a.InsertKeyFrame(1, to, EaseOut);
        a.Duration = Ms(ms);
        return a;
    }

    /// <summary>The jelly: the leading edge on a stiff spring, the trailing edge on a looser one (both from their current
    /// position and velocity, so a new click mid-flight just bends the motion).</summary>
    private void MovePill(int from, int to)
    {
        if (T.Reduced)
        {
            _p.InsertScalar("Squash", 0);
            _left.SetTarget(to, T.ReducedSpring);
            _right.SetTarget(to, T.ReducedSpring);
            return;
        }
        _p.InsertScalar("Squash", 1);
        bool movingRight = to > from;
        _left.SetTarget(to, movingRight ? T.TrailEdge : T.LeadEdge);
        _right.SetTarget(to, movingRight ? T.LeadEdge : T.TrailEdge);
    }

    /// <summary>The selected icon pops: dips, overshoots and settles, with a small tilt (none in reduced motion).</summary>
    private void Pop(Slot s)
    {
        if (T.Reduced) return;
        var v = Anim.VisualOf(s.Icon);
        var scale = _c.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(T.PopDipAt, new Vector3(T.PopDipScale, T.PopDipScale, 1), EaseOut);
        scale.InsertKeyFrame(T.PopPeakAt, new Vector3(T.PopPeakScale, T.PopPeakScale, 1), EaseOut);
        scale.InsertKeyFrame(1, Vector3.One, EaseOut);
        scale.Duration = Ms(T.PopMs);
        var tilt = _c.CreateScalarKeyFrameAnimation();
        tilt.InsertKeyFrame(T.PopDipAt, T.PopDipAngle, EaseOut);
        tilt.InsertKeyFrame(T.PopPeakAt, T.PopPeakAngle, EaseOut);
        tilt.InsertKeyFrame(1, 0, EaseOut);
        tilt.Duration = Ms(T.PopMs);
        v.StartAnimation("Scale", scale);
        v.StartAnimation("RotationAngleInDegrees", tilt);
    }

    private void SetIconOpacity(int i, bool animate)
    {
        float o = i == _selected ? T.IconActiveOpacity : i == _hovered ? T.IconHoverOpacity : T.IconInactiveOpacity;
        var v = Anim.VisualOf(_slots[i].Icon);
        if (!animate) { v.StopAnimation("Opacity"); v.Opacity = o; return; }
        v.StartAnimation("Opacity", Ease(o, T.Reduced ? T.ReducedMs : T.IconFadeMs));
    }

    private void ShowBadge(Slot s, bool on, bool animate)
    {
        var v = Anim.VisualOf(s.Badge);
        if (animate && s.BadgeShown == on) return; // nothing changed: leave a running pop alone
        s.BadgeShown = on;
        if (!animate)
        {
            v.StopAnimation("Scale");
            v.StopAnimation("Opacity");
            v.Scale = on ? Vector3.One : new Vector3(0, 0, 1);
            v.Opacity = on ? 1 : 0;
            return;
        }
        if (on)
        {
            v.StartAnimation("Opacity", Ease(1, T.Reduced ? T.ReducedMs : 80));
            if (T.Reduced) { v.StartAnimation("Scale", EaseV3(Vector3.One, T.ReducedMs)); return; }
            var spring = _c.CreateSpringVector3Animation();
            spring.FinalValue = Vector3.One;
            spring.DampingRatio = T.BadgeDamping;
            spring.Period = Ms(T.BadgePeriodMs);
            v.StartAnimation("Scale", spring);
        }
        else
        {
            v.StartAnimation("Opacity", Ease(0, T.BadgeOutMs));
            v.StartAnimation("Scale", EaseV3(new Vector3(0.4f, 0.4f, 1), T.BadgeOutMs));
        }
    }

    /// <summary>
    /// Press / touch feedback: the button squashes quickly and a soft light blooms under the finger while held; the pill
    /// under it (the selection, or the hover pill) gives a little and brightens. On release the button bounces back,
    /// the light spreads out and fades, and the pill springs back with a wobble.
    /// </summary>
    private void AttachPress(Slot slot, int index)
    {
        var b = slot.Button;
        Motions.CentreOrigin(b);
        var v = Anim.VisualOf(b);
        var bloom = Anim.VisualOf(slot.Bloom);
        bool held = false;
        void Down(object s, PointerRoutedEventArgs e)
        {
            held = true;
            bool reduced = T.Reduced;
            v.StartAnimation("Scale", EaseV3(new Vector3(T.PressScale, T.PressScale, 1), reduced ? T.ReducedMs : T.PressMs));
            if (!reduced)
            {
                var grow = _c.CreateVector3KeyFrameAnimation();
                grow.InsertKeyFrame(0, new Vector3(T.BloomStartScale, T.BloomStartScale, 1));
                grow.InsertKeyFrame(1, new Vector3(T.BloomHeldScale, T.BloomHeldScale, 1), EaseOut);
                grow.Duration = Ms(T.BloomInMs);
                bloom.StartAnimation("Scale", grow);
            }
            bloom.StartAnimation("Opacity", Ease(T.BloomPeakOpacity, reduced ? T.ReducedMs : T.BloomInMs * 0.6));
            if (index == _selected) _pressSel.SetTarget(1, reduced ? T.ReducedSpring : T.PillPress);
            else
            {
                if (_hovered != index) Hover(index); // a touch arrives without a hover first
                _pressHover.SetTarget(1, reduced ? T.ReducedSpring : T.PillPress);
            }
        }
        void Up(object s, PointerRoutedEventArgs e)
        {
            if (!held) return;
            held = false;
            bool reduced = T.Reduced;
            if (reduced) v.StartAnimation("Scale", EaseV3(Vector3.One, T.ReducedMs));
            else
            {
                var spring = _c.CreateSpringVector3Animation();
                spring.FinalValue = Vector3.One;
                spring.DampingRatio = T.ReleaseDamping;
                spring.Period = Ms(T.ReleasePeriodMs);
                v.StartAnimation("Scale", spring);
                bloom.StartAnimation("Scale", EaseV3(new Vector3(T.BloomReleaseScale, T.BloomReleaseScale, 1), T.BloomOutMs));
            }
            bloom.StartAnimation("Opacity", Ease(0, reduced ? T.ReducedMs : T.BloomOutMs));
            _pressSel.SetTarget(0, reduced ? T.ReducedSpring : T.PillRelease);
            _pressHover.SetTarget(0, reduced ? T.ReducedSpring : T.PillRelease);
        }
        // The button handles pointer presses itself (for Click), so listen to handled events too.
        b.AddHandler(PointerPressedEvent, new PointerEventHandler(Down), handledEventsToo: true);
        b.AddHandler(PointerReleasedEvent, new PointerEventHandler(Up), handledEventsToo: true);
        b.AddHandler(PointerCanceledEvent, new PointerEventHandler(Up), handledEventsToo: true);
        b.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(Up), handledEventsToo: true);
    }

    // ============================================================================================================
    // Hover pill and tooltip
    // ============================================================================================================
    private void Hover(int i)
    {
        if (i < 0 || i >= _slots.Count || !_isOpen) return;
        int was = _hovered;
        _hovered = i;
        if (was >= 0 && was < _slots.Count && was != i) SetIconOpacity(was, animate: true);
        if (was != i) SetIconOpacity(i, animate: true);
        if (!_measured) return;
        if (i == _selected) HideHover(animate: true); else ShowHover(i);
        // No name label above the bar (removed at the user's request); the icons keep their accessible names.
    }

    private void Unhover()
    {
        if (_hovered < 0) return;
        int was = _hovered;
        _hovered = -1;
        if (was < _slots.Count) SetIconOpacity(was, animate: true);
        HideHover(animate: true);
        HideTip(animate: true);
    }

    private SpringPreset Slide => T.Reduced ? T.ReducedSpring : T.HoverSlide;

    private void ShowHover(int i)
    {
        if (!_measured) return;
        bool fresh = !_hoverShown && Environment.TickCount64 - _hoverHiddenAt > T.TooltipForgetMs;
        if (fresh) _hx.Snap(i); else _hx.SetTarget(i, Slide);
        if (!_hoverShown) _hoverVisual.StartAnimation("Opacity", Ease(1, T.Reduced ? T.ReducedMs : T.HoverFadeInMs));
        _hoverShown = true;
    }

    private void HideHover(bool animate)
    {
        if (!animate) { _hoverVisual.StopAnimation("Opacity"); _hoverVisual.Opacity = 0; _hoverShown = false; return; }
        if (!_hoverShown) return;
        _hoverShown = false;
        _hoverHiddenAt = Environment.TickCount64;
        _hoverVisual.StartAnimation("Opacity", Ease(0, T.Reduced ? T.ReducedMs : T.HoverFadeOutMs));
    }

    private void ShowTip(int i)
    {
        var v = Anim.VisualOf(_tip);
        _tipText.Text = _slots[i].Name;
        bool fresh = !_tipShown && Environment.TickCount64 - _tipHiddenAt > T.TooltipForgetMs;
        if (fresh) _tx.Snap(i); else _tx.SetTarget(i, Slide);
        if (_tipShown) return;
        _tipShown = true;
        var delay = fresh ? Ms(T.TooltipAppearDelayMs) : TimeSpan.Zero;
        var fade = Ease(1, T.Reduced ? T.ReducedMs : T.HoverFadeInMs);
        fade.DelayTime = delay;
        v.StartAnimation("Opacity", fade);
        if (T.Reduced) { v.StopAnimation("Scale"); v.Scale = Vector3.One; return; }
        var grow = _c.CreateSpringVector3Animation();
        if (fresh)
        {
            grow.InitialValue = new Vector3(T.TooltipStartScale, T.TooltipStartScale, 1);
            grow.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        }
        grow.FinalValue = Vector3.One;
        grow.DampingRatio = T.TooltipScaleDamping;
        grow.Period = Ms(T.TooltipScalePeriodMs);
        grow.DelayTime = delay;
        v.StartAnimation("Scale", grow);
    }

    private void HideTip(bool animate)
    {
        var v = Anim.VisualOf(_tip);
        if (!animate) { v.StopAnimation("Opacity"); v.Opacity = 0; _tipShown = false; return; }
        if (!_tipShown) return;
        _tipShown = false;
        _tipHiddenAt = Environment.TickCount64;
        v.StartAnimation("Opacity", Ease(0, T.Reduced ? T.ReducedMs : T.HoverFadeOutMs));
    }

    // ============================================================================================================
    // Wheel / touchpad
    // ============================================================================================================
    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        int delta = props.MouseWheelDelta;
        if (delta == 0 || _slots.Count < 2) return;
        e.Handled = true;
        long now = Environment.TickCount64;
        bool gap = now - _lastWheelTick > T.WheelGestureGapMs;
        _lastWheelTick = now;
        // Horizontal: right = next page. Vertical: down (towards you) = next page.
        int dir = props.IsHorizontalMouseWheel ? Math.Sign(delta) : -Math.Sign(delta);
        bool notch = Math.Abs(delta) >= 120; // a real wheel click: each one may switch (after the cooldown)
        if (gap) { _waitGestureEnd = false; _wheelAccum = 0; }
        if (_waitGestureEnd && !notch) return; // the rest of a touchpad gesture that already switched
        if (Math.Sign(_wheelAccum) != dir) _wheelAccum = 0;
        _wheelAccum += dir * Math.Abs(delta);
        if (Math.Abs(_wheelAccum) < T.WheelThreshold || now - _lastSwitchTick < T.WheelCooldownMs) return;
        _wheelAccum = 0;
        _lastSwitchTick = now;
        _waitGestureEnd = !notch;
        int current = _selected < 0 ? 0 : _selected;
        int target = Math.Clamp(current + dir, 0, _slots.Count - 1);
        if (target != current) PageClicked?.Invoke(target);
    }

    // ============================================================================================================
    // Button
    // ============================================================================================================
    /// <summary>
    /// One page icon: a real Button (so it has the Invoke pattern, Enter / Space and a name for screen readers) with an
    /// empty template, and a rounded accent ring while it has keyboard focus. Clicks never take focus (the notch
    /// doesn't activate on clicks).
    /// </summary>
    private sealed class NavButton : Button
    {
        private static ControlTemplate? _template;

        /// <summary>True while the button has keyboard focus (the bar stays open meanwhile).</summary>
        public event Action<bool>? KeyboardFocusChanged;

        public NavButton(FrameworkElement content, Border focusRing)
        {
            _template ??= (ControlTemplate)XamlReader.Load(
                "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" TargetType=\"Button\">" +
                "<ContentPresenter Background=\"Transparent\" Content=\"{TemplateBinding Content}\" " +
                "HorizontalContentAlignment=\"Stretch\" VerticalContentAlignment=\"Stretch\" /></ControlTemplate>");
            Template = _template;
            Content = content;
            Padding = new Thickness(0);
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            IsTabStop = true;
            AllowFocusOnInteraction = false;
            UseSystemFocusVisuals = false; // our own ring follows the rounded shape
            GotFocus += (_, _) =>
            {
                bool keyboard = FocusState == FocusState.Keyboard;
                focusRing.Visibility = keyboard ? Visibility.Visible : Visibility.Collapsed;
                if (keyboard) KeyboardFocusChanged?.Invoke(true);
            };
            LostFocus += (_, _) =>
            {
                if (focusRing.Visibility == Visibility.Visible) KeyboardFocusChanged?.Invoke(false);
                focusRing.Visibility = Visibility.Collapsed;
            };
        }
    }
}

internal static class FluentExtensions
{
    public static T Also<T>(this T value, Action<T> action) { action(value); return value; }
}
