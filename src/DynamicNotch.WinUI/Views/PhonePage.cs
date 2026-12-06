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
    private const double InfoWidth = 168;
    private const double PhoneArtWidth = 36, PhoneArtHeight = 62, HaloSize = 120;
    private readonly PhoneViewModel _vm;
    private readonly Grid _root = new();
    private readonly Border _infoCard = new(), _chatCard = new(), _dropHint = new();
    private readonly Border _chip = new(), _screen = new(), _bar1 = new(), _bar2 = new();
    private readonly Ellipse _halo = new();
    private PillButton _pair = null!;
    private readonly TextBox _input;
    private readonly PillButton _send;
    private readonly IconButton _attach;
    private readonly TextBlock _name = new(), _model = new(), _status = new(), _detail = new(), _empty = new();
    private readonly Ellipse _dot = new();
    private readonly TextButton _switch = new();
    private bool _pulsing;
    private readonly ChatThreadView _threadView;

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
        _threadView = new ChatThreadView(vm);
        chat.Children.Add(_threadView);
        _empty.Style = StyleOf("CaptionText");
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.VerticalAlignment = VerticalAlignment.Center;
        _empty.TextAlignment = TextAlignment.Center;
        _empty.TextWrapping = TextWrapping.Wrap;
        _empty.IsHitTestVisible = false;
        chat.Children.Add(_empty);

        // Message bar: + (send files) · message box · Send.
        var inputRow = new Grid { Margin = Theme.GapTopS2 };
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _attach = new IconButton(Theme.AskInputMinHeight, Theme.IconMedium)
        {
            Icon = Icons.Plus, Foreground = Theme.PrimaryText, Backing = Theme.TileBrush, Tooltip = "Send files",
            Radius = new CornerRadius(Theme.AskInputMinHeight / 2), Margin = Theme.GapRightS2, VerticalAlignment = VerticalAlignment.Bottom,
        };
        _attach.Click += () => { if (_vm.HasDevice && !_vm.HistoryUnavailable) AttachRequested?.Invoke(); };
        inputRow.Children.Add(_attach);
        _input = Input();
        Grid.SetColumn(_input, 1);
        inputRow.Children.Add(_input);
        _send = new PillButton(Icons.ArrowUp, "Send") { UseAccent = true, Margin = Theme.GapLeftS2, VerticalAlignment = VerticalAlignment.Bottom };
        _send.Click += Send;
        Grid.SetColumn(_send, 2);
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

        _vm.Items.CollectionChanged += (_, _) => UpdateEmpty();
        _vm.PropertyChanged += OnVmChanged;
        OnVmChanged(null, new PropertyChangedEventArgs(""));
    }

    private readonly TextBlock _dropHintText;

    /// <summary>The + in the message bar: the window opens the file picker (it owns the window handle).</summary>
    public event Action? AttachRequested;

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
    public void OnHidden() => _threadView.CloseActions();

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
            _attach.Enabled = has && !_vm.HistoryUnavailable;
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

    private async void Send()
    {
        string text = _input.Text;
        if (!_vm.HasDevice || text.Trim().Length == 0) return;
        _input.Text = "";
        if (!await _vm.SendAsync(text)) _input.Text = text; // nothing stored: give the text back
    }

    private void SwitchPhone()
    {
        var all = _vm.PairedDevices;
        if (all.Count < 2) return;
        int i = all.ToList().FindIndex(d => d.DeviceId == _vm.DeviceId);
        _vm.SelectDevice(all[(i + 1) % all.Count].DeviceId);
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
