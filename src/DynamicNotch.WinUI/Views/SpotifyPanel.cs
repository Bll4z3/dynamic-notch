using System.Collections.Specialized;
using System.ComponentModel;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Color = Windows.UI.Color;
using VirtualKey = Windows.System.VirtualKey;

namespace DynamicNotch.Views;

/// <summary>
/// The media player's playlist panel (under the player; the notch grows down to show it), on a dark glass backing that
/// keeps it readable over the album glow: a glass search field, then the playlists as Spotify-style tiles in two
/// columns (cover flush left, name beside it, a round play button that rises in on hover), grouped "Pinned" /
/// "Recently played" when both show. While there's text in the box, song results replace the tiles: cover, title,
/// artist, a hover highlight, and a "+" that queues the song. Loading, "no songs" and problems (with "Try again") show
/// in the list area, never a blank one. A short notice pill rises from the bottom for confirmations ("Added to queue").
/// Clicking the box asks the notch for keyboard focus; Enter plays the top result, Esc clears the box (a second Esc
/// hands focus back).
/// </summary>
public sealed class SpotifyPanel : Grid
{
    private readonly SpotifyLibraryViewModel _vm;
    private readonly TextBox _box = new();
    private readonly IconButton _clear = new(20, 10);
    private readonly ProgressRing _searchRing = new() { Width = 14, Height = 14, IsIndeterminate = true, IsActive = false };
    private readonly Grid _body = new(), _messageBox = new();
    private readonly ScrollViewer _playlistScroll = new(), _resultScroll = new();
    private readonly StackPanel _playlistStack = new(), _resultStack = new();
    private readonly TextBlock _message = new();
    private readonly PanelState _state = new();
    private readonly PillButton _openSettings = new(Icons.Settings, "Open Settings", quiet: true) { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly PillButton _retrySections = new(Icons.Retry, "Try again", quiet: true) { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly CompSpring _resultsShow;
    private CompSpring _fieldFocus = null!, _fieldHover = null!, _clearShow = null!, _ringShow = null!;
    private bool _syncingBox;

    public const double SearchHeight = 36, TileHeight = 46, ResultHeight = 46;
    /// <summary>The play button on a playlist tile (diameter).</summary>
    private const double TilePlaySize = 30;

    public SpotifyPanel(SpotifyLibraryViewModel vm)
    {
        _vm = vm;
        Background = Theme.TransparentBrush;
        Padding = new Thickness(0, Theme.S2, 0, Theme.S2);
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(SearchHeight) });
        RowDefinitions.Add(new RowDefinition { Height = Theme.GapS2 });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var c = Anim.VisualOf(this).Compositor;

        // ---- Glass backing: the album glow can be bright down here (no scrim), so the panel brings its own ----
        var glass = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x52, 0x00, 0x00, 0x00)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Theme.CornerRadius),
            Margin = new Thickness(-Theme.S2 - 2, -Theme.S1, -Theme.S2 - 2, -Theme.S1),
            IsHitTestVisible = false,
        };
        SetRowSpan(glass, 3);
        Children.Add(glass);
        ThemeService.RadiusChanged += () => glass.CornerRadius = new CornerRadius(Theme.CornerRadius);

        Children.Add(BuildSearchField(c));

        // ---- Body: playlist tiles · search results · message · state ----
        SetRow(_body, 2);
        _playlistScroll.Content = _playlistStack;
        _resultScroll.Content = _resultStack;
        foreach (var s in new[] { _playlistScroll, _resultScroll })
        {
            s.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            s.HorizontalScrollMode = ScrollMode.Disabled;
            s.Padding = new Thickness(0, 0, Theme.S2, 0);
            _body.Children.Add(s);
        }
        _playlistStack.Spacing = Theme.S1;
        _resultStack.Spacing = 2;
        _resultScroll.Visibility = Visibility.Collapsed;

        _message.Style = StyleOf("MediaSecondaryText");
        _message.TextWrapping = TextWrapping.Wrap;
        _message.TextTrimming = TextTrimming.None;
        _message.TextAlignment = TextAlignment.Center;
        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.MaxWidth = 420;
        var messageStack = new StackPanel { Spacing = Theme.S3, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        messageStack.Children.Add(_message);
        messageStack.Children.Add(_openSettings);
        messageStack.Children.Add(_retrySections);
        _openSettings.Click += () => _vm.RequestSettings();
        _retrySections.Click += () => _vm.RetrySections();
        _messageBox.Children.Add(messageStack);
        _messageBox.Visibility = Visibility.Collapsed;
        _body.Children.Add(_messageBox);

        _state.RetryClicked += () => { if (_vm.IsSearching) _vm.RetrySearch(); else _vm.RetrySections(); };
        _body.Children.Add(_state);
        Children.Add(_body);

        // Results ⇄ playlists cross-fade (a small rise on the incoming side).
        (_resultsShow, var rset) = Motions.Value(c, Motion.FadeIn, 0);
        var rv = Anim.VisualOf(_resultScroll, translation: true);
        rv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", rset)));
        rv.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, (1 - p.v) * 6, 0)", ("p", rset)));
        var pv = Anim.VisualOf(_playlistScroll, translation: true);
        pv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(1 - p.v, 0, 1)", ("p", rset)));
        pv.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, p.v * 6, 0)", ("p", rset)));

        vm.PropertyChanged += OnVmChanged;
        vm.ResultsReplaced += BuildResults;
        BuildSections();
        Refresh();
    }

    /// <summary>The search box was clicked: the notch should take keyboard focus.</summary>
    public event Action? FocusRequested;
    /// <summary>Esc in an empty box: hand keyboard focus back.</summary>
    public event Action? FocusReleaseRequested;

    // ---- The search field ------------------------------------------------------------------------------------------
    /// <summary>
    /// A glass pill: a faint white sheen with a hairline edge over the panel's dark glass; hovering lifts the sheen, focus
    /// brings in a brighter edge and a soft accent glow around it and lights the search icon. While a search runs, a small
    /// spinner sits at the right; with text, a round clear button pops in. All springs on the compositor.
    /// </summary>
    private Grid BuildSearchField(Microsoft.UI.Composition.Compositor c)
    {
        var field = new Grid { Height = SearchHeight, Background = Theme.TransparentBrush };
        var radius = new CornerRadius(SearchHeight / 2);
        var sheen = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        sheen.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), Offset = 0 });
        sheen.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF), Offset = 1 });
        var glow = new Border
        {
            CornerRadius = new CornerRadius(SearchHeight / 2 + 3), Margin = new Thickness(-3), BorderThickness = new Thickness(3),
            BorderBrush = Theme.AccentGlowBrush, IsHitTestVisible = false,
        };
        var fill = new Border
        {
            Background = sheen, CornerRadius = radius, BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)), IsHitTestVisible = false,
        };
        var hover = new Border { Background = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)), CornerRadius = radius, IsHitTestVisible = false };
        var ring = new Border
        {
            CornerRadius = radius, BorderThickness = new Thickness(1), IsHitTestVisible = false,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
        };
        field.Children.Add(glow);
        field.Children.Add(fill);
        field.Children.Add(hover);
        field.Children.Add(ring);
        // Focus: an accent line sweeps out from the centre along the bottom edge.
        var sweep = new Border
        {
            Height = 2, CornerRadius = new CornerRadius(1), Background = Theme.AccentBrush, IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(SearchHeight / 2, 0, SearchHeight / 2, 1),
        };
        field.Children.Add(sweep);

        // The box itself: no chrome of its own (the layers above are its look).
        _box.PlaceholderText = "Search songs";
        _box.FontSize = Theme.FontBody;
        _box.Height = SearchHeight;
        _box.Padding = new Thickness(38, 8, 58, 0); // the template ignores vertical centring: this centres one line in the pill
        _box.VerticalContentAlignment = VerticalAlignment.Center;
        _box.IsSpellCheckEnabled = false;
        _box.IsTextPredictionEnabled = false;
        _box.BorderThickness = new Thickness(0);
        _box.MinWidth = 0;
        _box.CornerRadius = radius;
        var r = _box.Resources;
        foreach (var state in new[] { "", "PointerOver", "Focused", "Disabled" })
        {
            r["TextControlBackground" + state] = Theme.TransparentBrush;
            r["TextControlBorderBrush" + state] = Theme.TransparentBrush;
            r["TextControlForeground" + state] = Theme.PrimaryText;
            r["TextControlPlaceholderForeground" + state] = Theme.MediaTertiaryText;
        }
        r["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        r["TextControlSelectionHighlightColor"] = Theme.AccentBrush;
        field.Children.Add(_box);

        // Search icon: a dim one and a lit one cross-fade with focus (the lit one grows a touch).
        var iconHost = new Grid { Width = Theme.IconSmall + 2, Height = Theme.IconSmall + 2, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Theme.S3 + 2, 0, 0, 0), IsHitTestVisible = false };
        var dimIcon = new VectorIcon { Data = Icons.Search, Size = Theme.IconSmall + 1, Foreground = Theme.MediaTertiaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var litIcon = new VectorIcon { Data = Icons.Search, Size = Theme.IconSmall + 1, Foreground = Theme.PrimaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        iconHost.Children.Add(dimIcon);
        iconHost.Children.Add(litIcon);
        field.Children.Add(iconHost);

        _searchRing.Foreground = Theme.MediaSecondaryText;
        _searchRing.HorizontalAlignment = HorizontalAlignment.Right;
        _searchRing.VerticalAlignment = VerticalAlignment.Center;
        _searchRing.Margin = new Thickness(0, 0, 36, 0);
        _searchRing.IsHitTestVisible = false;
        field.Children.Add(_searchRing);

        _clear.Icon = Icons.Close;
        _clear.Tooltip = "Clear";
        _clear.Backing = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        _clear.HorizontalAlignment = HorizontalAlignment.Right;
        _clear.VerticalAlignment = VerticalAlignment.Center;
        _clear.Margin = new Thickness(0, 0, 8, 0);
        _clear.IsHitTestVisible = false;
        _clear.Click += () => { _vm.ClearSearch(); _box.Focus(FocusState.Programmatic); };
        field.Children.Add(_clear);

        // ---- Motion ----
        (_fieldFocus, var fset) = Motions.Value(c, Motion.Hover, 0);
        (_fieldHover, var hset) = Motions.Value(c, Motion.Hover, 0);
        (_clearShow, var cset) = Motions.Value(c, Motion.Pop, 0);
        (_ringShow, var sset) = Motions.Value(c, Motion.FadeIn, 0);
        Anim.VisualOf(hover).StartAnimation("Opacity", Anim.Expr(c, "Clamp(h.v, 0, 1) * (1 - 0.5 * Clamp(f.v, 0, 1))", ("h", hset), ("f", fset)));
        Anim.VisualOf(ring).StartAnimation("Opacity", Anim.Expr(c, "Clamp(f.v, 0, 1)", ("f", fset)));
        Motions.CentreOrigin(sweep);
        Anim.VisualOf(sweep).StartAnimation("Scale", Anim.Expr(c, "Vector3(Clamp(f.v, 0, 1), 1, 1)", ("f", fset)));
        Anim.VisualOf(sweep).StartAnimation("Opacity", Anim.Expr(c, "Clamp(f.v * 1.5, 0, 1)", ("f", fset)));
        Anim.VisualOf(glow).StartAnimation("Opacity", Anim.Expr(c, "Clamp(f.v, 0, 1) * 0.42", ("f", fset)));
        Anim.VisualOf(dimIcon).StartAnimation("Opacity", Anim.Expr(c, "1 - Clamp(f.v, 0, 1)", ("f", fset)));
        Anim.VisualOf(litIcon).StartAnimation("Opacity", Anim.Expr(c, "Clamp(f.v, 0, 1)", ("f", fset)));
        Motions.CentreOrigin(iconHost);
        Anim.VisualOf(iconHost).StartAnimation("Scale", Anim.Expr(c, "Vector3(1 + 0.08 * f.v, 1 + 0.08 * f.v, 1)", ("f", fset)));
        Motions.CentreOrigin(_clear);
        var cv = Anim.VisualOf(_clear);
        cv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", cset)));
        cv.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.55 + 0.45 * p.v, 0.55 + 0.45 * p.v, 1)", ("p", cset)));
        Anim.VisualOf(_searchRing).StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", sset)));

        field.PointerEntered += (_, _) => _fieldHover.SetTarget(1, Motion.Hover);
        field.PointerExited += (_, _) => _fieldHover.SetTarget(0, Motion.Hover);
        field.PointerCanceled += (_, _) => _fieldHover.SetTarget(0, Motion.Hover);
        _box.GotFocus += (_, _) => _fieldFocus.SetTarget(1, Motion.Hover);
        _box.LostFocus += (_, _) => _fieldFocus.SetTarget(0, Motion.Hover);

        _box.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => FocusRequested?.Invoke()), handledEventsToo: true);
        _box.GotFocus += (_, _) => { if (_box.FocusState is FocusState.Pointer or FocusState.Keyboard) FocusRequested?.Invoke(); };
        _box.TextChanged += (_, _) => { if (!_syncingBox) _vm.Query = _box.Text; UpdateClear(); };
        _box.KeyDown += OnBoxKey;
        // WinUI's own clear button would sit on top of ours (two x's): hide it whenever the template shows it.
        _box.Loaded += (_, _) => HideBuiltInClear();
        _box.GotFocus += (_, _) => HideBuiltInClear();
        _box.TextChanged += (_, _) => HideBuiltInClear();
        return field;
    }

    private void UpdateClear()
    {
        bool has = _box.Text.Length > 0;
        _clear.IsHitTestVisible = has;
        _clearShow.SetTarget(has ? 1 : 0, has ? Motion.Pop : Motion.FadeOut);
    }

    /// <summary>Puts the caret in the search box (after the notch took focus).</summary>
    public void FocusBox()
    {
        void Go() { if (_box.Focus(FocusState.Programmatic)) _box.SelectionStart = _box.Text.Length; }
        Go();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Go);
    }

    /// <summary>Drops the caret (the notch is handing focus back).</summary>
    public void ClearFocus()
    {
        if (XamlRoot == null) return;
        if (FocusManager.GetFocusedElement(XamlRoot) is DependencyObject f && IsInside(f, this)) Focus(FocusState.Programmatic);
    }

    public bool HasFocus => XamlRoot != null && FocusManager.GetFocusedElement(XamlRoot) is DependencyObject f && ReferenceEquals(f, _box);

    private void OnBoxKey(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                e.Handled = true;
                _ = _vm.PlayTopResultAsync();
                break;
            case VirtualKey.Escape:
                e.Handled = true;
                if (_box.Text.Length > 0) _vm.ClearSearch();
                else FocusReleaseRequested?.Invoke();
                break;
        }
    }

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SpotifyLibraryViewModel.Sections):
                BuildSections();
                Refresh();
                break;
            case nameof(SpotifyLibraryViewModel.Query):
                if (_box.Text != _vm.Query) { _syncingBox = true; _box.Text = _vm.Query; _syncingBox = false; UpdateClear(); }
                break;
            default:
                Refresh();
                break;
        }
    }

    /// <summary>
    /// Which body shows: results while searching (else searching / no songs / a problem with "Try again"), otherwise the
    /// playlists, a message, or loading. Some state always shows, so the area is never just blank.
    /// </summary>
    private void Refresh()
    {
        bool searching = _vm.IsSearching;
        _resultScroll.Visibility = Visibility.Visible; // both stay in the tree so they can cross-fade; hit testing picks one
        _resultScroll.IsHitTestVisible = searching;
        _playlistScroll.IsHitTestVisible = !searching;
        _resultsShow.SetTarget(searching ? 1 : 0, searching ? Motion.FadeIn : Motion.FadeOut);
        _box.IsEnabled = _vm.PanelMessage == null || !_vm.PanelNeedsSettings;

        // The spinner in the field: a search is on its way (also while results for the previous text still show).
        bool busy = searching && _vm.SearchLoading;
        _searchRing.IsActive = busy;
        _ringShow.SetTarget(busy ? 1 : 0, busy ? Motion.FadeIn : Motion.FadeOut);

        bool message = !searching && _vm.PanelMessage != null;
        if (searching)
        {
            if (_vm.Results.Count > 0) _state.Show(PanelState.Kind.None);
            else if (_vm.SearchLoading) _state.Show(PanelState.Kind.Loading, "Searching…");
            else if (_vm.SearchError) _state.Show(PanelState.Kind.Error, _vm.SearchMessage ?? "Search didn't work.", retry: true);
            else _state.Show(PanelState.Kind.Empty, _vm.SearchMessage ?? "No songs found");
        }
        else if (!message && _vm.Sections.Count == 0 && _vm.IsLoading) _state.Show(PanelState.Kind.Loading, "Loading your playlists…");
        else _state.Show(PanelState.Kind.None);

        _messageBox.Visibility = message ? Visibility.Visible : Visibility.Collapsed;
        _message.Text = _vm.PanelMessage ?? "";
        _openSettings.Visibility = _vm.PanelNeedsSettings ? Visibility.Visible : Visibility.Collapsed;
        _retrySections.Visibility = _vm.PanelCanRetry && !_vm.PanelNeedsSettings ? Visibility.Visible : Visibility.Collapsed;
        _playlistScroll.Visibility = message ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---- Playlist tiles ---------------------------------------------------------------------------------------
    private void BuildSections()
    {
        _playlistStack.Children.Clear();
        int index = 0;
        foreach (var section in _vm.Sections)
        {
            if (section.Header is { } h) _playlistStack.Children.Add(SectionHeader(h, first: index == 0));
            var grid = new Grid { ColumnSpacing = Theme.S2, RowSpacing = Theme.S2 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < section.Items.Count; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TileHeight) });
                var tile = Tile(section.Items[i]);
                SetRow(tile, i / 2);
                SetColumn(tile, i % 2);
                grid.Children.Add(tile);
                if (Anim.Enabled && index < 12) Motions.PopIn(tile, index * 0.018);
                index++;
            }
            _playlistStack.Children.Add(grid);
        }
    }

    /// <summary>A section label: an accent dot, the name in small caps, and a hairline that draws itself out to the right.</summary>
    private static FrameworkElement SectionHeader(string text, bool first)
    {
        var g = new Grid { Margin = new Thickness(2, first ? 0 : Theme.S3, 0, Theme.S1), ColumnSpacing = Theme.S2 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 5, Height = 5, Fill = Theme.AccentBrush, VerticalAlignment = VerticalAlignment.Center });
        var label = new TextBlock
        {
            Text = text.ToUpperInvariant(), FontFamily = Theme.FontBold, FontWeight = FontWeights.Bold, FontSize = 10.5, CharacterSpacing = 90,
            Foreground = Theme.MediaSecondaryText, VerticalAlignment = VerticalAlignment.Center,
        };
        SetColumn(label, 1);
        g.Children.Add(label);
        var rule = new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Theme.S1, 0, Theme.S2, 0) };
        SetColumn(rule, 2);
        g.Children.Add(rule);
        if (Anim.Enabled)
        {
            var c = Anim.VisualOf(rule).Compositor;
            var (grow, set) = Motions.Value(c, Motion.FadeIn, 0);
            Anim.VisualOf(rule).StartAnimation("Scale", Anim.Expr(c, "Vector3(Clamp(p.v, 0, 1), 1, 1)", ("p", set)));
            grow.SetTarget(1, Motion.FadeIn, 0.08);
        }
        return g;
    }

    /// <summary>
    /// A playlist card: a soft glass gradient with a hairline edge, the cover inset with rounded corners, the name beside
    /// it. Hovering lifts the card a touch, lights its edge in the accent colour, brightens it and brings in the play
    /// button; pressing squashes it. The outer element belongs to the staggered entrance, the inner card to the hover.
    /// </summary>
    private FrameworkElement Tile(SpotifyPlaylist p)
    {
        var tile = new Grid { Background = Theme.TransparentBrush };
        var radius = new CornerRadius(10);
        var sheen = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        sheen.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF), Offset = 0 });
        sheen.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0x0A, 0xFF, 0xFF, 0xFF), Offset = 1 });
        var card = new Grid
        {
            Background = sheen, CornerRadius = radius, BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
        };
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TileHeight) });
        card.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var fill = new Border { Background = Theme.CardHoverBrush, CornerRadius = radius, IsHitTestVisible = false };
        SetColumnSpan(fill, 2);
        card.Children.Add(fill);
        var edge = new Border { BorderBrush = Theme.AccentGlowBrush, BorderThickness = new Thickness(1), CornerRadius = radius, IsHitTestVisible = false };
        SetColumnSpan(edge, 2);
        card.Children.Add(edge);
        // The card's 1 px border takes 2 px of its height: the cover fits inside it with 5 px all round (not cut off).
        var cover = Cover(p.ImageUrl, TileHeight - 12, 7);
        cover.Margin = new Thickness(5);
        cover.HorizontalAlignment = HorizontalAlignment.Center;
        cover.VerticalAlignment = VerticalAlignment.Center;
        card.Children.Add(cover);
        var name = new TextBlock
        {
            Text = p.Name, FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold, FontSize = Theme.FontBody - 0.5,
            Foreground = Theme.PrimaryText, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(Theme.S1 + 2, 0, TilePlaySize + Theme.S3, 0), IsHitTestVisible = false,
        };
        SetColumn(name, 1);
        card.Children.Add(name);
        var play = TilePlayButton(tile, p);
        SetColumn(play, 1);
        card.Children.Add(play);
        tile.Children.Add(card);

        // Hover: brighter fill, accent edge, a 2px lift; press squash on the card itself.
        var c = Anim.VisualOf(card).Compositor;
        var (hover, hset) = Motions.Value(c, Motion.TileHover, 0);
        Anim.VisualOf(fill).StartAnimation("Opacity", Anim.Expr(c, "Clamp(h.v, 0, 1)", ("h", hset)));
        Anim.VisualOf(edge).StartAnimation("Opacity", Anim.Expr(c, "Clamp(h.v, 0, 1) * 0.7", ("h", hset)));
        Anim.VisualOf(card, translation: true).StartAnimation("Translation", Anim.Expr(c, "Vector3(0, -2 * h.v, 0)", ("h", hset)));
        Motions.PressScale(card);
        tile.PointerEntered += (_, _) => hover.SetTarget(1, Motion.TileHover);
        tile.PointerExited += (_, _) => hover.SetTarget(0, Motion.TileHover);
        tile.PointerCanceled += (_, _) => hover.SetTarget(0, Motion.TileHover);

        ToolTipService.SetToolTip(tile, p.Owner is { Length: > 0 } o ? $"{p.Name} · {o}" : p.Name);
        tile.Tapped += (_, e) => { e.Handled = true; _vm.OpenPlaylist(p); };
        return tile;
    }

    /// <summary>
    /// The tile's play button: a round accent button with a soft shadow at the tile's right, hidden until the pointer is
    /// over the tile, then it fades and scales up into place (and squashes when pressed). A click plays the playlist from
    /// the start straight away; the rest of the tile still opens it.
    /// </summary>
    private FrameworkElement TilePlayButton(Grid tile, SpotifyPlaylist p)
    {
        var host = new Grid
        {
            Width = TilePlaySize, Height = TilePlaySize, HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, Theme.S2, 0),
        };
        var shadowHost = new Border { IsHitTestVisible = false };
        host.Children.Add(shadowHost);
        var button = new IconButton(TilePlaySize, 12)
        {
            Icon = Icons.Play, Tooltip = $"Play {p.Name}", Backing = Theme.AccentBrush, Foreground = Theme.OnAccentBrush,
        };
        // The play glyph is drawn right of centre in its 24-unit box (its box centre is ~1.1 px right at this size); nudge
        // it back so it sits centred in the circle, keeping ~0.5 px to the right for the triangle's optical centre.
        button.IconElement.Margin = new Thickness(-1.2, 0, 0, 0);
        button.Click += () => _ = _vm.PlayPlaylistAsync(p);
        host.Children.Add(button);

        var c = Anim.VisualOf(host).Compositor;
        try
        {
            var shadow = SoftShadow.Create(c, TilePlaySize / 2, 8, 0.5, 2);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(shadowHost, shadow);
            shadowHost.SizeChanged += (_, e) => SoftShadow.Layout(shadow, new System.Numerics.Vector2((float)e.NewSize.Width, (float)e.NewSize.Height));
        }
        catch (Exception ex) { App.LogError(ex); }

        var (show, set) = Motions.Value(c, Motion.Pop, 0);
        Motions.CentreOrigin(host);
        var v = Anim.VisualOf(host, translation: true);
        v.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        v.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.6 + 0.4 * p.v, 0.6 + 0.4 * p.v, 1)", ("p", set)));
        v.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, (1 - Clamp(p.v, 0, 1)) * 5, 0)", ("p", set)));
        host.IsHitTestVisible = false;
        void Show(bool on) { host.IsHitTestVisible = on; show.SetTarget(on ? 1 : 0, on ? Motion.Pop : Motion.FadeOut); }
        tile.PointerEntered += (_, _) => Show(true);
        tile.PointerExited += (_, _) => Show(false);
        tile.PointerCanceled += (_, _) => Show(false);
        return host;
    }

    // ---- Search results ---------------------------------------------------------------------------------------
    private void BuildResults()
    {
        _resultStack.Children.Clear();
        for (int i = 0; i < _vm.Results.Count; i++)
        {
            var row = ResultRow(_vm.Results[i], i == 0);
            _resultStack.Children.Add(row);
            if (Anim.Enabled && i < 12) Motions.PopIn(row, i * 0.015);
        }
        _resultScroll.ChangeView(null, 0, null, disableAnimation: true);
        Refresh();
    }

    private FrameworkElement ResultRow(SpotifyTrack t, bool top)
    {
        var row = new Grid { Height = ResultHeight, Background = Theme.TransparentBrush };
        var fill = new Border { Background = Theme.CardHoverBrush, CornerRadius = new CornerRadius(8) };
        row.Children.Add(fill);
        Motions.HoverFade(row, fill);
        var line = new Grid { Margin = new Thickness(Theme.S1, 0, Theme.S1, 0), ColumnSpacing = Theme.S3 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // The cover shows a play glyph over a dark veil while the row is hovered (a click anywhere plays the song).
        var cover = Cover(t.ImageUrl, 38, 6);
        var veil = new Border { Background = new SolidColorBrush(Color.FromArgb(0x8C, 0, 0, 0)), CornerRadius = new CornerRadius(6), IsHitTestVisible = false };
        veil.Child = new VectorIcon { Data = Icons.Play, Size = 14, Foreground = Theme.PrimaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(-1.4, 0, 0, 0) }; // centred (see the tile's play button)
        cover.Children.Add(veil);
        Motions.HoverFade(row, veil);
        cover.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(cover);
        var text = TwoLines(t.Name, t.Artists);
        SetColumn(text, 1);
        line.Children.Add(text);
        var time = new TextBlock { Text = Duration(t.Duration), Style = StyleOf("MediaCaptionText"), Foreground = Theme.MediaTertiaryText, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        SetColumn(time, 2);
        line.Children.Add(time);
        var queue = new IconButton(28, Theme.IconSmall) { Icon = Icons.Plus, Tooltip = "Add to queue", VerticalAlignment = VerticalAlignment.Center };
        queue.Click += () => _ = _vm.QueueAsync(t);
        SetColumn(queue, 3);
        line.Children.Add(queue);
        row.Children.Add(line);
        ToolTipService.SetToolTip(row, top ? $"Play {t.Name} (Enter)" : $"Play {t.Name}");
        Motions.PressScale(row);
        row.Tapped += (_, e) => { e.Handled = true; _ = _vm.PlayTrackAsync(t); };
        return row;
    }

    // ---- Shared bits (also used by the playlist view) ---------------------------------------------------------
    internal static StackPanel TwoLines(string title, string subtitle)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        text.Children.Add(new TextBlock
        {
            Text = title, FontFamily = Theme.FontSemiBold, FontWeight = FontWeights.SemiBold, FontSize = Theme.FontBody,
            Foreground = Theme.PrimaryText, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        });
        text.Children.Add(new TextBlock
        {
            Text = subtitle, FontSize = Theme.FontCaption + 0.5, Foreground = Theme.MediaSecondaryText, Margin = new Thickness(0, 1, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap,
        });
        return text;
    }

    /// <summary>A cover tile: placeholder note, then the cached image (decoded at its drawn size).</summary>
    internal static Grid Cover(string? url, double size, double radius)
    {
        if (url == SpotifyService.LikedSongsCover) return LikedCover(size, radius);
        var g = new Grid { Width = size, Height = size, Background = Theme.TileBrush, CornerRadius = new CornerRadius(radius), IsHitTestVisible = false };
        g.Children.Add(new VectorIcon { Data = Icons.Music, Size = Math.Max(10, size * 0.32), Foreground = Theme.MediaTertiaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
        var brush = new ImageBrush { Stretch = Stretch.UniformToFill, ImageSource = SpotifyArtCache.Peek(url, (int)size) };
        g.Children.Add(new Border { Background = brush });
        if (brush.ImageSource == null && url != null) _ = Fill(brush, url, (int)size);
        return g;
    }

    /// <summary>Liked Songs' cover: the violet-to-mint gradient with a white heart (drawn here: it has no image in the API).</summary>
    private static Grid LikedCover(double size, double radius)
    {
        var gradient = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 1) };
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x45, 0x0A, 0xF5), Offset = 0 });
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0x8E, 0x8E, 0xE5), Offset = 0.55 });
        gradient.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0xFF, 0xC4, 0xEF, 0xD9), Offset = 1 });
        var g = new Grid { Width = size, Height = size, Background = gradient, CornerRadius = new CornerRadius(radius), IsHitTestVisible = false };
        g.Children.Add(new VectorIcon
        {
            Data = HeartButton.HeartData, Size = Math.Max(10, size * 0.4), Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        });
        return g;
    }

    private static async Task Fill(ImageBrush brush, string url, int size)
    {
        if (await SpotifyArtCache.GetAsync(url, size) is { } img) brush.ImageSource = img;
    }

    internal static string Duration(TimeSpan d) => d <= TimeSpan.Zero ? "" : d.TotalHours >= 1 ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}" : $"{(int)d.TotalMinutes}:{d.Seconds:00}";

    private void HideBuiltInClear()
    {
        if (FindNamed(_box, "DeleteButton") is not FrameworkElement b || b.MaxWidth == 0) return;
        b.MaxWidth = 0;
        b.Opacity = 0;
        b.IsHitTestVisible = false;
        if (b is Control c) c.IsTabStop = false;
    }

    private static DependencyObject? FindNamed(DependencyObject root, string name)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name) return fe;
            if (FindNamed(child, name) is { } found) return found;
        }
        return null;
    }

    private static bool IsInside(DependencyObject el, DependencyObject container)
    {
        for (var d = el; d != null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, container)) return true;
        return false;
    }

    private static Style StyleOf(string key) => (Style)Application.Current.Resources[key];
}
