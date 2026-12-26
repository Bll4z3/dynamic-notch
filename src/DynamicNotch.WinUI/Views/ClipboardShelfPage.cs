using System.Collections.Specialized;
using System.ComponentModel;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace DynamicNotch.Views;

/// <summary>Every number of the Clipboard + Shelf page.</summary>
public static class ClipLayout
{
    /// <summary>How much taller than a normal page the notch is while the Shelf strip is open.</summary>
    private const double ExtraHeight = 56;
    /// <summary>The same for either state: closed, the page is as tall as any other. The notch's height and the page's own
    /// both come from here.</summary>
    public static double PageExtraHeight(bool shelfOpen) => shelfOpen ? ExtraHeight : 0;
    /// <summary>The centre card at full size (DIPs); side cards are <see cref="SideScale"/> of it, <see cref="Step"/> apart.</summary>
    public const double CardWidth = 250, CardHeight = 106, SideScale = 0.82, Step = 208;
    /// <summary>Side cards' opacity (1 at the centre); cards two steps out are nearly gone.</summary>
    public const double SideOpacity = 0.5;
    /// <summary>The centre card's pin / delete buttons: round, overlapping its top corners (their centres this far in).</summary>
    public const double ControlSize = 30, ControlIcon = 13, ControlInset = 2;
    /// <summary>The carousel's spring (cards sliding, the filter pill gliding). Retargeting keeps the velocity.</summary>
    public static readonly SpringPreset Spring = SpringPreset.FromResponse(0.42, 0.9);
    public const double CardFontSize = 14, CardPadX = 14, CardPadY = 12;
    public const double ChipHeight = 28, ChipPadX = 13, ChipGap = 6;
    public const double ArrowSize = 32, ArrowIcon = 14, ArrowInset = 4;
    /// <summary>The Shelf strip's height, its tiles and the drop tile.</summary>
    public const double ShelfHeight = 100, ShelfTileWidth = 160, ShelfTileHeight = 52, DropTileWidth = 104, ShelfGap = 8;
    public const double TypeBadgeSize = 36, RemoveSize = 22;
    public const double SectionGap = 8;
    /// <summary>Opening / closing the Shelf: the strip fades and slides this far (ms on Ease.Out; leaving is a little
    /// quicker, arriving waits a beat for the notch to grow and the card above to draw back), then the "Shelf" toggle takes over.</summary>
    public const double ShelfInMs = 200, ShelfOutMs = 160, ShelfInDelayMs = 80, ShelfSlide = 20;
    public const double ShelfToggleScale = 0.96;
    /// <summary>The card container's padding; room above the cards for the overlapping buttons.</summary>
    public const double CarouselPadX = 12, CarouselPadTop = 10, CarouselPadBottom = 10, ControlRoom = 18;
}

/// <summary>
/// The Clipboard + Shelf page. Top: the clipboard as a carousel (filters All / Text / Links / Images, arrows, a centre
/// card with side cards smaller and faded). Clicking the centre card copies it ("Copied" in its corner), clicking a side
/// card brings it to the centre; only the centre card has the pin and delete buttons, overlapping its top corners. Cards
/// slide on one spring (the carousel position) plus one per card (its slot), so a click mid-slide curves on smoothly.
/// Items still drag out into other apps, and a short hover still opens the large preview card.
/// Bottom: the Shelf strip, file tiles (type, name, size, remove; click opens, drag out to share or onto "Send to
/// &lt;phone&gt;") and a dashed "Drop or add files" tile that lights up while files are dragged over the notch and
/// opens a file picker when clicked. With the strip open the page is taller than a normal one; its chevron closes it
/// (<see cref="ShelfViewModel.IsOpen"/>), the page goes to the normal height, the carousel takes the room and a "Shelf"
/// toggle in its top row brings the strip back.
/// </summary>
public sealed class ClipboardShelfPage : Grid
{
    private readonly ClipboardViewModel _clip;
    private readonly ShelfViewModel _shelf;
    private readonly Grid _carouselCard = new(), _shelfCard = new();
    private readonly Grid _stage = new();
    private readonly Canvas _track = new(); // a Canvas: it honours Canvas.ZIndex (the centre card in front of its neighbours)
    private readonly RectangleGeometry _stageClip = new();
    private readonly TextBlock _clipEmpty = new(), _shelfCount = new();
    private readonly TextButton _clearAll = new();
    private readonly IconButton _prev, _next;
    private readonly Dictionary<ClipItemViewModel, ClipCard> _cards = new();
    private readonly Dictionary<ShelfItemViewModel, ShelfTile> _shelfTiles = new();
    private readonly StackPanel _shelfRow = new() { Orientation = Orientation.Horizontal, Spacing = ClipLayout.ShelfGap };
    private readonly ScrollViewer _shelfScroll;
    private readonly DropZone _drop;
    private readonly SendStrip _send;
    private readonly FilterChips _filters;
    private readonly CompositionPropertySet _c; // pos (carousel position), Step, Side
    private readonly CompSpring _pos;
    private readonly DispatcherQueueTimer _previewDelay, _previewGrace;
    private (ClipItemViewModel item, FrameworkElement tile)? _pendingPreview;
    private bool _previewOpen, _pressing;
    private ClipItemViewModel? _sel;
    private ClipFilter _filter = ClipFilter.All;
    private double _cardW = ClipLayout.CardWidth, _cardH = ClipLayout.CardHeight, _stageW, _stageH;
    private long _lastWheel;

    private enum ClipFilter { All, Text, Links, Images }

