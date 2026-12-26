using System.ComponentModel;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;

namespace DynamicNotch.Views;

/// <summary>
/// The open notch (same layout as the WPF expanded layer): header (battery ring, bold time, lighter
/// date, settings), a horizontal pager clipped to its viewport, and the footer (notification hint,
/// page navigator, connected devices). The album glow sits behind everything. Motion comes from the
/// notch's property set: the pager follows "Page", the footer follows the body height, and the
/// blocks enter with a <see cref="StaggerGroup"/>.
/// </summary>
public sealed class ExpandedFrame : Grid
{
    private readonly MainViewModel _vm;
    private readonly CompositionPropertySet _n;
    private readonly Grid _content = new(), _header = new(), _footer = new(), _footerInner = new();
    private readonly Canvas _viewport = new(); // a Canvas: pages beyond the first must not be layout-clipped
    private readonly StackPanel _strip = new() { Orientation = Orientation.Horizontal, Spacing = 2 * PageBleed };
    /// <summary>
    /// How far a page may draw outside its own bounds (the album art's shadow sits at the page's left edge). The viewport
    /// clip reaches this far past each side (into the notch's padding), and pages are spaced twice this apart, so a
    /// neighbouring page never shows in that margin at rest.
    /// </summary>
    private const double PageBleed = Theme.S5;
    private readonly RectangleGeometry _viewportClip = new();
    private readonly Border _dateWrap = new(), _gearWrap = new(), _glowHost = new();
    private readonly Grid _askLayer = new();
    private readonly Grid _permLayer = new();
    private readonly CrossfadeText _date = new();
    private readonly TextButton _notify = new();
    private readonly Dictionary<PageId, FrameworkElement> _pageViews = new();

    public ExpandedFrame(MainViewModel vm, CompositionPropertySet notch)
    {
        _vm = vm;
        _n = notch;
        _depth = new PageDepth(notch); // the depth page change (Settings ▸ Customisation ▸ Motion ▸ Page change)
        Width = Theme.ExpandedWidth;
        Height = Theme.ExpandedMaxHeight;
        VerticalAlignment = VerticalAlignment.Top;
        PageBadges.Attach(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());

        // Album glow behind the content (clipped by the notch shape like everything else).
        _glowHost.Width = Theme.ExpandedWidth;
        _glowHost.Height = Theme.ExpandedMaxHeight;
        _glowHost.IsHitTestVisible = false;
        Children.Add(_glowHost);
        Glow = new AlbumGlow(_glowHost, notch);

        _content.Margin = Theme.ExpandedPadding;
        _content.Height = Theme.ExpandedContentHeight;
        _content.VerticalAlignment = VerticalAlignment.Top;
        foreach (var h in new[] { Theme.HeaderRow, Theme.GapS2, new GridLength(1, GridUnitType.Star), Theme.FooterRow })
            _content.RowDefinitions.Add(new RowDefinition { Height = h });
        Children.Add(_content);

        // ---- Header: battery ring + bold time (shared with the collapsed notch) + lighter date · settings ----
        var left = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        HeaderRing = new ProgressIndicator { RingSize = Theme.HeaderRingSize, Thickness = Theme.HeaderRingThickness, Margin = Theme.GapRightS2, VerticalAlignment = VerticalAlignment.Center, GreenWhileCharging = true };
        HeaderTime = new CrossfadeText { VerticalAlignment = VerticalAlignment.Center };
        HeaderTime.SetStyle(t => t.Style = (Style)Application.Current.Resources["HeaderTimeText"]);
        _date.SetStyle(t => t.Style = (Style)Application.Current.Resources["HeaderDateText"]);
        _dateWrap.Child = _date;
        _dateWrap.Margin = Theme.GapLeftS2;
        _dateWrap.VerticalAlignment = VerticalAlignment.Center;
        left.Children.Add(HeaderRing);
        // Claude usage rings (Settings ▸ Customisation ▸ Claude usage rings), right of the battery ring, same size.
        HeaderFiveHour = UsageIndicator.Create(UsageIndicator.Kind.FiveHour, Theme.HeaderRingSize, Theme.HeaderRingThickness);
        HeaderWeekly = UsageIndicator.Create(UsageIndicator.Kind.Weekly, Theme.HeaderRingSize, Theme.HeaderRingThickness);
        foreach (var u in new[] { HeaderFiveHour, HeaderWeekly })
        {
            u.Margin = Theme.GapRightS2;
            u.VerticalAlignment = VerticalAlignment.Center;
            u.Visibility = Visibility.Collapsed;
        }
        left.Children.Add(HeaderFiveHour);
        left.Children.Add(HeaderWeekly);
        left.Children.Add(HeaderTime);
        left.Children.Add(_dateWrap);
        _header.Children.Add(left);
        // Right: the header icons, in the order chosen in Settings ▸ Layout (Settings always among them). Each
        // feature has one identical icon button; Ask and the palette slide in over the pages, the rest open in
        // the header pop-up. The bell carries a dot while there's unread. Reordering slides them into place.
        _gear = new IconButton(26, Theme.IconSmall) { Icon = Icons.Settings, Command = vm.OpenSettingsCommand, Tooltip = "Settings" };
        _iconViews[PageRegistry.SettingsId] = _gear;
        AddIconLight(_gear);
        Motions.SlideIntoPlace(_gear);
        foreach (var def in PageRegistry.All)
        {
            var id = def.Id;
            var button = new IconButton(26, Theme.IconSmall) { Icon = def.Icon, Tooltip = def.Name };
            if (id == PageId.Claude) button.SetCustomIcon(ClaudeLogo.ForPage(def, Theme.IconSmall, Theme.PrimaryText)); // the Claude logo
            button.Click += () => FeatureRequested?.Invoke(id);
            _iconButtons[id] = button;
            AddIconLight(button);
            FrameworkElement host = button;
            if (id is PageId.Notifications or PageId.Phone)
            {
                // The bell (unread notifications) and the phone (unread messages, when it's a header icon) carry a dot.
                var badgeHost = new Grid();
                badgeHost.Children.Add(button);
                var dot = id == PageId.Notifications ? _badge : _phoneBadge;
                dot.Width = dot.Height = Theme.HeaderBadgeSize;
                dot.Fill = Theme.AccentBrush;
                dot.Stroke = Theme.NotchBrush;
                dot.StrokeThickness = 1.5;
                dot.HorizontalAlignment = HorizontalAlignment.Right;
                dot.VerticalAlignment = VerticalAlignment.Top;
                dot.Margin = new Thickness(0, 3, 4, 0);
                dot.IsHitTestVisible = false;
                badgeHost.Children.Add(dot);
                host = badgeHost;
            }
            Motions.SlideIntoPlace(host);
            _iconViews[id.ToString()] = host;
        }
        _gearWrap.Child = _icons;
        _gearWrap.HorizontalAlignment = HorizontalAlignment.Right;
        _gearWrap.VerticalAlignment = VerticalAlignment.Center;
        _header.Children.Add(_gearWrap);
        _content.Children.Add(_header);

        // ---- Pager: pages side by side, slid by the page spring, clipped to the viewport ----
        SetRow(_viewport, 2);
        _viewport.Clip = _viewportClip;
        _viewport.Children.Add(_strip);
        _content.Children.Add(_viewport);
        _viewport.SizeChanged += (_, e) =>
        {
            // Room below for the media player's lyrics layout and Spotify panel (the notch grows by that much; the body clip still applies).
            // PageBleed either side: the album art's shadow (and other soft edges) may spill into the notch's padding.
            _viewportClip.Rect = new Windows.Foundation.Rect(-PageBleed, 0, e.NewSize.Width + 2 * PageBleed, e.NewSize.Height + Math.Max(Theme.LyricsExtraHeight, Theme.SpotifyPanelHeight));
            _blurBox.InsertScalar("VW", (float)e.NewSize.Width);  // the pager blur's size follows the viewport
            _blurBox.InsertScalar("VH", (float)e.NewSize.Height);
            _n.InsertScalar("Slot", (float)(e.NewSize.Width + 2 * PageBleed)); // one page step: its width plus the gap
            LayoutPages();
        };
        _n.InsertScalar("Slot", (float)(Theme.ExpandedWidth - Theme.ExpandedPadding.Left - Theme.ExpandedPadding.Right + 2 * PageBleed));
        // Slide: the strip moves by the page spring. Depth / smooth: the strip stays and each page places itself (PageDepth).
        Anim.VisualOf(_strip, translation: true).StartAnimation("Translation", Anim.Expr(notch.Compositor, "Vector3(N.Stacked > 0.5 ? 0 : -N.Page * N.Slot, 0, 0)", ("N", notch)));

        // ---- Footer: notification-permission hint · page navigator · connected devices ----
        SetRow(_footer, 3);
        _notify.HorizontalAlignment = HorizontalAlignment.Left;
        _notify.VerticalAlignment = VerticalAlignment.Center;
        _notify.Command = vm.EnableNotificationsCommand;
        // The bar is taller than the footer row and sits a little low (clear of the pages' content): it overhangs into
        // the notch's bottom padding, so the row and the pages keep their sizes and nothing is layout-clipped.
        double overhang = NavigatorTuning.ButtonHeight - Theme.FooterHeight;
        Navigator = new PageNavigator(notch)
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            // top + bottom = -overhang (so it still fits the row's 30 DIP); the nudge moves it down without resizing anything.
            Margin = new Thickness(0, -overhang / 2 + NavigatorTuning.FooterNudgeDown, 0, -overhang / 2 - NavigatorTuning.FooterNudgeDown),
        };
        Navigator.PageClicked += i => _vm.PageIndex = i;
        var devices = new DevicesRow(vm.Devices) { VerticalAlignment = VerticalAlignment.Center };
        _footerInner.Children.Add(_notify);
        _footerInner.Children.Add(Navigator);
        _footerInner.Children.Add(devices);
        _footer.Children.Add(_footerInner);
        _content.Children.Add(_footer);
        // The footer keeps a constant distance from the notch's bottom edge as the height changes
        // between the music page, the taller pages and the media player's lyrics layout (compositor transform only).
        var shift = Anim.Expr(notch.Compositor, $"Vector3(0, Clamp(N.H - {Anim.F(Theme.ExpandedHeight)}, {Anim.F(Theme.MusicExpandedHeight - Theme.ExpandedHeight)}, {Anim.F(Math.Max(Theme.LyricsExpandedHeight, Theme.SpotifyExpandedHeight) - Theme.ExpandedHeight)}), 0)", ("N", notch));
        Anim.VisualOf(_footer, translation: true).StartAnimation("Translation", shift);
        BuildBlurLayers();

