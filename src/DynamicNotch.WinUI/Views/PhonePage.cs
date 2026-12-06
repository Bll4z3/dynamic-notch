using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.RegularExpressions;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.NotchLink;
using DynamicNotch.NotchLink.Protocol;
using DynamicNotch.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using VirtualKey = Windows.System.VirtualKey;

namespace DynamicNotch.Views;

/// <summary>
/// The Phone page (Notch Link chat). Two cards like the Clipboard page: on the left the paired phone (tile, name,
/// connection status, switch between phones, or "pair a phone"); on the right the thread (bubbles, day headers, times,
/// delivered / read ticks, clickable links, older messages on scroll-up) over the message box (Enter sends, Shift+Enter
/// is a new line). Right-click a bubble for Copy / Delete. Files dropped on the page while it shows are queued as
/// pending (sent in Phase 7). A Control, so it can hold keyboard focus while the notch owns it.
/// </summary>
public sealed class PhonePage : UserControl
{
    private const double InfoWidth = 168, BubbleMaxShare = 0.78;
    private const double PhoneArtWidth = 36, PhoneArtHeight = 62, HaloSize = 120;
    private readonly PhoneViewModel _vm;
    private readonly Grid _root = new();
    private readonly Border _infoCard = new(), _chatCard = new(), _dropHint = new();
    private readonly StackPanel _thread = new();
    private readonly Border _chip = new(), _screen = new(), _bar1 = new(), _bar2 = new();
    private readonly Ellipse _halo = new();
    private PillButton _pair = null!;
    private readonly ScrollViewer _scroll = new();
    private readonly TextBox _input;
    private readonly PillButton _send;
    private readonly TextBlock _name = new(), _model = new(), _status = new(), _detail = new(), _empty = new();
    private readonly Ellipse _dot = new();
    private readonly TextButton _switch = new();
    private readonly Dictionary<ChatItem, ChatBubbleView> _views = new();
    private ChatBubbleView? _actionsOpen;
    private bool _stickToBottom = true, _loadingOlder, _pulsing;