    public ClipboardShelfPage(ClipboardViewModel clipboard, ShelfViewModel shelf)
    {
        _clip = clipboard;
        _shelf = shelf;
        var comp = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _c = comp.CreatePropertySet();
        _c.InsertScalar("Step", (float)ClipLayout.Step);
        _c.InsertScalar("Side", (float)ClipLayout.SideScale);
        _pos = new CompSpring(_c, "pos", ClipLayout.Spring, 0, precision: 0.5);

        // ---- Clipboard carousel ----
        _carouselCard.VerticalAlignment = VerticalAlignment.Top;
        _carouselCard.Children.Add(_carouselBack = new StretchBack(_c));
        var inner = new Grid { Padding = new Thickness(ClipLayout.CarouselPadX, ClipLayout.CarouselPadTop, ClipLayout.CarouselPadX, ClipLayout.CarouselPadBottom) };
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(ClipLayout.ChipHeight) });
        inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _filters = new FilterChips(new[] { "All", "Text", "Links", "Images" }, comp);
        _filters.Selected += i => SetFilter((ClipFilter)i);
        inner.Children.Add(_filters);
        // Closed Shelf: the way back, at the right end of the filters' row.
        _shelfToggle = new PillButton(Icons.Upload, "Shelf", quiet: true) { Height = ClipLayout.ChipHeight, Compact = true, Tooltip = "Show shelf" };
        _shelfToggle.Click += () => _shelf.IsOpen = true;
        _shelfToggleHost = new Border { Child = _shelfToggle, HorizontalAlignment = HorizontalAlignment.Right };
        inner.Children.Add(_shelfToggleHost);

        SetRow(_stage, 1);
        _stage.VerticalAlignment = VerticalAlignment.Top; // its height is set by ArrangeShelf
        _stage.Clip = _stageClip; // sideways only: the centre card's buttons overhang upwards and are never clipped
        _clipEmpty.Style = StyleOf("CaptionText");
        _clipEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        _clipEmpty.VerticalAlignment = VerticalAlignment.Center;
        _clipEmpty.Margin = new Thickness(0, ClipLayout.ControlRoom, 0, 0);
        _stage.Children.Add(_clipEmpty);
        _stage.Children.Add(_track);
        _prev = Arrow(Icons.ChevronLeft, "Previous", HorizontalAlignment.Left, -1);
        _next = Arrow(Icons.ChevronRight, "Next", HorizontalAlignment.Right, +1);
        _stage.Children.Add(_prev);
        _stage.Children.Add(_next);
        _stage.SizeChanged += (_, e) => LayoutStage(e.NewSize);
        _stage.PointerWheelChanged += OnWheel;
        inner.Children.Add(_stage);
        _carouselCard.Children.Add(inner);
        Children.Add(_carouselCard);

        // ---- Shelf strip ----
        _shelfCard.Height = ClipLayout.ShelfHeight;
        _shelfCard.Children.Add(CardBack());
        var shelfInner = new Grid { Padding = new Thickness(ClipLayout.CarouselPadX, Theme.S2, ClipLayout.CarouselPadX, Theme.S2) };
        shelfInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Theme.CardHeaderHeight) });
        shelfInner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(new VectorIcon { Data = Icons.Upload, Size = Theme.IconSmall, Foreground = Theme.SecondaryText, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new TextBlock { Text = "Shelf", Style = StyleOf("SectionText"), Margin = Theme.GapLeftS2, VerticalAlignment = VerticalAlignment.Center });
        _shelfCount.Style = StyleOf("CaptionText");
        _shelfCount.Margin = Theme.GapLeftS2;
        _shelfCount.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_shelfCount);
        shelfInner.Children.Add(header);
        _clearAll.SetContent(null, "Clear all");
        _clearAll.Command = _shelf.ClearAllCommand;
        _clearAll.VerticalAlignment = VerticalAlignment.Center;
        var hide = new IconButton(Theme.CardHeaderHeight, 12) { Icon = Icons.ChevronDown, Tooltip = "Hide shelf", Foreground = Theme.SecondaryText, VerticalAlignment = VerticalAlignment.Center };
        hide.Click += () => _shelf.IsOpen = false;
        var headerEnd = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Theme.S1, HorizontalAlignment = HorizontalAlignment.Right };
        headerEnd.Children.Add(_clearAll);
        headerEnd.Children.Add(hide);
        shelfInner.Children.Add(headerEnd);

        _drop = new DropZone();
        _drop.Click += () => AddFilesRequested?.Invoke();
        _shelfRow.Children.Add(_drop);
        _shelfScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
            Content = _shelfRow,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        // The wheel scrolls the strip sideways when it holds more than fits.
        _shelfScroll.PointerWheelChanged += (_, e) =>
        {
            int d = e.GetCurrentPoint(_shelfScroll).Properties.MouseWheelDelta;
            if (_shelfScroll.ScrollableWidth <= 0 || d == 0) return;
            _shelfScroll.ChangeView(_shelfScroll.HorizontalOffset - d, null, null);
            e.Handled = true;
        };
        _shelfScroll.SizeChanged += (_, _) => SizeDropTile();
        SetRow(_shelfScroll, 1);
        shelfInner.Children.Add(_shelfScroll);
        _shelfCard.Children.Add(shelfInner);
        _send = new SendStrip(this);
        _shelfCard.Children.Add(_send);
        // On a Canvas: while it leaves, the page is already at its normal height, and only a Canvas doesn't cut it off there.
        // _shelfCard's own visual belongs to the staggered entrance, so the strip's fade and slide are on the part inside.
        var shelfHost = new Grid();
        foreach (var el in _shelfCard.Children.ToList()) { _shelfCard.Children.Remove(el); shelfHost.Children.Add(el); }
        _shelfCard.Children.Add(shelfHost);
        _shelfLayer.Children.Add(_shelfCard);
        Children.Add(_shelfLayer);
        SizeChanged += (_, e) => _shelfCard.Width = e.NewSize.Width;
        _shut = new CompSpring(_c, "shut", Motion.NotchClose, 0);
        _strip = new CompSpring(_c, "strip", Motion.FadeOut, 1);
        _toggle = new CompSpring(_c, "toggle", Motion.FadeOut, 0);
        _swap = new CompSpring(_c, "swap", Motion.FadeOut, 1);
        _c.InsertScalar("Rise", 0);
        var sv = Anim.VisualOf(shelfHost, translation: true);
        sv.StartAnimation("Opacity", Anim.Expr(comp, "Clamp(C.strip, 0, 1)", ("C", _c)));
        sv.StartAnimation("Translation", Anim.Expr(comp, $"Vector3(0, (1 - C.strip) * {Anim.F(ClipLayout.ShelfSlide)}, 0)", ("C", _c)));
        var tv = Anim.VisualOf(_shelfToggleHost);
        string ts = $"({Anim.F(ClipLayout.ShelfToggleScale)} + {Anim.F(1 - ClipLayout.ShelfToggleScale)} * C.toggle)";
        tv.StartAnimation("Opacity", Anim.Expr(comp, "Clamp(C.toggle, 0, 1)", ("C", _c)));
        tv.StartAnimation("Scale", Anim.Expr(comp, $"Vector3({ts}, {ts}, 1)", ("C", _c)));
        Motions.CentreOrigin(_shelfToggleHost);
        // The cards glide to the middle of the taller card (a transform: their layout doesn't change).
        var stageV = Anim.VisualOf(_stage, translation: true);
        stageV.StartAnimation("Translation", Anim.Expr(comp, "Vector3(0, C.shut * C.Rise, 0)", ("C", _c)));
        stageV.StartAnimation("Opacity", Anim.Expr(comp, "Clamp(C.swap, 0, 1)", ("C", _c)));

        var q = DispatcherQueue.GetForCurrentThread();
        _previewDelay = q.CreateTimer();
        _previewDelay.IsRepeating = false;
        _previewDelay.Interval = TimeSpan.FromMilliseconds(Motion.PreviewHoverDelayMs);
        _previewDelay.Tick += (_, _) =>
        {
            _previewDelay.Stop();
            if (_pendingPreview is not { } p || _pressing) return;
            _previewOpen = true;
            PreviewRequested?.Invoke(p.item, p.tile);
        };
        _previewGrace = q.CreateTimer();
        _previewGrace.IsRepeating = false;
        _previewGrace.Interval = TimeSpan.FromMilliseconds(Motion.PreviewCloseGraceMs);
        _previewGrace.Tick += (_, _) => { _previewGrace.Stop(); if (_pendingPreview == null) ClosePreview(); };

        foreach (var item in _clip.Items) AddClip(item, animate: false);
        foreach (var item in _shelf.Items) AddShelf(item, animate: false);
        SyncShelfOrder();
        _clip.Items.CollectionChanged += OnClipItemsChanged;
        _shelf.Items.CollectionChanged += OnShelfItemsChanged;
        _clip.PropertyChanged += (_, _) => UpdateEmpty();
        _shelf.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShelfViewModel.IsOpen)) SetShelfOpen(animate: IsLoaded); else UpdateEmpty(); };
        _stripGone = q.CreateTimer();
        _stripGone.IsRepeating = false;
        _stripGone.Tick += (_, _) => { _stripGone.Stop(); if (!_shelf.IsOpen) _shelfLayer.Visibility = Visibility.Collapsed; };
        Relayout(animate: false);
        UpdateEmpty();
        SetShelfOpen(animate: false);
    }

    // =========================================================================================
    // The Shelf strip open / closed
    // =========================================================================================
    private readonly Canvas _shelfLayer = new();
    private readonly StretchBack _carouselBack;
    private readonly PillButton _shelfToggle;
    private readonly Border _shelfToggleHost;
    /// <summary>shut: 0 open … 1 closed, on the notch's own height spring. strip / toggle: the strip and the "Shelf" toggle
    /// shown. swap: the cards fading in at another size (only in the header pop-up).</summary>
    private readonly CompSpring _shut, _strip, _toggle, _swap;
    private readonly DispatcherQueueTimer _stripGone;
    private double _baseHeight = double.NaN;
    private bool _inStrip;

    /// <summary>A normal page's height: in the pager the page adds <see cref="ClipLayout.PageExtraHeight"/> to it.</summary>
    public double BaseHeight
    {
        set { _baseHeight = value; _inStrip = true; ArrangeShelf(); }
    }

    /// <summary>False in the header pop-up: a fixed height (the caller sets it), shared by the carousel and the strip.</summary>
    public bool InStrip
    {
        set { _inStrip = value; if (!value) _baseHeight = Theme.HeaderPopupInnerHeight; ArrangeShelf(); }
    }

    /// <summary>
    /// Sizes both parts for the current state. Everything that moves between the states moves by transform, so nothing is
    /// laid out again in the pager while the strip opens or closes: the strip always sits where it does when open, the
    /// cards' stage keeps its size and glides down by "Rise", and the carousel's card look stretches on the compositor.
    /// </summary>
    private void ArrangeShelf()
    {
        if (double.IsNaN(_baseHeight)) return;
        double extra = _inStrip ? ClipLayout.PageExtraHeight(true) : 0;
        if (_inStrip) Height = _baseHeight + ClipLayout.PageExtraHeight(_shelf.IsOpen);
        double open = _baseHeight + extra - ClipLayout.ShelfHeight - ClipLayout.SectionGap, closed = _baseHeight;
        Canvas.SetTop(_shelfCard, open + ClipLayout.SectionGap);
        _carouselCard.Height = closed;
        _carouselBack.SetHeights(open, closed);

        const double chrome = ClipLayout.CarouselPadTop + ClipLayout.ChipHeight + ClipLayout.CarouselPadBottom;
        double Stage(double card) => Math.Max(0, Math.Min(card - chrome, ClipLayout.CardHeight + ClipLayout.ControlRoom));
        double stage = Stage(_shelf.IsOpen ? open : closed), full = Stage(closed);
        _stage.Height = stage;
        // Closed: the cards (at the bottom of the stage) end up centred between the filters' row and the card's bottom.
        _c.InsertScalar("Rise", (float)Math.Max(0, (closed - chrome) / 2 - (full - ClipLayout.CardHeight / 2)));
    }

    /// <summary>The Shelf was opened or closed. Every part goes on from where it is, so a quick second press turns it round.</summary>
    private void SetShelfOpen(bool animate)
    {
        bool open = _shelf.IsOpen;
        double stage = _stage.Height;
        _stripGone.Stop();
        ClosePreview();
        ArrangeShelf();
        _shelfCard.IsHitTestVisible = open;
        _shelfToggleHost.IsHitTestVisible = !open;
        if (open) _shelfLayer.Visibility = Visibility.Visible;
        if (!animate || !Anim.Enabled)
        {
            _shut.Snap(open ? 0 : 1);
            _strip.Snap(open ? 1 : 0);
            _toggle.Snap(open ? 0 : 1);
            if (!open) _shelfLayer.Visibility = Visibility.Collapsed;
            return;
        }
        _shut.SetTarget(open ? 0 : 1, Motion.NotchResize(grow: open)); // in step with the notch's height
        if (open)
        {
            _strip.EaseTo(1, ClipLayout.ShelfInMs, _strip.Value < 0.02 ? ClipLayout.ShelfInDelayMs : 0);
            _toggle.EaseTo(0, ClipLayout.ShelfOutMs);
        }
        else
        {
            _strip.EaseTo(0, ClipLayout.ShelfOutMs);
            _toggle.EaseTo(1, ClipLayout.ShelfInMs, _toggle.Value < 0.02 ? ClipLayout.ShelfInDelayMs : 0);
            _stripGone.Interval = TimeSpan.FromSeconds(_strip.Model.RemainingDuration + 0.02);
            _stripGone.Start();
        }
        // The header pop-up has room for larger cards once the strip is gone: they change size, so they fade in.
        if (Math.Abs(stage - _stage.Height) > 0.5) { _swap.Snap(0); _swap.EaseTo(1, ClipLayout.ShelfInMs); }
    }

    /// <summary>
    /// The card look at a height that changes by transform: the same card twice at its tallest, one showing all but the
    /// bottom, the other only its bottom edge, moved up to where the card ends now. So the corners and hairline stay exact at
    /// every height (a scale would stretch them) and nothing is laid out per frame.
    /// </summary>
    private sealed class StretchBack : Grid
    {
        private readonly CompositionPropertySet _p;

        /// <param name="page">Holds "shut" (0 = the open height, 1 = the closed one).</param>
        public StretchBack(CompositionPropertySet page)
        {
            IsHitTestVisible = false;
            var c = page.Compositor;
            _p = c.CreatePropertySet();
            foreach (var k in new[] { "Open", "Closed" }) _p.InsertScalar(k, 0);
            _p.InsertScalar("Px", 1);
            Loaded += (_, _) => FollowScale();
            page.InsertScalar("shut", 0);
            // Whole pixels: both halves end on the same one, so no faint line shows where they meet.
            string edge = Anim.F(Theme.MaxCornerRadius), missing = "(Round((1 - C.shut) * (P.Closed - P.Open) * P.Px) / P.Px)";
            var refs = new (string, CompositionObject)[] { ("C", page), ("P", _p) };
            Border top = CardBack(), bottom = CardBack();
            Children.Add(top);
            Children.Add(bottom);
            var topClip = c.CreateInsetClip();
            topClip.StartAnimation("BottomInset", Anim.Expr(c, $"{missing} + {edge}", refs));
            Anim.VisualOf(top).Clip = topClip;
            var bottomClip = c.CreateInsetClip();
            bottomClip.StartAnimation("TopInset", Anim.Expr(c, $"Max(0, P.Closed - {edge})", refs));
            var v = Anim.VisualOf(bottom, translation: true);
            v.Clip = bottomClip;
            v.StartAnimation("Translation", Anim.Expr(c, $"Vector3(0, -{missing}, 0)", refs));
        }

        public void SetHeights(double open, double closed)
        {
            _p.InsertScalar("Open", (float)open);
            _p.InsertScalar("Closed", (float)closed);
            FollowScale();
        }

        private void FollowScale() { if (XamlRoot is { } root) _p.InsertScalar("Px", (float)root.RasterizationScale); }
    }

    /// <summary>Raised while an outgoing drag is running (the window keeps the notch open).</summary>
    public event Action<bool>? OutgoingDrag;
    /// <summary>The phone a Shelf file can be dropped onto ("Send to …"), or null when there's none (Notch Link).</summary>
    public Func<string?>? PhoneTarget { get; set; }
    /// <summary>Sends dropped files to that phone; returns how many went.</summary>
    public Func<IReadOnlyList<IStorageItem>, Task<int>>? SendToPhone { get; set; }
    /// <summary>Show / move the preview card for this tile (the window positions and animates it).</summary>
    public event Action<ClipItemViewModel, FrameworkElement>? PreviewRequested;
    /// <summary>Hide the preview card.</summary>
    public event Action? PreviewEnded;
    /// <summary>The "Drop or add files" tile was clicked: the window opens the file picker (it owns the window handle).</summary>
    public event Action? AddFilesRequested;

    /// <summary>Dev (`--clip-demo`): moves the carousel, picks a filter, or shows "Copied" on the centre card without
    /// touching the real clipboard.</summary>
    internal void DevStep(int dir) => Step(dir);
    internal void DevFilter(int i) => _filters.DevSelect(i);
    internal void DevFlashCopied() => _sel?.FlashCopied();

    /// <summary>Blocks for the staggered entrance.</summary>
    public IEnumerable<(FrameworkElement element, int order)> StaggerBlocks =>
        new (FrameworkElement, int)[] { (_carouselCard, 1), (_shelfCard, 2) };

    /// <summary>Called by the window while files are dragged over the notch.</summary>
    public void SetDropActive(bool active) => _drop.SetActive(active);

    /// <summary>Closes the preview right away (click, drag, page change).</summary>
    public void ClosePreview()
    {
        _previewDelay.Stop();
        _previewGrace.Stop();
        if (!_previewOpen) return;
        _previewOpen = false;
        PreviewEnded?.Invoke();
    }

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    /// <summary>The card look (near-black panel, hairline border, the global radius) as a background with no child, so
    /// nothing inside is clipped to its corners.</summary>
    private static Border CardBack() => new()
    {
        Background = Theme.CardBrush, BorderBrush = Theme.CardBorderBrush, BorderThickness = new Thickness(1),
        CornerRadius = Theme.Radius, IsHitTestVisible = false,
    };

    private IconButton Arrow(string icon, string tip, HorizontalAlignment side, int dir)
    {
        var b = new IconButton(ClipLayout.ArrowSize, ClipLayout.ArrowIcon)
        {
            Icon = icon, Tooltip = tip, Backing = Theme.OverlayButtonBrush, Foreground = Theme.SecondaryText,
            HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Bottom,
        };
        b.Radius = new CornerRadius(ClipLayout.ArrowSize / 2);
        b.Click += () => Step(dir);
        return b;
    }

    private void UpdateEmpty()
    {
        int files = _shelf.Items.Count(i => !i.IsLeaving);
        _shelfCount.Text = files == 0 ? "" : files == 1 ? "1 file" : $"{files} files";
        _clearAll.Visibility = files == 0 ? Visibility.Collapsed : Visibility.Visible;
        _shelfToggle.SetContent(Icons.Upload, files == 0 ? "Shelf" : $"Shelf · {files}");
        SizeDropTile();
    }

    /// <summary>The dashed tile fills the strip while it's empty and sits after the files otherwise.</summary>
    private void SizeDropTile()
    {
        bool empty = !_shelf.Items.Any(i => !i.IsLeaving);
        double full = Math.Max(ClipLayout.DropTileWidth, _shelfScroll.ActualWidth);
        _drop.Width = empty ? full : ClipLayout.DropTileWidth;
        _drop.SetWide(empty);
    }

    // =========================================================================================
    // Carousel
    // =========================================================================================
    private bool Matches(ClipItemViewModel i) => _filter switch
    {
        ClipFilter.Text => i.IsText,
        ClipFilter.Links => i.IsLink,
        ClipFilter.Images => i.IsImage,
        _ => true,
    };

    /// <summary>The cards that hold a slot: the filter's items in the history's order (leaving ones until removed).</summary>
    private List<ClipItemViewModel> Slots() => _clip.Items.Where(Matches).ToList();

    private void SetFilter(ClipFilter f)
    {
        if (_filter == f) return;
        _filter = f;
        ClosePreview();
        Relayout(animate: true);
    }

    /// <summary>Sizes the cards to the stage: full size when there's room (the page is taller for it), smaller in the
    /// header pop-up.</summary>
    private void LayoutStage(Windows.Foundation.Size size)
    {
        double h = Math.Max(20, Math.Min(ClipLayout.CardHeight, size.Height - ClipLayout.ControlRoom));
        double k = h / ClipLayout.CardHeight;
        _cardH = h;
        _cardW = ClipLayout.CardWidth * k;
        _c.InsertScalar("Step", (float)(ClipLayout.Step * k));
        foreach (var card in _cards.Values) card.Resize(_cardW, _cardH, size.Width, size.Height);
        _stageW = size.Width;
        _stageH = size.Height;
        // Sideways clip at the card's inner edges; generous above and below (the buttons overhang upwards).
        _stageClip.Rect = new Windows.Foundation.Rect(0, -60, size.Width, size.Height + 120);
        foreach (var a in new[] { _prev, _next })
            a.Margin = new Thickness(ClipLayout.ArrowInset, 0, ClipLayout.ArrowInset, (_cardH - ClipLayout.ArrowSize) / 2);
    }

    /// <summary>
    /// Puts every card where it belongs: a slot for each card the filter shows (springing there), the rest faded out in
    /// place; the selection kept (or the nearest card when it went), the carousel springing to it.
    /// </summary>
    private void Relayout(bool animate)
    {
        var slots = Slots();
        var live = slots.Where(i => !i.IsLeaving).ToList();
        if (_sel == null || !live.Contains(_sel)) _sel = Nearest(slots, live);
        int sel = _sel != null ? slots.IndexOf(_sel) : 0;
        foreach (var (item, card) in _cards)
        {
            int idx = slots.IndexOf(item);
            if (idx >= 0) card.Place(idx, animate);
            else card.Hide(animate);
            card.IsHitTestVisible = idx >= 0 && !item.IsLeaving;
            card.SetCentre(item == _sel);
            Canvas.SetZIndex(card, idx < 0 ? 0 : 100 - Math.Min(99, Math.Abs(idx - sel)));
        }
        if (animate && Anim.Enabled) _pos.SetTarget(Math.Max(0, sel), ClipLayout.Spring); else _pos.Snap(Math.Max(0, sel));
        int at = _sel != null ? live.IndexOf(_sel) : -1;
        _prev.Enabled = at > 0;
        _next.Enabled = at >= 0 && at < live.Count - 1;
        _prev.Visibility = _next.Visibility = live.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _clipEmpty.Text = _clip.Items.Count == 0 ? "Copy something and it shows up here" : _filter switch
        {
            ClipFilter.Text => "No text yet",
            ClipFilter.Links => "No links yet",
            ClipFilter.Images => "No images yet",
            _ => "Copy something and it shows up here",
        };
        _clipEmpty.Visibility = live.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The card to centre when the selected one went: the one now in its place, else the one before.</summary>
    private ClipItemViewModel? Nearest(List<ClipItemViewModel> slots, List<ClipItemViewModel> live)
    {
        if (live.Count == 0) return null;
        if (_sel == null) return live[0];
        int was = slots.IndexOf(_sel);
        if (was < 0) return live[0];
        return slots.Skip(was + 1).FirstOrDefault(live.Contains) ?? slots.Take(was).LastOrDefault(live.Contains) ?? live[0];
    }

    private void Select(ClipItemViewModel item)
    {
        if (_sel == item) return;
        _sel = item;
        ClosePreview();
        Relayout(animate: true);
    }

    private void Step(int dir)
    {
        var live = Slots().Where(i => !i.IsLeaving).ToList();
        if (_sel == null || live.Count == 0) return;
        int at = Math.Clamp(live.IndexOf(_sel) + dir, 0, live.Count - 1);
        Select(live[at]);
    }

    private void OnWheel(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(_stage).Properties;
        int d = props.MouseWheelDelta;
        if (d == 0) return;
        e.Handled = true;
        long now = Environment.TickCount64;
        if (now - _lastWheel < 140) return; // one card per notch of the wheel, not per tiny trackpad delta
        _lastWheel = now;
        Step(props.IsHorizontalMouseWheel ? Math.Sign(d) : -Math.Sign(d));
    }

    private void OnClipItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            _track.Children.Clear();
            _cards.Clear();
            foreach (var item in _clip.Items) AddClip(item, animate: false);
        }
        // A move (copy back, pin) is a Remove then an Insert of the same item: the card is kept (and glides to its new
        // slot), so a removed card is only dropped once the change has finished.
        if (e.OldItems != null)
            DispatcherQueue.TryEnqueue(() =>
            {
                foreach (ClipItemViewModel item in e.OldItems)
                    if (!_clip.Items.Contains(item) && _cards.Remove(item, out var card)) _track.Children.Remove(card);
                Relayout(animate: true);
            });
        if (e.NewItems != null)
            foreach (ClipItemViewModel item in e.NewItems)
                if (!_cards.ContainsKey(item))
                {
                    // A newly copied item comes to the centre if you were on the newest one.
                    var live = Slots().Where(i => !i.IsLeaving && i != item).ToList();
                    bool follow = _sel == null || live.Count > 0 && live[0] == _sel;
                    AddClip(item, animate: true);
                    if (follow && Matches(item)) _sel = item;
                }
        // A lone Remove waits for the queued pass above (it may be the first half of a move).
        if (e.NewItems != null || e.Action == NotifyCollectionChangedAction.Reset) Relayout(animate: true);
        UpdateEmpty();
    }

    private void AddClip(ClipItemViewModel item, bool animate)
    {
        var card = new ClipCard(item, _c);
        card.Resize(_cardW, _cardH, _stageW, _stageH);
        _cards[item] = card;
        _track.Children.Add(card);
        int idx = Slots().IndexOf(item);
        card.Snap(Math.Max(0, idx), idx >= 0);
        if (animate) card.Body.Loaded += (_, _) => ItemBlur.Appear(card.Body, Motions.PopIn(card.Body), BlurTuning.Item, Theme.CornerRadiusSmall); // blur: reads the pop-in spring

        card.Face.PointerEntered += (_, _) => OnCardEnter(card);
        card.Face.PointerExited += (_, _) => OnCardLeave();
        card.Face.PointerPressed += (_, _) => { _pressing = true; ClosePreview(); };
        card.Face.PointerReleased += (_, _) => _pressing = false;
        card.Face.PointerCaptureLost += (_, _) => _pressing = false;
        card.Face.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (item == _sel) item.CopyCommand.Execute(null); // the centre card copies
            else Select(item);                                  // a side card comes to the centre
        };
        card.Face.CanDrag = true;
        card.Face.DragStarting += async (_, args) =>
        {
            _pressing = false;
            ClosePreview();
            OutgoingDrag?.Invoke(true);
            var deferral = args.GetDeferral();
            try
            {
                var package = await ClipboardService.ToPackageAsync(item.Content);
                var view = package.GetView();
                if (view.Contains(StandardDataFormats.Bitmap)) args.Data.SetBitmap(await view.GetBitmapAsync());
                if (view.Contains(StandardDataFormats.Text)) args.Data.SetText(await view.GetTextAsync());
                if (view.Contains(StandardDataFormats.WebLink)) args.Data.SetWebLink(await view.GetWebLinkAsync());
                args.Data.RequestedOperation = DataPackageOperation.Copy;
            }
            finally { deferral.Complete(); }
        };
        card.Face.DropCompleted += (_, _) => OutgoingDrag?.Invoke(false);
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ClipItemViewModel.IsLeaving) || !item.IsLeaving) return;
            if (_pendingPreview?.item == item) ClosePreview(); // its picture is about to be freed
            Relayout(animate: true); // the next card comes in
        };
    }

    // ---- Hover: after a short hover the large preview card springs out next to the cursor ----------------
    private void OnCardEnter(ClipCard card)
    {
        card.Hover(true);
        _previewGrace.Stop();
        _pendingPreview = (card.Item, card.Face);
        if (_previewOpen)
        {
            PreviewRequested?.Invoke(card.Item, card.Face); // already open: glide to this card
            return;
        }
        _previewDelay.Stop();
        _previewDelay.Start();
    }

    private void OnCardLeave()
    {
        foreach (var c in _cards.Values) c.Hover(false);
        _previewDelay.Stop();
        _pendingPreview = null;
        _previewGrace.Stop();
        _previewGrace.Start();
    }

    /// <summary>
    /// One clipboard card. Its root follows the carousel by expression (offset, scale, fade from its distance to the
    /// centre); <see cref="Body"/> carries the pop in / leave motion; the pin and delete buttons ride on it, overlapping
    /// its top corners, and only show (and take clicks) on the centre card.
    /// </summary>
    private sealed class ClipCard : Grid
    {
        public readonly ClipItemViewModel Item;
        public readonly Grid Body = new();
        public readonly Border Face = new();
        private readonly CompositionPropertySet _k; // i (slot), v (shown by the filter)
        private readonly CompSpring _slot, _shown, _copied, _hover;
        private readonly IconButton _pin, _delete;
        private readonly VectorIcon _pinMark;
        private readonly Border _copiedBadge;
        private bool _centre;

        public ClipCard(ClipItemViewModel item, CompositionPropertySet carousel)
        {
            Item = item;
            var v = Anim.VisualOf(this, translation: true);
            var c = v.Compositor;
            _k = c.CreatePropertySet();
            _slot = new CompSpring(_k, "i", ClipLayout.Spring, 0, precision: 0.5);
            _shown = new CompSpring(_k, "v", ClipLayout.Spring, 1);
            _copied = new CompSpring(_k, "cp", Motion.Pop, 0);
            _hover = new CompSpring(_k, "h", Motion.Hover, 0);
            // d: how many steps from the centre. Side cards are smaller and faded; two steps out almost gone.
            string d = "Abs(K.i - C.pos)", near = $"Clamp({d}, 0, 1)";
            v.StartAnimation("Translation", Anim.Expr(c, "Vector3((K.i - C.pos) * C.Step, 0, 0)", ("K", _k), ("C", carousel)));
            string s = $"((1 - (1 - C.Side) * {near}) * (0.9 + 0.1 * Clamp(K.v, 0, 1)))";
            v.StartAnimation("Scale", Anim.Expr(c, $"Vector3({s}, {s}, 1)", ("K", _k), ("C", carousel)));
            v.StartAnimation("Opacity", Anim.Expr(c,
                $"Clamp(K.v, 0, 1) * (1 - {Anim.F(1 - ClipLayout.SideOpacity)} * {near} + 0.12 * K.h * {near}) * Clamp(2.3 - {d}, 0, 1)",
                ("K", _k), ("C", carousel)));

            // The face: text, a link, or the image.
            double radius = (Theme.CornerRadius + Theme.CornerRadiusSmall) / 2;
            Face.CornerRadius = new CornerRadius(radius);
            Face.Background = item.IsImage ? Theme.NotchBrush : Theme.TileBrush;
            Face.BorderBrush = Theme.TileBorderBrush;
            Face.BorderThickness = new Thickness(1);
            var content = new Grid();
            if (item.IsImage)
            {
                var brush = new ImageBrush { Stretch = Stretch.UniformToFill };
                content.Children.Add(new Border { CornerRadius = new CornerRadius(Math.Max(0, radius - 1)), Background = brush });
                _ = LoadAsync(brush);
            }
            else
            {
                var text = new TextBlock
                {
                    Text = item.Preview, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 3,
                    FontFamily = Theme.Font, FontSize = ClipLayout.CardFontSize,
                    Foreground = item.IsLink ? Theme.SecondaryText : Theme.PrimaryText,
                    Margin = new Thickness(ClipLayout.CardPadX, ClipLayout.CardPadY, ClipLayout.CardPadX, ClipLayout.CardPadY),
                    VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false,
                };
                if (item.IsLink)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(ClipLayout.CardPadX, ClipLayout.CardPadY, 0, 0), VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
                    row.Children.Add(new VectorIcon { Data = Icons.Link, Size = 12, Foreground = Theme.TertiaryText, VerticalAlignment = VerticalAlignment.Center });
                    row.Children.Add(new TextBlock { Text = "Link", Style = StyleOf("CaptionText"), Margin = Theme.GapLeftS1, VerticalAlignment = VerticalAlignment.Center });
                    content.Children.Add(row);
                    text.Margin = new Thickness(ClipLayout.CardPadX, ClipLayout.CardPadY + 16, ClipLayout.CardPadX, ClipLayout.CardPadY);
                }
                content.Children.Add(text);
            }
            // Pinned: a small pin in the bottom-left corner (side cards too).
            _pinMark = new VectorIcon
            {
                Data = Icons.Pin, Size = 11, Foreground = Theme.SecondaryText, Margin = new Thickness(ClipLayout.CardPadX - 2, 0, 0, 9),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
            };
            content.Children.Add(_pinMark);
            // "Copied": a small accent pill in the bottom-right corner.
            _copiedBadge = new Border
            {
                Background = Theme.AccentGradientBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 3, 9, 3),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 9, 9),
                IsHitTestVisible = false,
            };
            var badge = new StackPanel { Orientation = Orientation.Horizontal };
            badge.Children.Add(new VectorIcon { Data = Icons.Check, Size = 11, Foreground = Theme.OnAccentBrush, VerticalAlignment = VerticalAlignment.Center });
            badge.Children.Add(new TextBlock
            {
                Text = "Copied", FontFamily = Theme.FontSemiBold, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = Theme.FontCaption,
                Foreground = Theme.OnAccentBrush, Margin = Theme.GapLeftS1, VerticalAlignment = VerticalAlignment.Center,
            });
            _copiedBadge.Child = badge;
            content.Children.Add(_copiedBadge);
            var bv = Anim.VisualOf(_copiedBadge);
            _copiedBadge.SizeChanged += (_, e) => bv.CenterPoint = new Vector3((float)e.NewSize.Width, (float)e.NewSize.Height, 0);
            bv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(K.cp, 0, 1)", ("K", _k)));
            bv.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.8 + 0.2 * K.cp, 0.8 + 0.2 * K.cp, 1)", ("K", _k)));
            Face.Child = content;
            Body.Children.Add(Face);

            // The centre card's buttons: round, overlapping its top corners (never clipped: nothing above clips them).
            _pin = Control(item.PinGlyph, "Pin", HorizontalAlignment.Left, item.PinCommand);
            _delete = Control(Icons.Close, "Delete", HorizontalAlignment.Right, item.DeleteCommand);
            Body.Children.Add(_pin);
            Body.Children.Add(_delete);
            foreach (var b in new[] { _pin, _delete })
                Anim.VisualOf(b).StartAnimation("Opacity", Anim.Expr(c, $"Clamp(1 - 4 * {d}, 0, 1)", ("K", _k), ("C", carousel)));
            Children.Add(Body);
            SizeChanged += (_, e) => v.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);

            item.PropertyChanged += OnItemChanged;
            Update();
        }

        private static IconButton Control(string icon, string tip, HorizontalAlignment side, System.Windows.Input.ICommand command)
        {
            double o = -(ClipLayout.ControlSize / 2 - ClipLayout.ControlInset);
            var b = new IconButton(ClipLayout.ControlSize, ClipLayout.ControlIcon)
            {
                Icon = icon, Tooltip = tip, Backing = Theme.OverlayButtonBrush, Command = command,
                HorizontalAlignment = side, VerticalAlignment = VerticalAlignment.Top,
                Margin = side == HorizontalAlignment.Left ? new Thickness(o, o, 0, 0) : new Thickness(0, o, o, 0),
                BorderBrush = Theme.TileBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(ClipLayout.ControlSize / 2),
            };
            b.Radius = new CornerRadius(ClipLayout.ControlSize / 2);
            return b;
        }

        private async Task LoadAsync(ImageBrush brush) => brush.ImageSource = await ImageLoader.ToSourceAsync(Item.Image);

        /// <summary>The card's size, resting centred at the bottom of the stage (<paramref name="stageW"/> × <paramref name="stageH"/>).</summary>
        public void Resize(double w, double h, double stageW, double stageH)
        {
            Width = w;
            Height = h;
            Canvas.SetLeft(this, (stageW - w) / 2);
            Canvas.SetTop(this, Math.Max(0, stageH - h));
        }

        /// <summary>Glides to slot <paramref name="index"/> (a card that was hidden by the filter starts there).</summary>
        public void Place(int index, bool animate)
        {
            if (_shown.Value < 0.02) _slot.Snap(index);
            if (animate) _slot.SetTarget(index, ClipLayout.Spring); else _slot.Snap(index);
            if (animate) _shown.SetTarget(1, ClipLayout.Spring); else _shown.Snap(1);
        }

        public void Snap(int index, bool shown)
        {
            _slot.Snap(index);
            _shown.Snap(shown ? 1 : 0);
        }

        /// <summary>The filter doesn't show it: fades out where it is.</summary>
        public void Hide(bool animate)
        {
            if (animate) _shown.SetTarget(0, Motion.FadeOut); else _shown.Snap(0);
        }

        public void SetCentre(bool centre)
        {
            _centre = centre;
            Update();
        }

        public void Hover(bool on) => _hover.SetTarget(on ? 1 : 0, Motion.Hover);

        private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ClipItemViewModel.IsLeaving) && Item.IsLeaving) { Motions.Leave(Body); ItemBlur.Leave(Body, BlurTuning.Item, Theme.CornerRadiusSmall); return; } // blur
            if (e.PropertyName == nameof(ClipItemViewModel.PinGlyph)) _pin.Icon = Item.PinGlyph;
            if (e.PropertyName == nameof(ClipItemViewModel.JustCopied)) _copied.SetTarget(Item.JustCopied ? 1 : 0, Item.JustCopied ? Motion.Pop : Motion.FadeOut);
            Update();
        }

        private void Update()
        {
            _pin.IsHitTestVisible = _delete.IsHitTestVisible = _centre;
            _pin.Tooltip = Item.IsPinned ? "Unpin" : "Pin";
            _pin.Foreground = Item.IsPinned ? Theme.AccentBrush : Theme.PrimaryText;
            _pinMark.Visibility = Item.IsPinned && !_centre ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>
    /// The filter chips (All, Text, Links, Images): plain dark pills, and a light pill under the selected one that glides
    /// to the chip you pick on the carousel's spring (a compositor shape, so its width changes without stretching).
    /// </summary>
    private sealed class FilterChips : Grid
    {
        private readonly StackPanel _row = new() { Orientation = Orientation.Horizontal, Spacing = ClipLayout.ChipGap };
        private readonly List<(Grid chip, Border back, TextBlock text)> _chips = new();
        private readonly CompositionPropertySet _p;
        private readonly CompSpring _x, _w;
        private int _selected;
        private bool _placed;

        public FilterChips(IReadOnlyList<string> labels, Compositor c)
        {
            HorizontalAlignment = HorizontalAlignment.Left;
            var pillHost = new Border { IsHitTestVisible = false };
            Children.Add(pillHost);
            Children.Add(_row);
            _p = c.CreatePropertySet();
            _x = new CompSpring(_p, "x", ClipLayout.Spring, 0, precision: 50);
            _w = new CompSpring(_p, "w", ClipLayout.Spring, 40, precision: 50);
            var shapes = c.CreateShapeVisual();
            shapes.Size = new Vector2(2000, (float)ClipLayout.ChipHeight);
            var geo = c.CreateRoundedRectangleGeometry();
            geo.CornerRadius = new Vector2((float)ClipLayout.ChipHeight / 2);
            geo.StartAnimation("Offset", Anim.Expr(c, "Vector2(p.x, 0)", ("p", _p)));
            geo.StartAnimation("Size", Anim.Expr(c, $"Vector2(Max(0, p.w), {Anim.F(ClipLayout.ChipHeight)})", ("p", _p)));
            var shape = c.CreateSpriteShape(geo);
            shape.FillBrush = c.CreateColorBrush(Theme.PrimaryTextColor);
            shapes.Shapes.Add(shape);
            ElementCompositionPreview.SetElementChildVisual(pillHost, shapes);

            for (int i = 0; i < labels.Count; i++)
            {
                int at = i;
                var chip = new Grid { Height = ClipLayout.ChipHeight, Background = Theme.TransparentBrush };
                var back = new Border { Background = Theme.TileBrush, CornerRadius = new CornerRadius(ClipLayout.ChipHeight / 2) };
                var hover = new Border { Background = Theme.CardHoverBrush, CornerRadius = new CornerRadius(ClipLayout.ChipHeight / 2) };
                var text = new TextBlock
                {
                    Text = labels[i], FontFamily = Theme.FontMedium, FontSize = Theme.FontBody, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(ClipLayout.ChipPadX, 0, ClipLayout.ChipPadX, 0), IsHitTestVisible = false,
                };
                chip.Children.Add(back);
                chip.Children.Add(hover);
                chip.Children.Add(text);
                Motions.HoverFade(chip, hover, () => at != _selected);
                Motions.PressScale(chip);
                chip.Tapped += (_, e) => { e.Handled = true; Select(at); };
                _chips.Add((chip, back, text));
                _row.Children.Add(chip);
            }
            _row.SizeChanged += (_, _) => MovePill(animate: _placed);
            Paint();
        }

        public event Action<int>? Selected;

        internal void DevSelect(int i) => Select(Math.Clamp(i, 0, _chips.Count - 1));

        private void Select(int i)
        {
            if (i == _selected) return;
            _selected = i;
            Paint();
            MovePill(animate: true);
            Selected?.Invoke(i);
        }

        private void Paint()
        {
            for (int i = 0; i < _chips.Count; i++)
            {
                bool on = i == _selected;
                _chips[i].back.Opacity = on ? 0 : 1;
                _chips[i].text.Foreground = on ? Theme.NotchBrush : Theme.SecondaryText;
            }
        }

        private void MovePill(bool animate)
        {
            var chip = _chips[_selected].chip;
            if (chip.ActualWidth <= 0) return;
            double x = chip.ActualOffset.X, w = chip.ActualWidth;
            if (animate && Anim.Enabled) { _x.SetTarget(x, ClipLayout.Spring); _w.SetTarget(w, ClipLayout.Spring); }
            else { _x.Snap(x); _w.Snap(w); }
            _placed = true;
        }
    }

    // =========================================================================================
    // Shelf
    // =========================================================================================
    private void OnShelfItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            foreach (var t in _shelfTiles.Values) _shelfRow.Children.Remove(t);
            _shelfTiles.Clear();
            foreach (var item in _shelf.Items) AddShelf(item, animate: false);
        }
        if (e.OldItems != null)
            foreach (ShelfItemViewModel item in e.OldItems)
                if (_shelfTiles.Remove(item, out var t)) _shelfRow.Children.Remove(t);
        if (e.NewItems != null)
            foreach (ShelfItemViewModel item in e.NewItems)
                if (!_shelfTiles.ContainsKey(item)) AddShelf(item, animate: true);
        SyncShelfOrder();
        UpdateEmpty();
    }

    /// <summary>Tiles follow the view model's order; the drop tile stays last.</summary>
    private void SyncShelfOrder()
    {
        for (int i = 0; i < _shelf.Items.Count; i++)
        {
            if (!_shelfTiles.TryGetValue(_shelf.Items[i], out var t)) continue;
            int at = _shelfRow.Children.IndexOf(t);
            if (at != i && at >= 0) { _shelfRow.Children.RemoveAt(at); _shelfRow.Children.Insert(Math.Min(i, _shelfRow.Children.Count), t); }
        }
        if (_shelfRow.Children.IndexOf(_drop) is var d and >= 0 && d != _shelfRow.Children.Count - 1)
        {
            _shelfRow.Children.RemoveAt(d);
            _shelfRow.Children.Add(_drop);
        }
    }

    private void AddShelf(ShelfItemViewModel item, bool animate)
    {
        var tile = new ShelfTile(item);
        tile.DragStarting += async (_, args) =>
        {
            item.Refresh();
            if (!item.Exists) { args.Cancel = true; return; }
            OutgoingDrag?.Invoke(true);
            if (!item.IsDirectory && PhoneTarget?.Invoke() is { } phone) _send.Show(phone);
            var deferral = args.GetDeferral();
            try
            {
                IStorageItem storage = item.IsDirectory
                    ? await StorageFolder.GetFolderFromPathAsync(item.Path)
                    : await StorageFile.GetFileFromPathAsync(item.Path);
                args.Data.SetStorageItems(new[] { storage });
                args.Data.RequestedOperation = DataPackageOperation.Copy | DataPackageOperation.Link | DataPackageOperation.Move;
            }
            catch { args.Cancel = true; OutgoingDrag?.Invoke(false); _send.Hide(); }
            finally { deferral.Complete(); }
        };
        tile.DropCompleted += (_, _) => { OutgoingDrag?.Invoke(false); _send.Hide(); };
        item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ShelfItemViewModel.IsLeaving)) UpdateEmpty(); };
        _shelfTiles[item] = tile;
        _shelfRow.Children.Insert(Math.Max(0, _shelfRow.Children.Count - 1), tile); // before the drop tile
        if (animate) tile.Loaded += (_, _) => ItemBlur.Appear(tile, Motions.PopIn(tile), BlurTuning.Item, Theme.CornerRadiusSmall); // blur: reads the pop-in spring
    }

    /// <summary>One Shelf file: its type, name and size, and a remove button. Click opens it, drag shares it.</summary>
    private sealed class ShelfTile : Grid
    {
        private readonly ShelfItemViewModel _item;
        private readonly Grid _body = new();
        private readonly TextBlock _type = new(), _name = new(), _size = new();
        private readonly VectorIcon _folder = new();

        public ShelfTile(ShelfItemViewModel item)
        {
            _item = item;
            Width = ClipLayout.ShelfTileWidth;
            Height = ClipLayout.ShelfTileHeight;
            Background = Theme.TransparentBrush;
            CanDrag = true;
            ToolTipService.SetToolTip(this, item.Path);
            var back = new Border { Background = Theme.TileBrush, BorderBrush = Theme.TileBorderBrush, BorderThickness = new Thickness(1), CornerRadius = Theme.RadiusSmall };
            var fill = new Border { Background = Theme.CardHoverBrush, CornerRadius = Theme.RadiusSmall };
            Children.Add(back);
            Children.Add(fill);

            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _body.Margin = new Thickness(Theme.S2, 0, Theme.S1, 0);
            _body.IsHitTestVisible = true;
            var badge = new Grid
            {
                Width = ClipLayout.TypeBadgeSize, Height = ClipLayout.TypeBadgeSize, VerticalAlignment = VerticalAlignment.Center,
                Background = Theme.CardHoverBrush, CornerRadius = new CornerRadius(Math.Min(Theme.CornerRadiusSmall, 9)), IsHitTestVisible = false,
            };
            _type.FontFamily = Theme.FontMedium;
            _type.FontSize = Theme.FontCaption;
            _type.Foreground = Theme.PrimaryText;
            _type.HorizontalAlignment = HorizontalAlignment.Center;
            _type.VerticalAlignment = VerticalAlignment.Center;
            _folder.Data = Icons.Folder;
            _folder.Size = Theme.IconSmall;
            _folder.Foreground = Theme.PrimaryText;
            _folder.HorizontalAlignment = HorizontalAlignment.Center;
            _folder.VerticalAlignment = VerticalAlignment.Center;
            badge.Children.Add(_type);
            badge.Children.Add(_folder);
            _body.Children.Add(badge);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = Theme.GapLeftS2, IsHitTestVisible = false };
            _name.Text = item.Name;
            _name.FontFamily = Theme.FontMedium;
            _name.FontSize = Theme.FontBody;
            _name.Foreground = Theme.PrimaryText;
            _name.TextTrimming = TextTrimming.CharacterEllipsis;
            _name.TextWrapping = TextWrapping.NoWrap;
            _size.Style = StyleOf("CaptionText");
            _size.Margin = new Thickness(0, 1, 0, 0);
            text.Children.Add(_name);
            text.Children.Add(_size);
            SetColumn(text, 1);
            _body.Children.Add(text);

            var remove = new IconButton(ClipLayout.RemoveSize, 10) { Icon = Icons.Close, Tooltip = "Remove from shelf", Command = item.RemoveCommand, Foreground = Theme.SecondaryText, VerticalAlignment = VerticalAlignment.Center };
            SetColumn(remove, 2);
            _body.Children.Add(remove);
            Children.Add(_body);

            Motions.HoverFade(this, fill);
            Motions.PressScale(this);
            Tapped += (_, e) => { item.OpenCommand.Execute(null); e.Handled = true; };
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(ShelfItemViewModel.IsLeaving) && item.IsLeaving) { Motions.Leave(this); ItemBlur.Leave(this, BlurTuning.Item, Theme.CornerRadiusSmall); } // blur
                else Refresh();
            };
            Refresh();
        }

        private void Refresh()
        {
            bool dir = _item.IsDirectory;
            _folder.Visibility = dir ? Visibility.Visible : Visibility.Collapsed;
            _type.Visibility = dir ? Visibility.Collapsed : Visibility.Visible;
            string ext = System.IO.Path.GetExtension(_item.Name).TrimStart('.').ToLowerInvariant();
            _type.Text = ext.Length == 0 ? "file" : ext.Length > 4 ? ext[..4] : ext;
            _body.Opacity = _item.Exists ? 1 : 0.4;
            _size.Text = !_item.Exists ? "Missing" : dir ? "Folder" : SizeOf(_item.Path);
        }

        private static string SizeOf(string path)
        {
            try
            {
                long b = new System.IO.FileInfo(path).Length;
                return b switch
                {
                    >= 1L << 30 => $"{b / (double)(1L << 30):0.#} GB",
                    >= 1L << 20 => $"{b / (double)(1L << 20):0.#} MB",
                    >= 1L << 10 => $"{b / 1024.0:0} KB",
                    _ => $"{b} B",
                };
            }
            catch { return ""; }
        }
    }

    // =========================================================================================
    // "Drop or add files"
    // =========================================================================================
    /// <summary>
    /// The dashed tile at the end of the Shelf (filling it while it's empty). Click: the file picker. While files are
    /// dragged over the notch it brightens, thickens, grows a touch and the dashes march (a looping compositor animation
    /// on the dash offset, only while active). The notch itself takes the drop and puts the files on the Shelf.
    /// </summary>
    private sealed class DropZone : Grid
    {
        private readonly Border _fill = new(), _outlineHost = new();
        private readonly Grid _icons = new();
        private readonly TextBlock _label = new();
        private readonly StackPanel _hint = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        private CompositionPropertySet? _p;
        private CompSpring? _v;
        private CompositionSpriteShape? _outline;
        private CompositionRoundedRectangleGeometry? _rect;
        private ShapeVisual? _shapes;
        private bool _active;

        public event Action? Click;

        public DropZone()
        {
            Height = ClipLayout.ShelfTileHeight;
            Background = Theme.TransparentBrush;
            ToolTipService.SetToolTip(this, "Add files to the Shelf");
            _fill.CornerRadius = Theme.RadiusSmall;
            _fill.Background = Theme.CardHoverBrush;
            Children.Add(_fill);
            Children.Add(_outlineHost);
            _icons.Width = _icons.Height = Theme.IconSmall;
            _icons.VerticalAlignment = VerticalAlignment.Center;
            _icons.Children.Add(new VectorIcon { Data = Icons.Upload, Size = Theme.IconSmall, Foreground = Theme.SecondaryText });
            _icons.Children.Add(new VectorIcon { Data = Icons.Upload, Size = Theme.IconSmall, Foreground = Theme.PrimaryText });
            _hint.Children.Add(_icons);
            _label.Text = "Drop or add files";
            _label.Style = StyleOf("CaptionText");
            _label.FontSize = Theme.FontBody - 1;
            _label.TextWrapping = TextWrapping.Wrap;
            _label.MaxWidth = 60;
            _label.Margin = Theme.GapLeftS2;
            _label.VerticalAlignment = VerticalAlignment.Center;
            _hint.Children.Add(_label);
            Children.Add(_hint);
            Motions.HoverFade(this, _fill);
            Motions.PressScale(this);
            Tapped += (_, e) => { e.Handled = true; Click?.Invoke(); };
            Loaded += (_, _) => Build();
            SizeChanged += (_, e) => Resize(e.NewSize);
        }

        /// <summary>Filling the empty Shelf: the label on one line.</summary>
        public void SetWide(bool wide) => _label.MaxWidth = wide ? double.PositiveInfinity : 60;

        private void Build()
        {
            if (_p != null) return;
            var c = ElementCompositionPreview.GetElementVisual(this).Compositor;
            _p = c.CreatePropertySet();
            _v = new CompSpring(_p, "v", Motion.Hover, 0);
            _shapes = c.CreateShapeVisual();
            _rect = c.CreateRoundedRectangleGeometry();
            _rect.CornerRadius = new Vector2((float)Theme.CornerRadiusSmall);
            _outline = c.CreateSpriteShape(_rect);
            _outline.StrokeBrush = c.CreateColorBrush(Theme.DropZoneColor);
            _outline.StrokeDashArray.Add((float)Theme.DropZoneDash);
            _outline.StrokeDashArray.Add((float)Theme.DropZoneDash);
            _outline.StrokeDashCap = CompositionStrokeCap.Round;
            _outline.StrokeStartCap = _outline.StrokeEndCap = CompositionStrokeCap.Round;
            _outline.StartAnimation("StrokeThickness", Expr($"{Anim.F(Theme.DropZoneThickness)} * (1 + 0.3 * Clamp(p.v, 0, 1.1))"));
            _shapes.Shapes.Add(_outline);
            ElementCompositionPreview.SetElementChildVisual(_outlineHost, _shapes);
            _shapes.StartAnimation("Opacity", Expr("0.7 + 0.3 * Clamp(p.v, 0, 1.1)"));
            var self = Anim.VisualOf(this);
            self.StartAnimation("Scale", Expr("Vector3(1 + 0.03 * Clamp(p.v, 0, 1.1), 1 + 0.03 * Clamp(p.v, 0, 1.1), 1)"));
            Anim.VisualOf(_icons, translation: true).StartAnimation("Translation", Expr("Vector3(0, -2 * Clamp(p.v, 0, 1.1), 0)"));
            Anim.VisualOf(_icons.Children[1]).StartAnimation("Opacity", Expr("Clamp((p.v - 0.4) * 5, 0, 1)"));
            Resize(new Windows.Foundation.Size(ActualWidth, ActualHeight));

            ExpressionAnimation Expr(string e)
            {
                var x = c.CreateExpressionAnimation(e);
                x.SetReferenceParameter("p", _p);
                return x;
            }
        }

        private void Resize(Windows.Foundation.Size size)
        {
            Anim.VisualOf(this).CenterPoint = new Vector3((float)size.Width / 2, (float)size.Height / 2, 0);
            if (_rect == null || _shapes == null) return;
            float inset = (float)Theme.DropZoneThickness;
            _shapes.Size = new Vector2((float)size.Width, (float)size.Height);
            _rect.Offset = new Vector2(inset);
            _rect.Size = new Vector2(Math.Max(0, (float)size.Width - 2 * inset), Math.Max(0, (float)size.Height - 2 * inset));
        }

        public void SetActive(bool active)
        {
            if (active == _active || _v == null || _outline == null) return;
            _active = active;
            _v.SetTarget(active ? 1 : 0, Motion.Hover);
            if (active && Anim.Enabled)
            {
                // Marching ants: one dash period, looped. Dash units are stroke widths.
                var c = _outline.Compositor;
                var a = c.CreateScalarKeyFrameAnimation();
                double period = 2 * Theme.DropZoneDash;
                a.InsertKeyFrame(0, 0);
                a.InsertKeyFrame(1, (float)-period, c.CreateLinearEasingFunction());
                a.Duration = TimeSpan.FromSeconds(period / (Motion.DropZoneDashSpeed / Theme.DropZoneThickness));
                a.IterationBehavior = AnimationIterationBehavior.Forever;
                _outline.StartAnimation("StrokeDashOffset", a);
            }
            else _outline.StopAnimation("StrokeDashOffset");
        }
    }

    // =========================================================================================
    // Send to phone
    // =========================================================================================
    /// <summary>
    /// "Send to &lt;phone&gt;": a strip that springs up over the bottom of the Shelf while a Shelf file is dragged (only
    /// with a paired phone). Dropping the file on it sends it to the phone (Notch Link); the strip says "Sent" for a
    /// beat, then slides away. It handles its own drag events, so the notch's own drop rules (which ignore drags that
    /// start inside it) don't apply here.
    /// </summary>
    private sealed class SendStrip : Grid
    {
        private readonly ClipboardShelfPage _page;
        private readonly Border _back = new();
        private readonly VectorIcon _icon = new();
        private readonly TextBlock _label = new();
        private readonly CompositionPropertySet _p;
        private readonly CompSpring _shown, _hot;
        private readonly DispatcherQueueTimer _linger;
        private string _phone = "";
        private bool _visible, _dropping;

        public SendStrip(ClipboardShelfPage page)
        {
            _page = page;
            Height = Theme.PillButtonHeight + Theme.S3;
            VerticalAlignment = VerticalAlignment.Bottom;
            Margin = new Thickness(Theme.S2, 0, Theme.S2, Theme.S2);
            AllowDrop = true;
            Visibility = Visibility.Collapsed;
            _back.CornerRadius = Theme.Radius;
            _back.Background = Theme.AccentGradientBrush;
            _back.BorderBrush = Theme.AccentBorderBrush;
            _back.BorderThickness = new Thickness(1);
            Children.Add(_back);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            _icon.Data = Icons.Phone;
            _icon.Size = Theme.IconSmall;
            _icon.Foreground = Theme.OnAccentBrush;
            _icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(_icon);
            _label.FontFamily = Theme.FontSemiBold;
            _label.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            _label.FontSize = Theme.FontBody;
            _label.Foreground = Theme.OnAccentBrush;
            _label.Margin = Theme.GapLeftS2;
            _label.VerticalAlignment = VerticalAlignment.Center;
            _label.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(_label);
            Children.Add(row);

            // Rises from below and fades in; grows a touch while a file hovers over it.
            var v = Anim.VisualOf(this, translation: true);
            var c = v.Compositor;
            _p = c.CreatePropertySet();
            _shown = new CompSpring(_p, "s", PhoneMotion.Arrive, 0);
            _hot = new CompSpring(_p, "h", Motion.Hover, 0);
            v.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.s, 0, 1)", ("p", _p)));
            v.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, (1 - p.s) * 16, 0)", ("p", _p)));
            v.StartAnimation("Scale", Anim.Expr(c, "Vector3(1 + 0.03 * p.h, 1 + 0.03 * p.h, 1)", ("p", _p)));
            SizeChanged += (_, e) => v.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height / 2, 0);

            _linger = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _linger.IsRepeating = false;
            _linger.Interval = TimeSpan.FromMilliseconds(1100);
            _linger.Tick += (_, _) => { _linger.Stop(); Hide(); };

            DragEnter += (_, e) => { Accept(e); _hot.SetTarget(1, Motion.Hover); };
            DragOver += (_, e) => Accept(e);
            DragLeave += (_, e) => { _hot.SetTarget(0, Motion.Hover); e.Handled = true; };
            Drop += OnDrop;
        }

        public void Show(string phone)
        {
            _linger.Stop();
            _phone = phone;
            _icon.Data = Icons.Phone;
            _label.Text = $"Send to {phone}";
            _visible = true;
            Visibility = Visibility.Visible;
            if (PhoneMotion.Plain) _shown.Snap(1); else { _shown.Snap(0); _shown.SetTarget(1, PhoneMotion.Arrive); }
        }

        /// <summary>Slides away (unless it's still showing "Sent", which hides it itself).</summary>
        public void Hide()
        {
            if (!_visible || _linger.IsRunning || _dropping) return;
            _visible = false;
            _hot.SetTarget(0, Motion.Hover);
            if (PhoneMotion.Plain) { _shown.Snap(0); Visibility = Visibility.Collapsed; return; }
            _shown.SetTarget(0, Motion.FadeOut);
            var hide = DispatcherQueue.CreateTimer();
            hide.IsRepeating = false;
            hide.Interval = PhoneMotion.Ms(PhoneMotion.GlideMs);
            hide.Tick += (_, _) => { hide.Stop(); if (!_visible) Visibility = Visibility.Collapsed; };
            hide.Start();
        }

        private static void Accept(DragEventArgs e)
        {
            e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems) ? DataPackageOperation.Copy : DataPackageOperation.None;
            e.DragUIOverride.IsCaptionVisible = false;
            e.Handled = true;
        }

        private async void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            _hot.SetTarget(0, Motion.Hover);
            if (_page.SendToPhone is not { } send || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;
            _dropping = true; // the drag source finishing meanwhile mustn't hide the strip before it says "Sent"
            var deferral = e.GetDeferral();
            int sent = 0;
            try { sent = await send((await e.DataView.GetStorageItemsAsync()).ToList()); }
            catch (Exception ex) { App.LogError(ex); }
            finally { deferral.Complete(); _dropping = false; }
            _icon.Data = sent > 0 ? Icons.Check : Icons.Alert;
            _label.Text = sent > 0 ? $"Sent to {_phone}" : "Couldn't send";
            _linger.Start();
        }
    }
}