        Music = new MusicPage(vm.Music, vm.SpotifyLike, vm.Lyrics, vm.SpotifyLibrary, notch.Compositor);
        _pageViews[PageId.Music] = Music;
        PerfLog.Memory("built Music");
        Music.UseTextures(Glow.Textures); // the track change's soft cover is baked with the glow's textures (motion blur)
        // The glow places its main blob and shockwaves behind the art and its scrim behind the text column (and, in the
        // lyrics layout, its vocal ribbon behind the current line); while the layout morphs, it glides along.
        Music.ArtElement.SizeChanged += (_, _) => UpdateGlowLayout();
        Music.DetailsElement.SizeChanged += (_, _) => UpdateGlowLayout();
        Music.SizeChanged += (_, _) => UpdateGlowLayout();
        Music.LyricsView.SizeChanged += (_, _) => UpdateGlowLayout();
        Music.LayoutChanged += animate =>
        {
            if (animate) _glowGlideUntil = Environment.TickCount64 + 750;
            Glow.SetLyricsLayout(Music.IsLyricsLayout, Theme.LyricsExtraHeight, animate);
            UpdateGlowLayout();
            LayoutChanged?.Invoke();
        };
        Glow.SetLyricsLayout(Music.IsLyricsLayout, Theme.LyricsExtraHeight, animate: false);
        Shelf = new ClipboardShelfPage(vm.Clipboard, vm.Shelf);
        _pageViews[PageId.Clipboard] = Shelf;
        PerfLog.Memory("built Clipboard");
        Usage = new UsagePage(vm.Usage);
        _pageViews[PageId.Usage] = Usage;
        PerfLog.Memory("built Usage");
        FocusTimer = new FocusPage(vm.Focus);
        _pageViews[PageId.Focus] = FocusTimer;
        PerfLog.Memory("built Focus");
        Screenshots = new ScreenshotPage(vm.Screenshots);
        _pageViews[PageId.Screenshots] = Screenshots;
        PerfLog.Memory("built Screenshots");
        Phone = new PhonePage(vm.Phone);
        _pageViews[PageId.Phone] = Phone;
        PerfLog.Memory("built Phone");
        Claude = new ClaudePage(vm.Claude);
        _pageViews[PageId.Claude] = Claude;
        PerfLog.Memory("built Claude");
        Notifications = new HistoryPanel(vm.Hub);
        _pageViews[PageId.Notifications] = Notifications;
        PerfLog.Memory("built Notifications");
        QuickActions = new QuickActionsPanel(vm.Hub);
        _pageViews[PageId.QuickActions] = QuickActions;
        PerfLog.Memory("built QuickActions");
        // ---- Ask Claude and the command palette: each on its own full-width layer (they resize the notch).
        // As a page, the layer slides with the pager (an empty slot holds its place in the strip) while the
        // shared header / footer fade out; as a header icon it slides in from the right over the pages.
        Ask = new AskPage(vm.Ask, vm.Status, notch);
        Ask.CloseRequested += () => OverlayRequested?.Invoke(NotchOverlay.None);
        _pageViews[PageId.Ask] = new Grid();
        PerfLog.Memory("built Ask");
        _n.InsertScalar("AskOv", 0);
        _n.InsertScalar("PalOv", 0);
        _n.InsertScalar("PermOv", 0);
        _overlaysOpen = new CompSpring(_n, "FrameOpen", Motion.FadeOut, 1);
        AddOverlayLayer(_askLayer, Ask, "AskOv", "AskIdx", other: "Max(N.PalOv, N.PermOv)", page: PageId.Ask);
        Palette = new CommandPaletteView(vm.Palette, notch);
        Palette.CloseRequested += () => OverlayRequested?.Invoke(NotchOverlay.None);
        _pageViews[PageId.Palette] = new Grid();
        PerfLog.Memory("built Palette");
        AddOverlayLayer(_paletteLayer, Palette, "PalOv", "PalIdx", other: "Max(N.AskOv, N.PermOv)", page: PageId.Palette);
        AddOverlayBlurHost(); // blur: above Ask and the palette, below the permission card
        // ---- Claude Code permission prompts: their own layer above Ask and the palette (never a page), covering
        // whatever is showing until the prompt is answered.
        Permission = new ClaudePermissionCard(vm.Settings);
        AddOverlayLayer(_permLayer, Permission, "PermOv", "PermIdx", other: "0", drop: true);
        // Ask / the palette as a page: their own page dots switch pages like the footer's.
        Ask.Dots.PageClicked += i => _vm.PageIndex = i;
        Palette.Dots.PageClicked += i => _vm.PageIndex = i;
        // How much Ask / the palette as a page shows: the pager's distance to it (slide) or its own fade (depth, smooth).
        string Near(string idx, string d) => $"(N.{idx} >= 0 ? (N.Stacked > 0.5 ? Clamp({d}.O, 0, 1) : 1 - Clamp(Abs(N.Page - N.{idx}), 0, 1)) : 0)";
        Anim.VisualOf(_content).StartAnimation("Opacity", Anim.Expr(notch.Compositor,
            $"1 - Clamp(Max(Max(Max(N.AskOv, N.PalOv), N.PermOv), Max({Near("AskIdx", "DA")}, {Near("PalIdx", "DP")})), 0, 1)",
            ("N", notch), ("DA", _depth.Props(PageId.Ask)), ("DP", _depth.Props(PageId.Palette))));
        SetSurfaces(false, false);