    public PhonePage(PhoneViewModel vm)
    {
        _vm = vm;
        IsTabStop = true;
        UseSystemFocusVisuals = false;
        Background = Theme.TransparentBrush;
        Content = _root;
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(InfoWidth) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = Theme.GapS3 });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // ---- Left: the phone, centred in its card ----
        // A small phone illustration (accent halo and lit screen while connected), the name and model, a status chip
        // and when it was last seen. Without a paired phone: the same phone, dimmed, and "Pair a phone".
        Card(_infoCard);
        var info = new StackPanel { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(BuildPhoneArt());

        _name.FontFamily = Theme.FontSemiBold;
        _name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        _name.FontSize = Theme.FontBody + 1;
        _name.Foreground = Theme.PrimaryText;
        _name.TextTrimming = TextTrimming.CharacterEllipsis;
        _name.TextAlignment = TextAlignment.Center;
        _name.HorizontalAlignment = HorizontalAlignment.Center;
        _name.Margin = Theme.GapTopS3;
        info.Children.Add(_name);
        _model.Style = StyleOf("CaptionText");
        _model.Foreground = Theme.TertiaryText;
        _model.TextTrimming = TextTrimming.CharacterEllipsis;
        _model.HorizontalAlignment = HorizontalAlignment.Center;
        info.Children.Add(_model);

        // Status chip: dot + word, in a capsule.
        var chipRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _dot.Width = _dot.Height = 6;
        _dot.VerticalAlignment = VerticalAlignment.Center;
        chipRow.Children.Add(_dot);
        _status.Style = StyleOf("CaptionText");
        _status.Margin = new Thickness(6, 0, 0, 0);
        _status.VerticalAlignment = VerticalAlignment.Center;
        chipRow.Children.Add(_status);
        _chip.Child = chipRow;
        _chip.Height = 22;
        _chip.CornerRadius = new CornerRadius(11);
        _chip.Padding = new Thickness(Theme.S2 + 1, 0, Theme.S3 - 1, 0);
        _chip.Background = Theme.TileBrush;
        _chip.BorderBrush = Theme.TileBorderBrush;
        _chip.BorderThickness = new Thickness(1);
        _chip.HorizontalAlignment = HorizontalAlignment.Center;
        _chip.Margin = Theme.GapTopS3;
        info.Children.Add(_chip);
        _detail.Style = StyleOf("CaptionText");
        _detail.FontSize = Theme.FontCaption - 1;
        _detail.Foreground = Theme.TertiaryText;
        _detail.TextAlignment = TextAlignment.Center;
        _detail.TextWrapping = TextWrapping.Wrap;
        _detail.TextTrimming = TextTrimming.None;
        _detail.HorizontalAlignment = HorizontalAlignment.Center;
        _detail.Margin = new Thickness(0, Theme.S2 - 2, 0, 0);
        info.Children.Add(_detail);

        _switch.SetContent(Icons.Phone, "Switch phone");
        _switch.HorizontalAlignment = HorizontalAlignment.Center;
        _switch.Margin = Theme.GapTopS2;
        _switch.Click += SwitchPhone;
        info.Children.Add(_switch);
        _pair = new PillButton(Icons.Phone, "Pair a phone") { UseAccent = true, Compact = true, HorizontalAlignment = HorizontalAlignment.Center, Margin = Theme.GapTopS3 };
        _pair.Click += _vm.OpenSettings;
        info.Children.Add(_pair);
        _infoCard.Child = info;
        _root.Children.Add(_infoCard);

        // ---- Right: the thread over the message box ----
        Card(_chatCard);
        Grid.SetColumn(_chatCard, 2);
        var chat = new Grid();
        chat.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        chat.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.HorizontalScrollMode = ScrollMode.Disabled;
        _scroll.IsTabStop = false;
        _thread.Padding = new Thickness(0, 0, 0, Theme.S1);
        _scroll.Content = _thread;
        chat.Children.Add(_scroll);
        _empty.Style = StyleOf("CaptionText");
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.TextAlignment = TextAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        chat.Children.Add(_empty);

        var inputRow = new Grid { Margin = Theme.GapTopS2 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _input = Input();
        inputRow.Children.Add(_input);
        _send = new PillButton(Icons.ArrowUp, "Send") { UseAccent = true, Margin = Theme.GapLeftS2, VerticalAlignment = VerticalAlignment.Bottom };
        _send.Click += Send;
        Grid.SetColumn(_send, 1);
        inputRow.Children.Add(_send);
        Grid.SetRow(inputRow, 1);
        chat.Children.Add(inputRow);

        // While files hover over the page: an accent outline and a hint over the thread.
        _dropHint.CornerRadius = Theme.RadiusSmall;
        _dropHint.BorderBrush = Theme.AccentBrush;
        _dropHint.BorderThickness = new Thickness(1.5);
        _dropHint.Background = Theme.CardBrush;
        _dropHint.Opacity = 0;
        _dropHint.IsHitTestVisible = false;
        var hint = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        hint.Children.Add(new VectorIcon { Data = Icons.Upload, Size = Theme.IconMedium, Foreground = Theme.AccentBrush, HorizontalAlignment = HorizontalAlignment.Center });
        _dropHintText = new TextBlock { Style = StyleOf("CaptionText"), Margin = Theme.GapTopS2, HorizontalAlignment = HorizontalAlignment.Center };
        hint.Children.Add(_dropHintText);
        _dropHint.Child = hint;
        chat.Children.Add(_dropHint);
        _chatCard.Child = chat;
        _root.Children.Add(_chatCard);

        _scroll.ViewChanged += (_, e) =>
        {
            if (e.IsIntermediate) return;
            _stickToBottom = _scroll.VerticalOffset >= _scroll.ScrollableHeight - 4;
            if (_scroll.VerticalOffset < 40) _ = LoadOlderAsync();
        };
        _thread.SizeChanged += (_, _) => { if (_stickToBottom) ScrollToEnd(); };
        _thread.SizeChanged += (_, e) => { if (e.NewSize.Width != e.PreviousSize.Width) foreach (var v in _views.Values) v.SetColumnWidth(e.NewSize.Width * BubbleMaxShare); };
        // A click anywhere else closes an open Copy / Delete row.
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (_actionsOpen is { } open && !open.IsInActions(e.OriginalSource as DependencyObject)) CloseActions();
        }), handledEventsToo: true);

        foreach (var item in _vm.Items) AddView(item, _thread.Children.Count, animate: false);
        _vm.Items.CollectionChanged += OnItemsChanged;
        _vm.PropertyChanged += OnVmChanged;
        OnVmChanged(null, new PropertyChangedEventArgs(""));
    }

    private readonly TextBlock _dropHintText;

    /// <summary>Raised when the user clicks into the message box (the window then takes keyboard focus).</summary>
    public event Action? FocusRequested;

    /// <summary>Blocks for the staggered entrance.</summary>
    public IEnumerable<(FrameworkElement element, int order)> StaggerBlocks =>
        new (FrameworkElement, int)[] { (_infoCard, 1), (_chatCard, 2) };

    // ---- Focus ---------------------------------------------------------------------------------
    public bool HasTextFocus => _input.FocusState != FocusState.Unfocused;
    public bool HasText => _input.Text.Length > 0;

    public void FocusInput()
    {
        void Go()
        {
            if (_input.Focus(FocusState.Programmatic)) _input.SelectionStart = _input.Text.Length;
        }
        if (_input.IsLoaded && _input.ActualWidth > 0) Go();
        else DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, Go);
    }

    /// <summary>Drops keyboard focus from the message box (the notch is handing focus back).</summary>
    public void ClearFocus()
    {
        if (XamlRoot == null) return;
        Focus(FocusState.Programmatic);
    }

    /// <summary>The page went off screen: close any open Copy / Delete row.</summary>
    public void OnHidden() => CloseActions();

    /// <summary>Files are being dragged over the page (the window decides; drops then queue here).</summary>
    public void SetDropActive(bool active)
    {
        _dropHintText.Text = $"Drop to send to {(_vm.DeviceName.Length > 0 ? _vm.DeviceName : "your phone")}";
        if (Motion.LowPower || !Anim.Enabled) { _dropHint.Opacity = active ? 1 : 0; return; }
        var v = Anim.VisualOf(_dropHint);
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, active ? 1 : 0);
        a.Duration = TimeSpan.FromMilliseconds(160);
        v.StartAnimation("Opacity", a);
    }

    // ---- View model ----------------------------------------------------------------------------
    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        string? n = e.PropertyName;
        bool all = string.IsNullOrEmpty(n);
        if (all || n is nameof(PhoneViewModel.HasDevice) or nameof(PhoneViewModel.DeviceName) or nameof(PhoneViewModel.PairedDevices)
            or nameof(PhoneViewModel.DeviceModel) or nameof(PhoneViewModel.DetailText))
        {
            bool has = _vm.HasDevice;
            _name.Text = has ? _vm.DeviceName : "No phone paired";
            _model.Text = _vm.DeviceModel;
            _model.Visibility = has && _vm.DeviceModel.Length > 0 && _vm.DeviceModel != _vm.DeviceName ? Visibility.Visible : Visibility.Collapsed;
            _chip.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            _detail.Text = has ? _vm.DetailText : "Pair Notch Link on your phone to chat with it here";
            _detail.Visibility = _detail.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _pair.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            _switch.Visibility = _vm.PairedDevices.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _input.IsEnabled = has && !_vm.HistoryUnavailable;
            _input.PlaceholderText = has ? $"Message {_vm.DeviceName}" : "Pair a phone to send messages";
            UpdateEmpty();
            UpdateSend();
        }
        if (all || n is nameof(PhoneViewModel.Status) or nameof(PhoneViewModel.StatusText) or nameof(PhoneViewModel.HasDevice))
        {
            var status = _vm.Status;
            bool on = status == PhoneLinkStatus.Connected;
            _status.Text = _vm.StatusText;
            _status.Foreground = on ? Theme.PrimaryText : Theme.SecondaryText;
            _dot.Fill = status switch
            {
                PhoneLinkStatus.Connected => Theme.AccentBrush,
                PhoneLinkStatus.Reconnecting => Theme.SecondaryText,
                _ => Theme.TertiaryText,
            };
            SetPulse(status == PhoneLinkStatus.Reconnecting);
            // The illustration: lit (accent screen and halo) while connected, dim otherwise.
            _screen.Background = on ? Theme.AccentSubtleBrush : Theme.CardBrush;
            _bar1.Background = on ? Theme.AccentBrush : Theme.TileBorderBrush;
            _bar2.Background = on ? Theme.PrimaryText : Theme.TileBorderBrush;
            _bar2.Opacity = on ? 0.55 : 1;
            FadeTo(_halo, on ? 1 : status == PhoneLinkStatus.Reconnecting && _vm.HasDevice ? 0.25 : 0, animate: !all);
        }
    }

    private void UpdateEmpty()
    {
        _empty.Text = _vm.HistoryUnavailable ? "Chat history couldn't be opened (see the Notch Link log)"
            : !_vm.HasDevice ? "Messages with your phone show up here"
            : $"No messages yet. Say hi to {_vm.DeviceName}";
        _empty.Visibility = _vm.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSend() => _send.Active = _vm.HasDevice && _input.Text.Trim().Length > 0;

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems != null:
            {
                bool atEnd = e.NewStartingIndex >= _thread.Children.Count;
                int i = e.NewStartingIndex;
                foreach (ChatItem item in e.NewItems) AddView(item, i++, animate: atEnd);
                if (atEnd && (_stickToBottom || e.NewItems.Cast<ChatItem>().Any(x => x.Outgoing)))
                {
                    _stickToBottom = true;
                    ScrollToEnd();
                }
                break;
            }
            case NotifyCollectionChangedAction.Remove when e.OldItems != null:
                foreach (ChatItem item in e.OldItems)
                    if (_views.Remove(item, out var view)) { view.Detach(); _thread.Children.Remove(view); if (_actionsOpen == view) _actionsOpen = null; }
                break;
            default:
                foreach (var v in _views.Values) v.Detach();
                _views.Clear();
                _thread.Children.Clear();
                _actionsOpen = null;
                foreach (var item in _vm.Items) AddView(item, _thread.Children.Count, animate: false);
                _stickToBottom = true;
                ScrollToEnd();
                break;
        }
        UpdateEmpty();
    }

    private void AddView(ChatItem item, int index, bool animate)
    {
        var view = new ChatBubbleView(item, this, _thread.ActualWidth > 0 ? _thread.ActualWidth * BubbleMaxShare : 330);
        _views[item] = view;
        _thread.Children.Insert(Math.Min(index, _thread.Children.Count), view);
        if (animate) view.PopIn();
    }

    /// <summary>Near the top: load the next older page and keep the same bubbles under the eye.</summary>
    private async Task LoadOlderAsync()
    {
        if (_loadingOlder || !_vm.HasMore) return;
        _loadingOlder = true;
        try
        {
            double before = _scroll.ExtentHeight;
            int added = await _vm.LoadOlderAsync();
            if (added == 0) return;
            _thread.UpdateLayout();
            _scroll.ChangeView(null, _scroll.VerticalOffset + (_scroll.ExtentHeight - before), null, disableAnimation: true);
        }
        finally { _loadingOlder = false; }
    }

    private void ScrollToEnd() =>
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => _scroll.ChangeView(null, _scroll.ScrollableHeight, null, disableAnimation: true));

    private async void Send()
    {
        string text = _input.Text;
        if (!_vm.HasDevice || text.Trim().Length == 0) return;
        _input.Text = "";
        _stickToBottom = true;
        if (!await _vm.SendAsync(text)) _input.Text = text; // nothing stored: give the text back
    }

    private void SwitchPhone()
    {
        var all = _vm.PairedDevices;
        if (all.Count < 2) return;
        int i = all.ToList().FindIndex(d => d.DeviceId == _vm.DeviceId);
        _vm.SelectDevice(all[(i + 1) % all.Count].DeviceId);
    }

    // ---- Copy / Delete -------------------------------------------------------------------------
    internal void ToggleActions(ChatBubbleView view)
    {
        bool open = _actionsOpen != view;
        CloseActions();
        if (!open) return;
        _actionsOpen = view;
        view.ShowActions(true);
    }

    private void CloseActions()
    {
        _actionsOpen?.ShowActions(false);
        _actionsOpen = null;
    }

    internal void Copy(ChatItem item)
    {
        CloseActions();
        var m = item.Message;
        string text = m.Kind switch
        {
            MessageKinds.Link => string.IsNullOrWhiteSpace(m.Text) ? m.Url ?? "" : $"{m.Url}\n{m.Text}",
            MessageKinds.File => m.FileName ?? "",
            _ => m.Text ?? "",
        };
        if (text.Length == 0) return;
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    internal async void Delete(ChatItem item)
    {
        CloseActions();
        try { await _vm.DeleteAsync(item); }
        catch (Exception ex) { App.LogError(ex); }
    }

    // ---- Building blocks -----------------------------------------------------------------------
    internal static Style StyleOf(string key) => (Style)Application.Current.Resources[key];

    private static void Card(Border card)
    {
        card.Background = Theme.CardBrush;
        card.BorderBrush = Theme.CardBorderBrush;
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = Theme.Radius;
        card.Padding = Theme.CardPadding;
    }

    /// <summary>
    /// The phone illustration: a soft accent halo behind (shown while connected), the body with a hairline edge, its
    /// screen with the camera pill and two little message bars (one in the accent: a chat).
    /// </summary>
    private FrameworkElement BuildPhoneArt()
    {
        var art = new Grid { Width = PhoneArtWidth, Height = PhoneArtHeight, HorizontalAlignment = HorizontalAlignment.Center };
        _halo.Width = _halo.Height = HaloSize;
        _halo.Fill = Theme.AccentHaloBrush;
        _halo.Opacity = 0;
        _halo.IsHitTestVisible = false;
        _halo.HorizontalAlignment = HorizontalAlignment.Center;
        _halo.VerticalAlignment = VerticalAlignment.Center;
        _halo.Margin = new Thickness(-(HaloSize - PhoneArtWidth) / 2, -(HaloSize - PhoneArtHeight) / 2, -(HaloSize - PhoneArtWidth) / 2, -(HaloSize - PhoneArtHeight) / 2);
        art.Children.Add(_halo);

        var body = new Border
        {
            CornerRadius = new CornerRadius(9), Background = Theme.TileBrush, BorderBrush = Theme.TileBorderBrush,
            BorderThickness = new Thickness(1.5), Padding = new Thickness(3),
        };
        var screen = new Grid();
        _screen.CornerRadius = new CornerRadius(6);
        screen.Children.Add(_screen);
        screen.Children.Add(new Border
        {
            Width = 9, Height = 3, CornerRadius = new CornerRadius(1.5), Background = Theme.TertiaryText,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0),
        });
        var bars = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4, 0, 4, 6), Spacing = 3 };
        _bar2.Width = 16; _bar2.Height = 4; _bar2.CornerRadius = new CornerRadius(2); _bar2.HorizontalAlignment = HorizontalAlignment.Left;
        _bar1.Width = 13; _bar1.Height = 4; _bar1.CornerRadius = new CornerRadius(2); _bar1.HorizontalAlignment = HorizontalAlignment.Right;
        bars.Children.Add(_bar2);
        bars.Children.Add(_bar1);
        screen.Children.Add(bars);
        body.Child = screen;
        art.Children.Add(body);
        return art;
    }

    /// <summary>Opacity to a value: a short compositor fade, or at once (first layout, performance mode).</summary>
    private static void FadeTo(UIElement el, double to, bool animate)
    {
        var v = Anim.VisualOf(el);
        if (!animate || Motion.LowPower || !Anim.Enabled) { v.StopAnimation("Opacity"); v.Opacity = (float)to; el.Opacity = 1; return; }
        el.Opacity = 1;
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, (float)to);
        a.Duration = TimeSpan.FromMilliseconds(280);
        v.StartAnimation("Opacity", a);
    }

    /// <summary>The message box: the Ask input look (capsule, hairline border that brightens on focus). Enter sends.</summary>
    private TextBox Input()
    {
        var box = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = Theme.Font,
            FontSize = Theme.FontBody,
            Padding = Theme.AskInputPadding,
            MinHeight = Theme.AskInputMinHeight,
            MaxHeight = Theme.AskInputMaxHeight,
            VerticalAlignment = VerticalAlignment.Bottom,
            SelectionHighlightColor = Theme.AccentBrush,
            IsSpellCheckEnabled = false,
            MaxLength = ChatMessage.MaxTextBytes / 2, // comfortably under the 64 KiB a message carries
        };
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        InputStyle.Apply(box);
        box.TextChanged += (_, _) => UpdateSend();
        box.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            bool shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (shift) return; // Shift+Enter: a new line
            e.Handled = true;
            Send();
        };
        box.AddHandler(PointerPressedEvent, new PointerEventHandler((_, _) => FocusRequested?.Invoke()), handledEventsToo: true);
        box.GotFocus += (_, _) => FocusRequested?.Invoke();
        return box;
    }

    /// <summary>The status dot breathes while the phone is away (a looping compositor animation; still in performance mode).</summary>
    private void SetPulse(bool on)
    {
        on &= Anim.Enabled && !Motion.LowPower;
        if (on == _pulsing) return;
        _pulsing = on;
        var v = Anim.VisualOf(_dot);
        if (!on) { v.StopAnimation("Opacity"); v.Opacity = 1; return; }
        var c = v.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        var linear = c.CreateLinearEasingFunction();
        const int keys = 24;
        for (int i = 0; i <= keys; i++)
        {
            double p = (double)i / keys;
            a.InsertKeyFrame((float)p, (float)(0.35 + 0.65 * (0.5 + 0.5 * Math.Cos(2 * Math.PI * p))), linear);
        }
        a.Duration = TimeSpan.FromSeconds(Motion.ThinkingPulsePeriod);
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        v.StartAnimation("Opacity", a);
    }
}