        // The open's choreography (see MusicPage.RegisterEntrance for the player's blocks; ~30 ms a step). The clock, battery
        // and usage rings are shared elements flying from the closed notch (NotchWindow.AddMatched); the date slides out
        // from behind the clock once it has settled; the header icons drop in from above the screen edge (IconsEntrance).
        Stagger.Add(_dateWrap, 14, dx: -10, dy: 0); // after the clock is nearly in place (~450 ms)
        Stagger.Played += IconsEntrance;
        // The media player's blocks layer in after the art (fade, rise and a slight grow) and leave in reverse; the art
        // itself is held while it takes the shared-element flight from the closed notch.
        Music.RegisterEntrance(Stagger);
        foreach (var (el, order) in Shelf.StaggerBlocks) Stagger.Add(el, order);
        foreach (var (el, order) in Usage.StaggerBlocks) Stagger.Add(el, order);
        foreach (var (el, order) in FocusTimer.StaggerBlocks) Stagger.Add(el, order);
        foreach (var (el, order) in Screenshots.StaggerBlocks) Stagger.Add(el, order);
        foreach (var (el, order) in Phone.StaggerBlocks) Stagger.Add(el, order);
        foreach (var (el, order) in Claude.StaggerBlocks) Stagger.Add(el, order);
        // On the Claude page the task rows then cascade in after their card.
        Stagger.Played += shown => { if (shown && _selectedPage == PageId.Claude) Claude.PlayEntrance(); };
        foreach (var (el, order) in Notifications.StaggerBlocks) Stagger.Add(el, order);
        Stagger.Add(_footerInner, 11); // page dots and devices: last, fading up gently
        // The motion blur that follows the entrance reads the same blocks (read-only: their visuals' Opacity and timing).
        RecordEntrance(PageId.Music, Music.EntranceBlocks);
        RecordEntrance(PageId.Clipboard, Shelf.StaggerBlocks);
        RecordEntrance(PageId.Usage, Usage.StaggerBlocks);
        RecordEntrance(PageId.Focus, FocusTimer.StaggerBlocks);
        RecordEntrance(PageId.Screenshots, Screenshots.StaggerBlocks);
        RecordEntrance(PageId.Phone, Phone.StaggerBlocks);
        RecordEntrance(PageId.Claude, Claude.StaggerBlocks);
        RecordEntrance(PageId.Notifications, Notifications.StaggerBlocks);
        _allBlocks.Add(new BlurTiming.Block(14)); // the date
        _allBlocks.Add(FooterBlock);
        Stagger.Played += OnEntranceBlur;
        Claude.MascotBoundsChanged += UpdateMascotHole;