/// <summary>
/// One message in the thread: an optional day header, the bubble (mine on the right in the accent, the phone's on the
/// left in the card tone), and under the last bubble of a run the time and, for mine, the delivery ticks. Right-click
/// shows Copy / Delete under it.
/// </summary>
internal sealed class ChatBubbleView : StackPanel
{
    private static readonly Regex UrlPattern = new(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly PhonePage _page;
    private readonly TextBlock _day = new(), _time = new();
    private readonly Border _bubble = new();
    private readonly Grid _ticks = new();
    private readonly StackPanel _meta = new() { Orientation = Orientation.Horizontal }, _actions = new() { Orientation = Orientation.Horizontal };

    public ChatBubbleView(ChatItem item, PhonePage page, double columnWidth)
    {
        Item = item;
        _page = page;
        bool mine = item.Outgoing;
        var align = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;

        _day.Style = PhonePage.StyleOf("CaptionText");
        _day.HorizontalAlignment = HorizontalAlignment.Center;
        _day.Margin = new Thickness(0, Theme.S2, 0, Theme.S1);
        Children.Add(_day);

        _bubble.HorizontalAlignment = align;
        _bubble.CornerRadius = Theme.RadiusSmall;
        _bubble.Padding = new Thickness(Theme.S3 - 2, Theme.S2 - 1, Theme.S3 - 2, Theme.S2);
        _bubble.Background = mine ? Theme.AccentBrush : Theme.QuestionCardBrush;
        _bubble.Child = BuildContent(item.Message, mine);
        _bubble.MaxWidth = columnWidth;
        _bubble.RightTapped += (_, e) => { e.Handled = true; _page.ToggleActions(this); };
        Children.Add(_bubble);

        _meta.HorizontalAlignment = align;
        _meta.Margin = new Thickness(Theme.S1, 2, Theme.S1, 0);
        _time.Style = PhonePage.StyleOf("CaptionText");
        _time.FontSize = Theme.FontCaption - 1;
        _time.Text = item.Time.ToString("t");
        _meta.Children.Add(_time);
        if (mine)
        {
            _ticks.Margin = Theme.GapLeftS1;
            _ticks.VerticalAlignment = VerticalAlignment.Center;
            _meta.Children.Add(_ticks);
        }
        Children.Add(_meta);

        _actions.HorizontalAlignment = align;
        _actions.Margin = new Thickness(0, Theme.S1, 0, Theme.S1);
        _actions.Visibility = Visibility.Collapsed;
        var copy = new PillButton(Icons.Copy, "Copy", quiet: true) { Compact = true };
        copy.Click += () => _page.Copy(Item);
        var delete = new PillButton(Icons.Delete, "Delete", quiet: true) { Compact = true, Margin = Theme.GapLeftS2 };
        delete.Click += () => _page.Delete(Item);
        _actions.Children.Add(copy);
        _actions.Children.Add(delete);
        Children.Add(_actions);

        item.PropertyChanged += OnItemChanged;
        Update(all: true);
    }

    public ChatItem Item { get; }

    public void Detach() => Item.PropertyChanged -= OnItemChanged;

    public void SetColumnWidth(double width) => _bubble.MaxWidth = width;

    public void ShowActions(bool show) => _actions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    public bool IsInActions(DependencyObject? d)
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, _actions) || ReferenceEquals(d, _bubble)) return true;
        return false;
    }

    public void PopIn()
    {
        if (Motion.LowPower) return;
        Motions.PopIn(_bubble);
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => Update(all: false, e.PropertyName);

    private void Update(bool all, string? name = null)
    {
        if (all || name == nameof(ChatItem.DayHeader))
        {
            _day.Text = Item.DayHeader ?? "";
            _day.Visibility = Item.DayHeader != null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (all || name is nameof(ChatItem.GroupStart) or nameof(ChatItem.GroupEnd) or nameof(ChatItem.DayHeader))
        {
            Margin = new Thickness(0, Item.GroupStart && Item.DayHeader == null ? Theme.S2 : 2, 0, 0);
            _meta.Visibility = Item.GroupEnd || IsPendingFile ? Visibility.Visible : Visibility.Collapsed;
        }
        if (all || name == nameof(ChatItem.State)) UpdateTicks();
    }

    private bool IsPendingFile => Item.Outgoing && Item.State == ChatStates.PendingFile;

    /// <summary>Clock = waiting to go out, ✓ = sent, ✓✓ = delivered, accent ✓✓ = read, "Pending" = a file for Phase 7.</summary>
    private void UpdateTicks()
    {
        if (!Item.Outgoing) return;
        _ticks.Children.Clear();
        string state = Item.State;
        const double size = Theme.IconSmall - 3;
        switch (state)
        {
            case ChatStates.Queued:
                _ticks.Children.Add(new VectorIcon { Data = Icons.Clock, Size = size, Foreground = Theme.TertiaryText });
                ToolTipService.SetToolTip(_ticks, "Waiting for the phone to connect");
                break;
            case ChatStates.Sent:
                _ticks.Children.Add(new VectorIcon { Data = Icons.Check, Size = size, Foreground = Theme.TertiaryText });
                ToolTipService.SetToolTip(_ticks, "Sent");
                break;
            case ChatStates.Delivered:
            case ChatStates.Read:
                var brush = state == ChatStates.Read ? Theme.AccentReadableBrush : Theme.TertiaryText;
                _ticks.Width = size + 5;
                _ticks.Children.Add(new VectorIcon { Data = Icons.Check, Size = size, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Left });
                _ticks.Children.Add(new VectorIcon { Data = Icons.Check, Size = size, Foreground = brush, HorizontalAlignment = HorizontalAlignment.Right });
                ToolTipService.SetToolTip(_ticks, state == ChatStates.Read ? "Read" : "Delivered");
                break;
            case ChatStates.PendingFile:
                _ticks.Children.Add(new TextBlock { Text = "Pending", Style = PhonePage.StyleOf("CaptionText"), FontSize = Theme.FontCaption - 1 });
                ToolTipService.SetToolTip(_ticks, "File transfer arrives in a later update");
                break;
        }
    }

    // ---- Content -------------------------------------------------------------------------------
    private static FrameworkElement BuildContent(ChatMessage m, bool mine)
    {
        var fg = mine ? Theme.OnAccentBrush : Theme.PrimaryText;
        var linkFg = mine ? Theme.OnAccentBrush : Theme.AccentReadableBrush;
        switch (m.Kind)
        {
            case MessageKinds.Text:
                return Paragraph(m.Text ?? "", fg, linkFg);
            case MessageKinds.Link:
            {
                var stack = new StackPanel();
                if (!string.IsNullOrWhiteSpace(m.Title))
                    stack.Children.Add(new TextBlock { Text = m.Title, Foreground = fg, FontFamily = Theme.FontSemiBold, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = Theme.FontBody, TextWrapping = TextWrapping.Wrap });
                var link = new TextBlock { FontFamily = Theme.Font, FontSize = Theme.FontBody, TextWrapping = TextWrapping.Wrap };
                link.Inlines.Add(Link(m.Url ?? "", m.Url ?? "", linkFg));
                stack.Children.Add(link);
                if (!string.IsNullOrWhiteSpace(m.Text)) { var note = Paragraph(m.Text!, fg, linkFg); note.Margin = Theme.GapTopS1; stack.Children.Add(note); }
                return stack;
            }
            case MessageKinds.File:
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new VectorIcon { Data = Icons.File, Size = Theme.IconMedium, Foreground = fg, VerticalAlignment = VerticalAlignment.Center });
                var text = new StackPanel { Margin = Theme.GapLeftS2 };
                text.Children.Add(new TextBlock { Text = m.FileName ?? "File", Foreground = fg, FontFamily = Theme.FontMedium, FontSize = Theme.FontBody, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = FileSize(m.FileSize), Foreground = fg, Opacity = 0.75, FontFamily = Theme.Font, FontSize = Theme.FontCaption });
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                return row;
            }
            default:
                return new TextBlock { Text = "Unsupported message, update the app", Foreground = fg, Opacity = 0.75, FontStyle = Windows.UI.Text.FontStyle.Italic, FontFamily = Theme.Font, FontSize = Theme.FontBody, TextWrapping = TextWrapping.Wrap };
        }
    }

    /// <summary>Text with every http(s) URL in it as a clickable link.</summary>
    private static TextBlock Paragraph(string text, Brush fg, Brush linkFg)
    {
        var block = new TextBlock { Foreground = fg, FontFamily = Theme.Font, FontSize = Theme.FontBody, TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
        int at = 0;
        foreach (Match match in UrlPattern.Matches(text))
        {
            string url = match.Value.TrimEnd('.', ',', ')', '!', '?', ';', ':', '\'', '"');
            if (match.Index > at) block.Inlines.Add(new Run { Text = text[at..match.Index] });
            block.Inlines.Add(Link(url, url, linkFg));
            at = match.Index + url.Length;
        }
        if (at < text.Length) block.Inlines.Add(new Run { Text = text[at..] });
        return block;
    }

    private static Hyperlink Link(string url, string label, Brush fg)
    {
        var link = new Hyperlink { Foreground = fg, UnderlineStyle = UnderlineStyle.Single };
        link.Inlines.Add(new Run { Text = label });
        if (ChatMessage.IsWebUrl(url)) link.Click += async (_, _) =>
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); }
            catch (Exception ex) { App.LogError(ex); }
        };
        ToolTipService.SetToolTip(link, url);
        return link;
    }

    private static string FileSize(long? bytes) => bytes switch
    {
        null => "",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };
}