        // ---- Header pop-up (the header-icon features): over the pager and footer, under the header ----
        Popup = new HeaderPopup();
        SetRow(Popup, 2);
        SetRowSpan(Popup, 2);
        _content.Children.Add(Popup);
        Popup.Changed += _ => UpdateIconStates();
        Popup.Shown += OnPanelShown;
        Popup.CloseInner = id => id == PageId.QuickActions && QuickActions.ClosePopover();
        var badge = Anim.VisualOf(_badge);
        badge.CenterPoint = new System.Numerics.Vector3((float)Theme.HeaderBadgeSize / 2, (float)Theme.HeaderBadgeSize / 2, 0);
        var (badgeSpring, badgeSet) = Motions.Value(notch.Compositor, Motion.Pop, 0);
        _badgeShow = badgeSpring;
        badge.StartAnimation("Scale", Anim.Expr(notch.Compositor, "Vector3(p.v, p.v, 1)", ("p", badgeSet)));
        badge.StartAnimation("Opacity", Anim.Expr(notch.Compositor, Anim.Fade("p.v"), ("p", badgeSet)));
        vm.Hub.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(HubViewModel.UnreadCount)) UpdateBadge(); };
        UpdateBadge();
        // The Phone page's unread messages: a dot on its page slot (footer, and Ask's / the palette's own dots) or header icon.
        var phoneBadge = Anim.VisualOf(_phoneBadge);
        phoneBadge.CenterPoint = badge.CenterPoint;
        var (phoneSpring, phoneSet) = Motions.Value(notch.Compositor, Motion.Pop, 0);
        _phoneBadgeShow = phoneSpring;
        phoneBadge.StartAnimation("Scale", Anim.Expr(notch.Compositor, "Vector3(p.v, p.v, 1)", ("p", phoneSet)));
        phoneBadge.StartAnimation("Opacity", Anim.Expr(notch.Compositor, Anim.Fade("p.v"), ("p", phoneSet)));
        vm.Phone.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(PhoneViewModel.UnreadCount)) UpdatePhoneBadge(); };
        UpdatePhoneBadge();

        // The music glow's debug overlay (Settings ▸ Customisation ▸ Glow debug overlay) and the art's kick bump.
        // (Narrow, over the album art: it never covers the title or controls.)
        var debug = new GlowDebugOverlay { Margin = new Thickness(6, Theme.ExpandedPadding.Top + Theme.HeaderHeight + 6, 0, 0), MaxWidth = 172 };
        Children.Add(debug);
        Glow.DebugOverlay = debug;
        Music.BindArtBump(Glow.Props);

        // Preview layer on top of everything in the open notch.
        var previewLayer = new Canvas { IsHitTestVisible = false };
        previewLayer.Children.Add(Preview);
        Children.Add(previewLayer);

        vm.Status.PropertyChanged += OnStatusChanged;
        vm.PropertyChanged += OnVmChanged;
        OnStatusChanged(null, new PropertyChangedEventArgs(""));
        OnVmChanged(null, new PropertyChangedEventArgs(""));
        SetPages();
        SelectPage(_vm.PageIndex, animate: false);
        // A badge for the page you're on clears straight away (posted, so every navigator hears the "on" before the "off").
        PageBadges.Changed += (id, on) =>
        {
            if (on && id == _selectedPage)
                Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(() => { if (id == _selectedPage) PageBadges.SetPageBadge(id, false); });
        };
    }

    public ProgressIndicator HeaderRing { get; }
    public ProgressIndicator HeaderFiveHour { get; }
    public ProgressIndicator HeaderWeekly { get; }
    public CrossfadeText HeaderTime { get; }
    /// <summary>The header / pages / footer content (its opacity hides it under Ask and the palette; the shared clock follows it).</summary>
    public FrameworkElement ContentElement => _content;
    public MusicPage Music { get; }
    public ClipboardShelfPage Shelf { get; }
    public UsagePage Usage { get; }
    public FocusPage FocusTimer { get; }
    public ScreenshotPage Screenshots { get; }
    /// <summary>The Phone page (Notch Link chat).</summary>
    public PhonePage Phone { get; }
    /// <summary>The Claude page (Claude Code sessions).</summary>
    public ClaudePage Claude { get; }
    /// <summary>The pop-up under the header icons (every feature that's a header icon).</summary>
    public HeaderPopup Popup { get; }
    public HistoryPanel Notifications { get; }
    public QuickActionsPanel QuickActions { get; }
    public AskPage Ask { get; }
    public CommandPaletteView Palette { get; }
    /// <summary>Claude Code's permission prompt (NotchWindow.Permissions.cs shows and hides it).</summary>
    public ClaudePermissionCard Permission { get; }

    /// <summary>
    /// The usage rings are about to appear / disappear in the header: for a moment, the time and date glide to their new
    /// spots instead of jumping (only then, so the date doesn't slide every time the clock's width changes).
    /// </summary>
    public void SlideHeaderOnce()
    {
        var els = new UIElement[] { HeaderRing, HeaderTime, _dateWrap, HeaderFiveHour, HeaderWeekly };
        foreach (var el in els) Motions.SlideIntoPlace(el, 320);
        if (_slideEnd == null)
        {
            _slideEnd = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
            _slideEnd.IsRepeating = false;
            _slideEnd.Interval = TimeSpan.FromMilliseconds(700);
            _slideEnd.Tick += (t, _) => { t.Stop(); foreach (var el in els) Anim.VisualOf(el).ImplicitAnimations = null; };
        }
        _slideEnd.Stop();
        _slideEnd.Start();
    }
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _slideEnd;

    private CompSpring? _dateHide;

    /// <summary>A header pill is widened (hover): the date steps aside (fades out) so nothing runs into the header icons;
    /// it comes back once the pill has narrowed again (the window fades the time the same way).</summary>
    public void SetDateHidden(bool hidden, double delaySeconds)
    {
        _dateHide ??= new CompSpring(Anim.VisualOf(_date), "Opacity", Motion.FadeOut, 1);
        _dateHide.SetTarget(hidden ? 0 : 1, hidden ? Motion.FadeOut : Motion.FadeIn, hidden ? 0 : delaySeconds);
    }

    /// <summary>A header icon was clicked (the window opens the feature as a pop-up or an overlay).</summary>
    public event Action<PageId>? FeatureRequested;
    /// <summary>Ask's × / the palette asked to go back to the pages.</summary>
    public event Action<NotchOverlay>? OverlayRequested;

    private readonly Grid _paletteLayer = new();
    private readonly IconButton _gear;
    private readonly StackPanel _icons = new() { Orientation = Orientation.Horizontal, Spacing = Theme.HeaderIconGap };
    private readonly Dictionary<string, FrameworkElement> _iconViews = new();
    private readonly Dictionary<PageId, IconButton> _iconButtons = new();
    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _badge = new();
    private readonly CompSpring _badgeShow;
    private NotchOverlay _overlay;

    private void UpdateBadge() => _badgeShow.SetTarget(_vm.Hub.UnreadCount > 0 ? 1 : 0, Motion.Pop);

    private readonly Microsoft.UI.Xaml.Shapes.Ellipse _phoneBadge = new();
    private readonly CompSpring _phoneBadgeShow;

    private void UpdatePhoneBadge()
    {
        bool on = _vm.Phone.UnreadCount > 0;
        _phoneBadgeShow.SetTarget(on ? 1 : 0, Motion.Pop);
        PageBadges.SetPageBadge(PageId.Phone, on); // the dot on the Phone icon in every page navigator
    }

    // ---- Page navigators ------------------------------------------------------------------------------------------
    private PageId? _selectedPage;

    /// <summary>
    /// The page at <paramref name="index"/> is now the current one (the pager slides on the "Page" spring): every page
    /// navigator's pill jelly-stretches over to it, and that page's "something new" dot clears.
    /// </summary>
    public void SelectPage(int index, bool animate = true)
    {
        var enabled = _vm.Pages.Enabled;
        if (enabled.Count == 0) return;
        index = Math.Clamp(index, 0, enabled.Count - 1);
        var prev = _selectedPage;
        int prevIndex = prev is { } pp ? _vm.Pages.IndexOf(pp) : -1;
        _selectedPage = enabled[index];
        // Depth: forward (the new page comes from the right) unless the old page sits to the right of the new one.
        int dir = prevIndex > index ? -1 : 1;
        _depth.Go(prev, enabled[index], dir, animate && prev != null);
        DrivePagerBlur();
        if (animate && prev != null && prev != enabled[index]) ArmDepthBlur(prev.Value, enabled[index]);
        foreach (var nav in new[] { Navigator, Ask.Dots, Palette.Dots }) nav.SetSelected(index, animate);
        PageBadges.SetPageBadge(enabled[index], false);
    }

    /// <summary>Settings ▸ Customisation ▸ Colour ▸ "Tint page navigator".</summary>
    public void SetNavigatorTint(bool on)
    {
        foreach (var nav in new[] { Navigator, Ask.Dots, Palette.Dots }) nav.SetAccentTint(on);
    }

    /// <summary>The notch scale, monitor or DPI changed: the navigators re-measure and re-place (no animation).</summary>
    public void RelayoutNavigators()
    {
        foreach (var nav in new[] { Navigator, Ask.Dots, Palette.Dots }) nav.Relayout();
    }

    /// <summary>A feature in the pop-up came into view: fresh ages, live values, unread cleared.</summary>
    private void OnPanelShown(PageId id)
    {
        switch (id)
        {
            case PageId.Notifications: Notifications.OnShown(); _vm.Hub.MarkRead(); break;
            case PageId.QuickActions: QuickActions.OnShown(); break;
            case PageId.Screenshots: Screenshots.OnShown(); break;
        }
    }

    /// <summary>A page came into view (the same refreshes as in the pop-up).</summary>
    public void OnPageShown(PageId id) => OnPanelShown(id);

    /// <summary>The open feature's icon is lit (its pop-up or overlay is showing).</summary>
    public void UpdateIconStates(NotchOverlay? overlay = null)
    {
        if (overlay is { } o) _overlay = o;
        foreach (var (id, b) in _iconButtons)
        {
            bool on = Popup.Current == id || id == PageId.Ask && _overlay == NotchOverlay.Ask || id == PageId.Palette && _overlay == NotchOverlay.Palette;
            if (_lights.TryGetValue(b, out var l)) { l.Selected = on; l.Apply(); }
        }
    }

    // ---- Header icon states: no grey box; the glyph itself lights up -----------------------------------------------
    private readonly Dictionary<IconButton, IconLight> _lights = new();

    /// <summary>
    /// A header icon's look: dimmed at rest, full brightness on hover, and while its feature is open it stays bright
    /// and a little larger (a soft spring). No hover or selected fill behind it, only the press squash.
    /// </summary>
    private sealed class IconLight
    {
        public required CompSpring Lit, Grow;
        public bool Hovered, Selected;
        public void Apply()
        {
            Lit.SetTarget(Hovered || Selected ? 1 : 0, Motion.Hover);
            Grow.SetTarget(Selected ? 1 : 0, Motion.Pop);
        }
    }

    private void AddIconLight(IconButton b)
    {
        b.NoFill = true;
        b.Foreground = Theme.PrimaryText;
        var icon = b.IconElement;
        var v = Anim.VisualOf(icon);
        var c = v.Compositor;
        var (lit, ls) = Motions.Value(c, Motion.Hover, 0);
        var (grow, gs) = Motions.Value(c, Motion.Pop, 0);
        Motions.CentreOrigin(icon);
        // Rest ≈ the secondary text grey (A1 on F5); lit = full white.
        v.StartAnimation("Opacity", Anim.Expr(c, "0.64 + 0.36 * Clamp(l.v, 0, 1)", ("l", ls)));
        v.StartAnimation("Scale", Anim.Expr(c, "Vector3(1 + 0.12 * g.v, 1 + 0.12 * g.v, 1)", ("g", gs)));
        var light = new IconLight { Lit = lit, Grow = grow };
        _lights[b] = light;
        b.PointerEntered += (_, _) => { light.Hovered = true; light.Apply(); };
        b.PointerExited += (_, _) => { light.Hovered = false; light.Apply(); };
        b.PointerCanceled += (_, _) => { light.Hovered = false; light.Apply(); };
    }

    /// <param name="other">The other overlay's spring: while it slides in over this layer (e.g. the palette opened
    /// on the Ask page), this one fades out underneath so the two never show at once.</param>
    /// <param name="page">Ask / the palette: as a page, the layer changes page like the others (slide, depth or smooth).</param>
    private void AddOverlayLayer(Grid layer, FrameworkElement view, string key, string idx, string other, bool drop = false, PageId? page = null)
    {
        layer.Width = Theme.ExpandedWidth;
        layer.Height = Theme.ExpandedMaxHeight;
        layer.VerticalAlignment = VerticalAlignment.Top;
        layer.Children.Add(view);
        Children.Add(layer);
        _n.InsertScalar(idx, -100);
        var v = Anim.VisualOf(layer, translation: true);
        if (drop)
        {
            // The permission card: it drops in from just above and grows from slightly small about its top centre, settling
            // with the card spring (its small overshoot shows, unclamped) instead of sliding in from the side. With the
            // shell growing from the closed strip at the same time, the strip seems to grow into the card.
            v.CenterPoint = new System.Numerics.Vector3((float)Theme.ExpandedWidth / 2, 0, 0);
            string s = $"({Anim.F(ClaudeMotion.CardStartScale)} + {Anim.F(1 - ClaudeMotion.CardStartScale)} * Max(0, N.{key}))";
            v.StartAnimation("Translation", Anim.Expr(_n.Compositor, $"Vector3(0, (1 - N.{key}) * -{Anim.F(ClaudeMotion.CardDrop)}, 0)", ("N", _n)));
            v.StartAnimation("Scale", Anim.Expr(_n.Compositor, $"Vector3({s}, {s}, 1)", ("N", _n)));
            v.StartAnimation("Opacity", Anim.Expr(_n.Compositor,
                $"Clamp(N.{key} * 1.4, 0, 1) * (1 - Clamp(({other}) * 1.6, 0, 1)) * Clamp(N.FrameOpen, 0, 1)", ("N", _n)));
            return;
        }
        // As a page in a stacked style (depth, smooth) the layer follows its page's values (D: PageDepth); otherwise as before.
        var d = _depth.Props(page ?? PageId.Ask);
        v.CenterPoint = new System.Numerics.Vector3((float)Theme.ExpandedWidth / 2, (float)Theme.ExpandedHeight / 2, 0);
        v.StartAnimation("Translation", Anim.Expr(_n.Compositor,
            $"Vector3(N.{idx} >= 0 ? (N.Stacked > 0.5 ? D.X : (N.{idx} - N.Page) * N.Slot) : (1 - Clamp(N.{key}, 0, 1)) * {Anim.F(Motion.HeaderPopupSlide)}, 0, 0)", ("N", _n), ("D", d)));
        v.StartAnimation("Opacity", Anim.Expr(_n.Compositor,
            $"(N.{idx} >= 0 ? (N.Stacked > 0.5 ? Clamp(D.O, 0, 1) : 1) : Clamp(N.{key} * 1.3, 0, 1)) * (1 - Clamp(({other}) * 1.6, 0, 1)) * Clamp(N.FrameOpen, 0, 1)", ("N", _n), ("D", d)));
        string sc = $"(N.{idx} >= 0 ? (N.Stacked > 0.5 ? D.S : 1) : 1)";
        v.StartAnimation("Scale", Anim.Expr(_n.Compositor, $"Vector3({sc}, {sc}, 1)", ("N", _n), ("D", d)));
    }

    private readonly CompSpring _overlaysOpen;

    /// <summary>
    /// The Ask / palette layers aren't stagger blocks, so they'd stay drawn when the notch leaves the open state
    /// and show through a notification pill or activity (they sit above those layers). Closing fades them out with
    /// the pages; opening shows them at once, as before.
    /// </summary>
    public void SetOverlaysOpen(bool open)
    {
        _open = open; // the pager blur follows page slides only while the notch is open
        if (open) { if (_overlaysOpen.Target < 1) _overlaysOpen.Snap(1); }
        else _overlaysOpen.SetTarget(0, Motion.FadeOut);
    }

    /// <summary>
    /// The Ask / palette layer that's showing takes every click over the open notch (the faded pages
    /// underneath must not); with neither, the pages take them. A permission prompt covers all of them.
    /// </summary>
    public void SetSurfaces(bool ask, bool palette, bool permission = false)
    {
        if (permission) ask = palette = false;
        _askLayer.IsHitTestVisible = ask;
        _askLayer.Background = ask ? Theme.TransparentBrush : null;
        _paletteLayer.IsHitTestVisible = palette;
        _paletteLayer.Background = palette ? Theme.TransparentBrush : null;
        _permLayer.IsHitTestVisible = permission;
        _permLayer.Background = permission ? Theme.TransparentBrush : null;
        _content.IsHitTestVisible = !ask && !palette && !permission;
    }

    /// <summary>Clipboard hover preview card, above everything (never hit-testable).</summary>
    public PreviewCard Preview { get; } = new();
    public PageNavigator Navigator { get; }
    public AlbumGlow Glow { get; }
    public StaggerGroup Stagger { get; } = new();

    /// <summary>
    /// Applies the layout (Settings ▸ Layout): pages into the pager (in order), header-icon and hidden features
    /// into the pop-up (hidden ones simply have no icon), the header icons in order, the page dots, and where
    /// Ask / the palette live. Moved icons and pages slide into place.
    /// </summary>
    public void SetPages()
    {
        var pages = _vm.Pages;
        _strip.Children.Clear();
        foreach (var def in PageRegistry.All)
        {
            var id = def.Id;
            if (id is PageId.Ask or PageId.Palette) continue; // their layers stay; only the empty slot moves
            var view = _pageViews[id];
            if (pages.IsEnabled(id)) { if (Popup.Has(id)) Popup.RemovePanel(id); }
            else if (!Popup.Has(id))
            {
                _depth.Unbind(id); // the pop-up leaves its visual alone
                Detach(view);
                if (view is ClaudePage claudeInPopup) claudeInPopup.InStrip = false;
                if (view is ClipboardShelfPage shelfInPopup) shelfInPopup.InStrip = false;
                bool narrow = id is PageId.Notifications or PageId.QuickActions;
                double width = narrow ? Theme.HeaderPopupWidth : Theme.ExpandedWidth - Theme.ExpandedPadding.Left - Theme.ExpandedPadding.Right;
                view.Width = narrow ? double.NaN : width - Theme.HeaderPopupPadding.Left - Theme.HeaderPopupPadding.Right - 2;
                view.Height = narrow ? double.NaN : Theme.HeaderPopupInnerHeight;
                Popup.SetPanel(id, view, width);
            }
        }
        foreach (var id in pages.Enabled) { Detach(_pageViews[id]); _strip.Children.Add(_pageViews[id]); }
        for (int i = 0; i < pages.Enabled.Count; i++) _depth.Bind(pages.Enabled[i], _pageViews[pages.Enabled[i]], i);
        _depthTermsDirty = true; // the focus blur reads every page in the pager
        _n.InsertScalar("AskIdx", pages.IndexOf(PageId.Ask) is var a and >= 0 ? a : -100);
        _n.InsertScalar("PalIdx", pages.IndexOf(PageId.Palette) is var b and >= 0 ? b : -100);
        var enabled = pages.Enabled.Select(PageRegistry.Def).ToList();
        Navigator.SetPages(enabled);
        Ask.Dots.SetPages(enabled);
        Palette.Dots.SetPages(enabled);
        // After SetPages (it shows the dots): only a page-mode Ask / palette keeps its dots.
        Ask.PageMode = pages.IsEnabled(PageId.Ask);
        Palette.PageMode = pages.IsEnabled(PageId.Palette);
        Glow.SetMusicIndex(pages.IndexOf(PageId.Music));
        LayoutIcons();
        LayoutPages();
        UpdateMascotHole(); // the Claude page may have moved in the strip
    }

    private static void Detach(FrameworkElement view)
    {
        if (view.Parent is Microsoft.UI.Xaml.Controls.Panel p) p.Children.Remove(view);
        else if (view.Parent is Border b && ReferenceEquals(b.Child, view)) b.Child = null;
    }

    /// <summary>The header icons in the layout's order; moved ones slide over.</summary>
    private readonly Dictionary<UIElement, CompSpring> _iconDrop = new();

    /// <summary>
    /// The header icons' part of the open: each drops in from ~28 px above (above the screen edge, so the notch's clip
    /// makes it emerge from the top) while fading in, right to left, 30 ms apart, starting a beat after the shell. On
    /// close they leave together, quickly. Performance mode: no stagger (StaggerScale is 0).
    /// </summary>
    private void IconsEntrance(bool show)
    {
        var shown = _icons.Children.Cast<UIElement>().Reverse().ToList();
        double step = Motion.StaggerStepMs / 1000.0 * Motion.StaggerScale;
        for (int i = 0; i < shown.Count; i++)
        {
            var el = shown[i];
            if (!_iconDrop.TryGetValue(el, out var spring))
            {
                var v = Anim.VisualOf(el, translation: true);
                var c = v.Compositor;
                (spring, var set) = Motions.Value(c, Motion.StaggerIn, show ? 0 : 1);
                v.StartAnimation("Opacity", Anim.Expr(c, Anim.Fade("p.v"), ("p", set)));
                v.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, (1 - p.v) * -28, 0)", ("p", set)));
                _iconDrop[el] = spring;
            }
            if (show) spring.SetTarget(1, Motion.StaggerIn, 2 * step + i * step);
            else spring.SetTarget(0, Motion.FadeOut);
        }
    }

    public void LayoutIcons()
    {
        var visible = _vm.Pages.IconIds.Where(_iconViews.ContainsKey).Select(id => _iconViews[id]).ToList();
        if (_icons.Children.Cast<UIElement>().SequenceEqual(visible)) return;
        _icons.Children.Clear();
        foreach (var el in visible) _icons.Children.Add(el);
    }

    private void LayoutPages()
    {
        double w = _viewport.ActualWidth > 0 ? _viewport.ActualWidth : Theme.ExpandedWidth - Theme.ExpandedPadding.Left - Theme.ExpandedPadding.Right;
        double h = _viewport.ActualHeight > 0 ? _viewport.ActualHeight
            : Theme.ExpandedContentHeight - Theme.HeaderHeight - Theme.S2 - Theme.FooterHeight;
        _depth.SetCentre(w, h); // the old page shrinks about the viewport's centre
        _blurBox.InsertScalar("CX", (float)(w / 2)); // the pager blur's hole round the mascots follows that scale
        _blurBox.InsertScalar("CY", (float)(h / 2));
        foreach (var page in _strip.Children.OfType<FrameworkElement>())
        {
            page.Width = w;
            // The Claude page grows below the viewport for its mascot panel (the notch grows to match, the footer follows).
            if (page is ClaudePage claude) claude.BaseHeight = h;
            else if (page is ClipboardShelfPage shelf) shelf.BaseHeight = h; // taller while its Shelf strip is open
            else page.Height = h;
            page.VerticalAlignment = VerticalAlignment.Top;
        }
        // The music page is shorter: its content centres in the space above the raised footer.
        if (_vm.Pages.IsEnabled(PageId.Music)) Music.BaseHeight = Math.Max(0, h - (Theme.ExpandedHeight - Theme.MusicExpandedHeight));
    }

    /// <summary>
    /// The music page's art and text column in glow-host DIPs, at the page's resting spot (measured inside the page,
    /// then offset by the viewport: the pager's slide is a compositor transform, so it isn't part of layout).
    /// </summary>
    private void UpdateGlowLayout()
    {
        if (Music.XamlRoot == null || _viewport.XamlRoot == null) return;
        try
        {
            var origin = _viewport.TransformToVisual(_glowHost).TransformPoint(new Windows.Foundation.Point(0, 0));
            Windows.Foundation.Rect Rect(FrameworkElement el)
            {
                var p = el.TransformToVisual(Music).TransformPoint(new Windows.Foundation.Point(0, 0));
                return new Windows.Foundation.Rect(origin.X + p.X, origin.Y + p.Y, el.ActualWidth, el.ActualHeight);
            }
            Windows.Foundation.Rect? lyrics = null, focus = null;
            if (Music.IsLyricsLayout)
            {
                lyrics = Rect(Music.LyricsView);
                if (Music.LyricsFocus is { } f) focus = new Windows.Foundation.Rect(origin.X + f.X, origin.Y + f.Y, f.Width, f.Height);
            }
            Glow.SetLayout(Rect(Music.ArtElement), Rect(Music.DetailsElement), lyrics, focus, animate: Environment.TickCount64 < _glowGlideUntil);
        }
        catch { /* not in the tree yet */ }
    }

    private long _glowGlideUntil;

    /// <summary>The media player's layout changed (lyrics opened / closed): the window re-sizes the notch.</summary>
    public event Action? LayoutChanged;

    private void OnStatusChanged(object? sender, PropertyChangedEventArgs e)
    {
        var s = _vm.Status;
        HeaderTime.Text = s.TimeText;
        _date.Text = s.DateText;
        HeaderRing.Percent = s.BatteryPercent;
        HeaderRing.IsCharging = s.ShowsCharging;
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not ("" or null or nameof(MainViewModel.ShowNotificationPrompt) or nameof(MainViewModel.NotificationPromptText))) return;
        _notify.Visibility = _vm.ShowNotificationPrompt ? Visibility.Visible : Visibility.Collapsed;
        _notify.SetContent(Icons.Bell, _vm.NotificationPromptText);
    }

    // ---- Motion blur (docs/BLUR-PLAN.md Phases 2 and 3) ------------------------------------------------------------
    // Two backdrop-blur layers that only FOLLOW what already moves: "pager" over the pages (page slides, iOS-style: only
    // their fast part; and the open / close entrance of the page you're on) and "footer" over the footer row (its
    // entrance only, so the page navigator stays sharp while pages slide). The header (clock, rings, date, icons) is
    // outside both. Near the Claude page the pager stops above the Agents panel, so the mascots are never blurred.
    private BlurLayer _pagerBlur = null!, _footerBlur = null!;
    private CompositionPropertySet _blurBox = null!; // VW, VH: the viewport's size
    private readonly Dictionary<PageId, List<(Microsoft.UI.Composition.Visual visual, BlurTiming.Block block)>> _entrance = new();
    private readonly List<BlurTiming.Block> _allBlocks = new();
    private static readonly BlurTiming.Block FooterBlock = new(11);
    private CompSpring? _pageSpring;
    private bool _open, _pagerDriven;
    private PageId? _blurPage;

    private void BuildBlurLayers()
    {
        var c = _n.Compositor;
        _blurBox = c.CreatePropertySet();
        _blurBox.InsertScalar("VW", (float)(Theme.ExpandedWidth - Theme.ExpandedPadding.Left - Theme.ExpandedPadding.Right));
        _blurBox.InsertScalar("VH", (float)(Theme.ExpandedContentHeight - Theme.HeaderHeight - Theme.S2 - Theme.FooterHeight));

        // Pager: the viewport's clip area (PageBleed either side), down to where the footer starts (the same shift the
        // footer's translation uses), so it never covers the footer.
        _pagerBlur = new BlurLayer(c, "pager");
        var pagerHost = c.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(_viewport, pagerHost);
        _pagerBlur.Attach(pagerHost);
        _pagerBlur.Hidden += () => { foreach (var l in _pagerSides) l.Hide(); _pagerBand = false; ApplyPagerClip(); };
        string footerShift = $"Clamp(N.H - {Anim.F(Theme.ExpandedHeight)}, {Anim.F(Theme.MusicExpandedHeight - Theme.ExpandedHeight)}, {Anim.F(Math.Max(Theme.LyricsExpandedHeight, Theme.SpotifyExpandedHeight) - Theme.ExpandedHeight)})";
        var pagerSize = Anim.Expr(c, $"Vector2(B.VW + {Anim.F(2 * PageBleed)}, Max(0, B.VH + {footerShift}))", ("B", _blurBox), ("N", _n));
        _pagerBlur.SetSize(pagerSize, new System.Numerics.Vector3((float)-PageBleed, 0, 0));
        BuildMascotClips(c, pagerHost, pagerSize);

        // Footer: rides on the footer (its translation), covering the navigator's overhang above and below the row.
        _footerBlur = new BlurLayer(c, "footer");
        var footerHost = c.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(_footer, footerHost);
        _footerBlur.Attach(footerHost);
        double over = Math.Max(0, NavigatorTuning.ButtonHeight - Theme.FooterHeight) / 2 + NavigatorTuning.FooterNudgeDown;
        void FooterBounds(double w, double h) =>
            _footerBlur.SetBounds(new System.Numerics.Vector3((float)-PageBleed, (float)-over, 0), new System.Numerics.Vector2((float)(w + 2 * PageBleed), (float)(h + 2 * over)));
        FooterBounds(Theme.ExpandedWidth - Theme.ExpandedPadding.Left - Theme.ExpandedPadding.Right, Theme.FooterHeight);
        _footer.SizeChanged += (_, e) => FooterBounds(e.NewSize.Width, e.NewSize.Height);
        _footerBlur.Drive(BlurExpr.Appear("f.Opacity"), BlurTuning.Entrance, ("f", Anim.VisualOf(_footerInner)));
        // The pager is only up while its blur is at least SlideFloor and fades in above it (iOS-style page slides).
        _pagerBlur.SetOpacityFloor(BlurTuning.SlideFloor);
    }

    /// <summary>
    /// The window hands over the page spring (read-only). Page slides blur iOS-style: subtly, and only through the
    /// fast part of the slide. The pager layer is up only while the slide's blur is at least
    /// <see cref="BlurTuning.SlideFloor"/> (<see cref="BlurTiming.Window"/> on the spring's own trajectory), so its slow
    /// start and long settle tail draw no backdrop: a full-viewport backdrop each frame is what cost frames.
    /// </summary>
    public void BindBlur(CompSpring page)
    {
        _pageSpring = page;
        page.Changed += () =>
        {
            if (!_open || !MotionBlur.Enabled || PageMotion.Stacked) return; // stacked: ArmDepthBlur
            double k = MotionBlur.K, ask = _vm.Pages.IndexOf(PageId.Ask), pal = _vm.Pages.IndexOf(PageId.Palette);
            var w = BlurTiming.Window(page.Model, p => k * BlurTuning.Entrance * BlurTerms.PagerSlideValue(p, ask, pal), BlurTuning.SlideFloor);
            if (w is not { } window) return;
            if (SlideTouches(PageId.Claude)) _pagerBand = true;
            ApplyPagerClip();
            PagerArmWindow(window.Start, window.End);
        };
        _overlayBlur.Follow(page, when: () => _open && !PageMotion.Stacked && SlideTouchesOverlay());
    }

    // ---- Motion blur over Ask and the palette (docs/BLUR-PLAN.md Phase A) -------------------------------------------
    // One layer on its own non-moving host above the Ask and palette layers (and below the permission card, which keeps
    // its own ClearBlur): their slide in / out from the header icons, page slides to or from them as pages (the pager
    // layer leaves those to this one), and their fade as the notch closes. Term: BlurTerms.Overlay.
    private readonly Border _overlayBlurHost = new();
    private BlurLayer _overlayBlur = null!;
    private CompSpring? _askOvSpring, _palOvSpring;

    private void AddOverlayBlurHost()
    {
        var c = _n.Compositor;
        _overlayBlurHost.Width = Theme.ExpandedWidth;
        _overlayBlurHost.Height = Theme.ExpandedMaxHeight;
        _overlayBlurHost.VerticalAlignment = VerticalAlignment.Top;
        _overlayBlurHost.IsHitTestVisible = false;
        Children.Add(_overlayBlurHost);
        var host = c.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(_overlayBlurHost, host);
        _overlayBlur = new BlurLayer(c, "overlay");
        _overlayBlur.Attach(host);
        // Only the live notch (its height), not the whole frame; the body clip still cuts it to the notch's shape.
        _overlayBlur.SetSize(Anim.Expr(c, $"Vector2({Anim.F(Theme.ExpandedWidth)}, Max(0, N.H))", ("N", _n)), System.Numerics.Vector3.Zero);
        _overlayBlur.Drive(BlurTerms.Overlay("N"), BlurTuning.Overlay, ("N", _n));
        _overlayBlur.Follow(_overlaysOpen, when: () => _askOvSpring?.Value > 0.01 || _palOvSpring?.Value > 0.01
                                                      || _selectedPage is PageId.Ask or PageId.Palette);
    }

    /// <summary>The window hands over the Ask / palette springs (read-only): the overlay blur shows while they move.</summary>
    public void BindOverlayBlur(CompSpring askOv, CompSpring palOv)
    {
        _askOvSpring = askOv;
        _palOvSpring = palOv;
        _overlayBlur.Follow(askOv);
        _overlayBlur.Follow(palOv);
    }

    /// <summary>The page slide that just started passes within a slot of Ask or the palette as a page.</summary>
    private bool SlideTouchesOverlay() => SlideTouches(PageId.Ask) || SlideTouches(PageId.Palette);

    /// <summary>The page slide that just started shows <paramref name="id"/> at some point (it passes within a slot of it).</summary>
    private bool SlideTouches(PageId id)
    {
        if (_pageSpring == null) return false;
        int idx = _vm.Pages.IndexOf(id);
        double lo = Math.Min(_pageSpring.Value, _pageSpring.Target), hi = Math.Max(_pageSpring.Value, _pageSpring.Target);
        return idx >= 0 && idx > lo - 1 && idx < hi + 1;
    }

    private void RecordEntrance(PageId id, IEnumerable<(FrameworkElement element, int order)> blocks) =>
        RecordEntrance(id, blocks.Select(b => (b.element, new BlurTiming.Block(b.order))));

    private void RecordEntrance(PageId id, IEnumerable<(FrameworkElement element, BlurTiming.Block block)> blocks)
    {
        var list = new List<(Microsoft.UI.Composition.Visual, BlurTiming.Block)>();
        foreach (var (el, block) in blocks)
        {
            list.Add((Anim.VisualOf(el), block));
            _allBlocks.Add(block);
        }
        _entrance[id] = list;
    }

    /// <summary>
    /// The pager's term for the page you're on: the entrance (sharp once its blocks are fully shown: the average of their
    /// animated Opacity) or the page slide (sharp on a page, most blurred halfway), whichever is larger. Re-bound only when
    /// the current page changes; the compositor does the rest.
    /// </summary>
    private void DrivePagerBlur()
    {
        if (_pagerDriven && _blurPage == _selectedPage && !_depthTermsDirty) return;
        _pagerDriven = true;
        _blurPage = _selectedPage;
        var refs = new List<(string, CompositionObject)> { ("N", _n) };
        var xs = new List<string>();
        if (_selectedPage is { } p && _entrance.TryGetValue(p, out var list))
            for (int i = 0; i < list.Count; i++)
            {
                refs.Add(($"b{i}", list[i].visual));
                xs.Add($"b{i}.Opacity");
            }
        string entrance = xs.Count == 0 ? "0" : BlurExpr.Appear(BlurExpr.Avg(xs));
        if (PageMotion.Stacked)
        {
            // Depth / smooth: the focus blur, up to MaxBlur. While Ask / the palette as a page shows it's the overlay layer's (their
            // layers cover the pager), so nothing blurs twice.
            string focus = _depth.Focus(_vm.Pages.Enabled, "d", refs);
            string mask = DepthOverlayMask(refs);
            PagerDrive(BlurExpr.Max(entrance, $"({focus} * (1 - {mask}) * {Anim.F(PageMotion.Blur / BlurTuning.Entrance)})"),
                       BlurTuning.Entrance, PageMotion.MaxBlur, refs.ToArray());
        }
        else PagerDrive(BlurExpr.Max(entrance, BlurTerms.PagerSlide("N")), BlurTuning.Entrance, BlurTuning.Cap, refs.ToArray());
        if (_depthTermsDirty) DriveOverlayBlur();
        _depthTermsDirty = false;
    }

    // ---- The depth page change's blur ------------------------------------------------------------------------------
    private readonly PageDepth _depth;
    private bool _depthTermsDirty = true;

    /// <summary>1 while Ask or the palette as a page shows at all in depth mode (its layer covers the pages), else 0.</summary>
    private string DepthOverlayMask(List<(string, CompositionObject)> refs)
    {
        if (!refs.Any(r => r.Item1 == "DA")) refs.Add(("DA", _depth.Props(PageId.Ask)));
        if (!refs.Any(r => r.Item1 == "DP")) refs.Add(("DP", _depth.Props(PageId.Palette)));
        return "((N.AskIdx >= 0 ? DA.O : 0) + (N.PalIdx >= 0 ? DP.O : 0) > 0.001 ? 1 : 0)";
    }

    /// <summary>The overlay layer's term: as designed in slide mode; in depth mode a change of page to or from Ask / the
    /// palette uses the focus blur (up to MaxBlur) instead of the slide's.</summary>
    private void DriveOverlayBlur()
    {
        if (!PageMotion.Stacked)
        {
            _overlayBlur.Cap = BlurTuning.Cap;
            _overlayBlur.Drive(BlurTerms.Overlay("N"), BlurTuning.Overlay, ("N", _n));
            return;
        }
        var refs = new List<(string, CompositionObject)> { ("N", _n) };
        string focus = _depth.Focus(_vm.Pages.Enabled, "d", refs);
        string mask = DepthOverlayMask(refs);
        string term = BlurExpr.Max(
            BlurExpr.Between("N.AskOv"),
            BlurExpr.Between("N.PalOv"),
            $"({focus} * {mask} * {Anim.F(PageMotion.Blur / BlurTuning.Overlay)})",
            $"({BlurExpr.Between("N.FrameOpen")} * Clamp(Max(Max(N.AskOv, N.PalOv), Max(N.AskIdx >= 0 ? DA.O : 0, N.PalIdx >= 0 ? DP.O : 0)), 0, 1))");
        _overlayBlur.Cap = PageMotion.MaxBlur;
        _overlayBlur.Drive(term, BlurTuning.Overlay, refs.ToArray());
    }

    /// <summary>
    /// A depth or smooth change of page started: the pager layer (and the overlay layer, next to Ask / the palette) shows only while
    /// the focus blur is at least <see cref="PageMotion.BlurFloor"/>, like the slide's window, so the settle tail draws
    /// no backdrop.
    /// </summary>
    private void ArmDepthBlur(PageId prev, PageId next)
    {
        if (!_open || !MotionBlur.Enabled || !PageMotion.Stacked) return;
        double k = MotionBlur.K;
        var w = _depth.Window(_vm.Pages.Enabled, f => Math.Min(PageMotion.MaxBlur, k * PageMotion.Blur * f), PageMotion.BlurFloor);
        if (w is not { } window) return;
        bool overlay = prev is PageId.Ask or PageId.Palette || next is PageId.Ask or PageId.Palette
                       || _depth.IsShowing(PageId.Ask) || _depth.IsShowing(PageId.Palette);
        if (overlay) _overlayBlur.ArmWindow(window.Start, window.End);
        if (prev == PageId.Claude || next == PageId.Claude || _depth.IsShowing(PageId.Claude)) _pagerBand = true;
        ApplyPagerClip();
        PagerArmWindow(window.Start, window.End);
    }

    /// <summary>Settings ▸ Customisation ▸ Motion ▸ Page change switched (or the dev override): every page to rest in the
    /// new mode, the pager on the current page, the blur terms re-bound.</summary>
    public void ApplyPageTransition()
    {
        _pagerBlur.Hide();
        _overlayBlur.Hide();
        if (_selectedPage is { } p) _depth.SnapTo(p);
        _depthTermsDirty = true;
        DrivePagerBlur();
    }

    /// <summary>The open / close entrance started: both layers show until its last block (as timed by StaggerGroup) settles.</summary>
    private void OnEntranceBlur(bool shown)
    {
        if (!MotionBlur.Enabled) return;
        DrivePagerBlur();
        double first = _allBlocks.Count > 0 ? _allBlocks.Min(b => b.Order) : 0;
        double lastLayered = _allBlocks.Where(b => b.Layered).Select(b => b.Order).DefaultIfEmpty(0).Max();
        double Tail(IEnumerable<BlurTiming.Block> blocks) => shown ? BlurTiming.ShowTail(blocks, first) : BlurTiming.HideTail(blocks, lastLayered);
        if (_selectedPage == PageId.Claude || SlideTouches(PageId.Claude)) _pagerBand = true;
        ApplyPagerClip();
        if (_selectedPage is { } p && _entrance.TryGetValue(p, out var list) && list.Count > 0)
            PagerArm(Math.Max(Tail(list.Select(x => x.block)), _pageSpring?.Model.RemainingDuration ?? 0));
        _footerBlur.Arm(Tail(new[] { FooterBlock }));
    }

    // Whether the Claude page has an Agents panel in the pager (its rest rect is in _blurBox: MX, MY, MW), and whether the
    // layer's current show involves the Claude page (a change to / from / past it, or its entrance).
    private bool _mascotHole;
    private bool _pagerBand;
    // While it does, the pager blur is three rectangles round the panel: the main layer above it, and two side layers to
    // its left and right (each a plain rectangle clip: a scissor, no mask pass on layers that redraw every frame).
    private BlurLayer[] _pagerSides = Array.Empty<BlurLayer>();
    private RectangleClip? _bandClip;

    private bool HoleOn => _pagerBand && _mascotHole;
    /// <summary>Depth: the hole round the mascots is fully open while the Claude page is at least this opaque.</summary>
    private const double MascotHoleOpacity = 0.15;

    /// <summary>
    /// Keeps the Agents panel's mascots out of the pager blur, and only them: the hole is the panel's own rectangle (plus a
    /// margin), following the Claude page as it moves (the slide's offset, or depth's offset and scale), so the rest of
    /// both pages blurs as on any other change. Every other change and entrance draws the main layer with no clip.
    /// </summary>
    private void UpdateMascotHole()
    {
        if (_vm.Pages.IndexOf(PageId.Claude) >= 0 && Claude.MascotBounds is { } m)
        {
            _blurBox.InsertScalar("MX", (float)m.X);
            _blurBox.InsertScalar("MY", (float)m.Y);
            _blurBox.InsertScalar("MW", (float)m.Width);
            _mascotHole = true;
        }
        else _mascotHole = false;
        ApplyPagerClip();
    }

    /// <summary>Builds the clips round the Agents panel (expressions over the Claude page's motion; layer space).</summary>
    private void BuildMascotClips(Compositor c, ContainerVisual host, ExpressionAnimation size)
    {
        foreach (var k in new[] { "MX", "MY", "MW" }) _blurBox.InsertScalar(k, 0);
        _blurBox.InsertScalar("CX", (float)(Theme.ExpandedWidth / 2));
        _blurBox.InsertScalar("CY", 0);
        // The Claude page's origin in the viewport and its scale (about the viewport's centre CX, CY): depth or slide.
        string ox = "(N.Stacked > 0.5 ? C.X : (C.I - N.Page) * N.Slot)";
        string s = "(N.Stacked > 0.5 ? C.S : 1)";
        string m = Anim.F(BlurTuning.MascotHoleMargin), bleed = Anim.F(PageBleed);
        string left = $"({ox} + B.CX + (B.MX - B.CX) * {s} - {m} + {bleed})";
        string right = $"({ox} + B.CX + (B.MX + B.MW - B.CX) * {s} + {m} + {bleed})";
        // Depth: the hole is only needed while the mascots can be seen. As the Claude page fades out (or before it has
        // faded in) the hole's top sweeps down out of the way, so the page underneath blurs all over; the mascots are
        // below MascotHoleOpacity by then.
        string open = $"(N.Stacked > 0.5 ? Clamp((C.O - {Anim.F(PageMotion.HiddenBelow)}) / {Anim.F(MascotHoleOpacity - PageMotion.HiddenBelow)}, 0, 1) : 1)";
        string top = $"Max(0, B.CY + (B.MY - B.CY) * {s} - {m} + (1 - {open}) * 2 * B.VH)";
        var refs = new (string, CompositionObject)[] { ("N", _n), ("B", _blurBox), ("C", _depth.Props(PageId.Claude)) };
        RectangleClip Clip(string l, string t, string r, string b)
        {
            var clip = c.CreateRectangleClip();
            foreach (var (prop, e) in new[] { ("Left", l), ("Top", t), ("Right", r), ("Bottom", b) })
                clip.StartAnimation(prop, Anim.Expr(c, e, refs)); // blur: the hole follows the page (read-only)
            return clip;
        }
        _bandClip = Clip("0", "0", "100000", top);
        var leftSide = new BlurLayer(c, "pager-left");
        var rightSide = new BlurLayer(c, "pager-right");
        _pagerSides = new[] { leftSide, rightSide };
        foreach (var side in _pagerSides)
        {
            side.Attach(host);
            side.SetSize(size, new System.Numerics.Vector3((float)-PageBleed, 0, 0));
            side.SetOpacityFloor(BlurTuning.SlideFloor);
        }
        leftSide.SetClip(Clip("0", top, $"Max(0, {left})", "100000"));
        rightSide.SetClip(Clip($"Max(0, {right})", top, "100000", "100000"));
    }

    private void ApplyPagerClip() => _pagerBlur.SetClip(HoleOn ? _bandClip : null);

    // The pager's layers together: the main one always, the side ones only while the hole is in use.
    private void PagerDrive(string term, double radius, double cap, (string, CompositionObject)[] refs)
    {
        foreach (var l in _pagerSides.Prepend(_pagerBlur)) { l.Cap = cap; l.SetOpacityFloor(PageMotion.BlurFloor); l.Drive(term, radius, refs); }
    }

    private void PagerArm(double seconds)
    {
        _pagerBlur.Arm(seconds);
        if (HoleOn) foreach (var l in _pagerSides) l.Arm(seconds);
    }

    private void PagerArmWindow(double start, double end)
    {
        _pagerBlur.ArmWindow(start, end);
        if (HoleOn) foreach (var l in _pagerSides) l.ArmWindow(start, end);
    }

    private void PagerHide()
    {
        _pagerBlur.Hide();
        foreach (var l in _pagerSides) l.Hide();
    }
}
