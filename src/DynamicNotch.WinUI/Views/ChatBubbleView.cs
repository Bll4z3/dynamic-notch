using System.ComponentModel;
using System.Numerics;
using System.Text.RegularExpressions;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.NotchLink;
using DynamicNotch.NotchLink.Protocol;
using DynamicNotch.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace DynamicNotch.Views;

/// <summary>
/// One row of the Phone page's thread: an optional day header, the bubble (mine on the right in the accent, the phone's
/// on the left in the card tone) and, under the last bubble of a group, the time and (mine) the delivery ticks; right-click
/// shows Copy / Delete under it. Recycled by the thread's virtualising list: <see cref="Bind"/> shows another message in
/// the same view. Corners follow the group (round outside, tight where bubbles of a group meet, a tail on the last one)
/// and change with a cross-fade between two background layers. The entrance (slide from its side, rise, fade, grow) is a
/// compositor spring on <see cref="_body"/>, so the row container itself stays free for the thread's Offset glide.
/// </summary>
internal sealed class ChatBubbleView : StackPanel
{
    private static readonly Regex UrlPattern = new(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly ChatThreadView _thread;
    private readonly TextBlock _day = new(), _time = new();
    private readonly Grid _body = new(), _bubble = new(), _ticks = new();
    private readonly Border _bgA = new(), _bgB = new(), _hover = new(), _content = new();
    private readonly StackPanel _meta = new() { Orientation = Orientation.Horizontal }, _actions = new() { Orientation = Orientation.Horizontal };
    private readonly CompositionPropertySet _p;
    private readonly CompSpring _enter, _press;
    private readonly PillButton _copy;
    private readonly List<Border> _actionSlots = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _copiedClose, _actionsHide;
    private Border _bgShown;
    private ChatItem? _item;
    private ChatFileView? _file;
    private readonly PillButton _folder;
    private CornerRadius _corners;

    public ChatBubbleView(ChatThreadView thread)
    {
        _thread = thread;
        _bgShown = _bgA;

        _day.Style = PhonePage.StyleOf("CaptionText");
        _day.HorizontalAlignment = HorizontalAlignment.Center;
        _day.Margin = new Thickness(0, Theme.S2, 0, Theme.S1);
        Children.Add(_day);

        // Bubble: two background layers (for the corner cross-fade) under the content.
        _bgB.Opacity = 0;
        _bubble.Children.Add(_bgA);
        _bubble.Children.Add(_bgB);
        // A soft lighten that springs in under the pointer: says the bubble answers clicks (right-click, open a file).
        _hover.IsHitTestVisible = false;
        _bubble.Children.Add(_hover);
        Motions.HoverFade(_bubble, _hover);
        _content.Padding = new Thickness(Theme.S3 - 2, Theme.S2 - 1, Theme.S3 - 2, Theme.S2);
        _bubble.Children.Add(_content);
        _bubble.RightTapped += (_, e) => { e.Handled = true; if (_item != null) _thread.ToggleActions(this); };
        // Pressing (either button) squashes the bubble a touch toward its tail; letting go springs it back with a hint of bounce.
        _bubble.PointerPressed += (_, _) => { if (!PhoneMotion.Plain) _press.SetTarget(PressScale, Motion.Press); };
        _bubble.PointerReleased += (_, _) => _press.SetTarget(1, Motion.Pop);
        _bubble.PointerExited += (_, _) => _press.SetTarget(1, Motion.Pop);
        _bubble.PointerCaptureLost += (_, _) => _press.SetTarget(1, Motion.Pop);
        _body.Children.Add(_bubble);
        Children.Add(_body);

        _meta.Margin = new Thickness(Theme.S1, 2, Theme.S1, 0);
        _time.Style = PhonePage.StyleOf("CaptionText");
        _time.FontSize = Theme.FontCaption - 1;
        _meta.Children.Add(_time);
        _ticks.Margin = Theme.GapLeftS1;
        _ticks.VerticalAlignment = VerticalAlignment.Center;
        _meta.Children.Add(_ticks);
        Children.Add(_meta);

        _actions.Margin = new Thickness(0, Theme.S1, 0, Theme.S1);
        _actions.Visibility = Visibility.Collapsed;
        _copy = new PillButton(Icons.Copy, "Copy", quiet: true) { Compact = true };
        _copy.Click += Copied;
        _folder = new PillButton(Icons.Folder, "Show in folder", quiet: true) { Compact = true };
        _folder.Click += () => { if (_file?.OpenablePath() is { } path) _thread.ShowInFolder(path); };
        var delete = new PillButton(Icons.Delete, "Delete", quiet: true) { Compact = true };
        delete.Click += () => { if (_item != null) _thread.Delete(_item); };
        // Each button sits in its own slot, so the row can pop them in one after another (the buttons keep their own press squash).
        foreach (var b in new FrameworkElement[] { _copy, _folder, delete })
        {
            var slot = new Border { Child = b, Margin = _actionSlots.Count == 0 ? new Thickness(0) : Theme.GapLeftS2 };
            _actionSlots.Add(slot);
            _actions.Children.Add(slot);
        }
        Children.Add(_actions);
        var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _copiedClose = q.CreateTimer();
        _copiedClose.IsRepeating = false;
        _copiedClose.Interval = TimeSpan.FromMilliseconds(750);
        _copiedClose.Tick += (_, _) => { _copiedClose.Stop(); _thread.CloseActions(); };
        _actionsHide = q.CreateTimer();
        _actionsHide.IsRepeating = false;
        _actionsHide.Tick += (_, _) => { _actionsHide.Stop(); _actions.Visibility = Visibility.Collapsed; };

        // Entrance, on the body's visual: v goes 0 → 1; dx / dy / s0 say where it comes from.
        var visual = Anim.VisualOf(_body, translation: true);
        var c = visual.Compositor;
        _p = c.CreatePropertySet();
        _p.InsertScalar("dx", 0);
        _p.InsertScalar("dy", 0);
        _p.InsertScalar("s0", 1);
        _enter = new CompSpring(_p, "v", PhoneMotion.Arrive, 1);
        _press = new CompSpring(_p, "k", Motion.Press, 1); // the press squash, multiplied into the same scale
        visual.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", _p)));
        visual.StartAnimation("Translation", Anim.Expr(c, "Vector3((1 - p.v) * p.dx, (1 - p.v) * p.dy, 0)", ("p", _p)));
        visual.StartAnimation("Scale", Anim.Expr(c, "Vector3((p.s0 + (1 - p.s0) * p.v) * p.k, (p.s0 + (1 - p.s0) * p.v) * p.k, 1)", ("p", _p)));
        _body.SizeChanged += (_, _) => UpdateGrowOrigin();
    }

    public ChatItem? Item => _item;

    /// <summary>Shows <paramref name="item"/> in this view (a fresh one, or a recycled one scrolled back in). No animation.</summary>
    public void Bind(ChatItem item, double columnWidth)
    {
        Unbind();
        _item = item;
        bool mine = item.Outgoing;
        var align = mine ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        _body.HorizontalAlignment = _meta.HorizontalAlignment = _actions.HorizontalAlignment = align;
        var fill = mine ? Theme.AccentBrush : Theme.QuestionCardBrush;
        _bgA.Background = _bgB.Background = fill;
        _file = item.Message.Kind == MessageKinds.File ? new ChatFileView(_thread, item) : null;
        _content.Child = _file ?? BuildContent(item.Message, mine);
        _body.MaxWidth = columnWidth;
        _time.Text = item.Time.ToString("t");
        _ticks.Visibility = mine ? Visibility.Visible : Visibility.Collapsed;
        _hover.Background = mine ? HoverOnAccent : HoverOnCard;
        ShowActions(false, animate: false);
        _enter.Snap(1);
        _press.Snap(1);
        item.PropertyChanged += OnItemChanged;
        Update(all: true, animate: false);
        UpdateGrowOrigin();
    }

    /// <summary>Back to the pool: stops listening to its message.</summary>
    public void Unbind()
    {
        if (_item != null) _item.PropertyChanged -= OnItemChanged;
        _item = null;
        _file = null;
        _copiedClose.Stop();
    }

    private const double PressScale = 0.965;
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush HoverOnAccent = new(Windows.UI.Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF));
    private static readonly Microsoft.UI.Xaml.Media.SolidColorBrush HoverOnCard = new(Windows.UI.Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF));

    /// <summary>Copy: the text goes to the clipboard and the button says so (a tick that pops in), then the row closes.</summary>
    private void Copied()
    {
        if (_item == null || !_thread.CopyToClipboard(_item)) return;
        _copy.SetContent(Icons.Check, "Copied");
        if (!PhoneMotion.Plain) Motions.PopIn(_actionSlots[0]);
        _copiedClose.Stop();
        _copiedClose.Start();
    }

    /// <summary>
    /// The bubble leaves before it's deleted: it shrinks toward its tail and fades (the rows below then glide up).
    /// Returns how long to wait before removing it.
    /// </summary>
    public TimeSpan PlayLeave()
    {
        if (PhoneMotion.Plain) return TimeSpan.Zero;
        _p.InsertScalar("dx", 0);
        _p.InsertScalar("dy", 0);
        _p.InsertScalar("s0", 0.86f);
        _enter.SetTarget(0, Motion.FadeOut);
        Blur();
        return PhoneMotion.Ms(170);
    }

    public void SetColumnWidth(double width) => _body.MaxWidth = width;

    /// <summary>
    /// The Copy / Show in folder / Delete row under the bubble. Opening, it drops in and its buttons pop in one after
    /// another; closing, it fades up and away, then gives its room back (the rows below glide up).
    /// </summary>
    public void ShowActions(bool show, bool animate = true)
    {
        _actionsHide.Stop();
        var row = Anim.VisualOf(_actions, translation: true);
        if (show)
        {
            _copy.SetContent(Icons.Copy, "Copy");
            _actionSlots[1].Visibility = _file?.OpenablePath() != null ? Visibility.Visible : Visibility.Collapsed;
            _actions.Visibility = Visibility.Visible;
            row.StopAnimation("Opacity");
            row.StopAnimation("Translation");
            row.Opacity = 1;
            row.Properties.InsertVector3("Translation", System.Numerics.Vector3.Zero);
            if (!animate || PhoneMotion.Plain) return;
            int i = 0;
            foreach (var slot in _actionSlots)
                if (slot.Visibility == Visibility.Visible) Motions.PopIn(slot, i++ * PhoneMotion.Ms(PhoneMotion.StaggerMs * 0.7).TotalSeconds);
            return;
        }
        if (_actions.Visibility != Visibility.Visible) return;
        if (!animate || PhoneMotion.Plain)
        {
            _actions.Visibility = Visibility.Collapsed;
            return;
        }
        var c = row.Compositor;
        var fade = c.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1, 0, c.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.4f, 0), new System.Numerics.Vector2(1, 1)));
        fade.Duration = PhoneMotion.Ms(130);
        row.StartAnimation("Opacity", fade);
        var lift = c.CreateVector3KeyFrameAnimation();
        lift.InsertKeyFrame(1, new System.Numerics.Vector3(0, -5, 0));
        lift.Duration = PhoneMotion.Ms(130);
        row.StartAnimation("Translation", lift);
        _actionsHide.Interval = PhoneMotion.Ms(130);
        _actionsHide.Start();
    }

    public bool IsInActions(DependencyObject? d)
    {
        for (; d != null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, _actions) || ReferenceEquals(d, _bubble)) return true;
        return false;
    }

    // ---- Entrance --------------------------------------------------------------------------------------------------

    /// <summary>
    /// Plays the arrival: from its side (left for the phone's, right for mine), rising, fading in and growing from
    /// <see cref="PhoneMotion.ArriveStartScale"/>; or, replacing the typing bubble, growing out of it. Plain mode: a fade.
    /// </summary>
    public void PlayEntrance(ChatEntrance kind, TimeSpan delay)
    {
        if (kind == ChatEntrance.None || _item == null) return;
        bool mine = _item.Outgoing;
        if (PhoneMotion.Plain)
        {
            _p.InsertScalar("dx", 0);
            _p.InsertScalar("dy", 0);
            _p.InsertScalar("s0", 1);
            _enter.Snap(0);
            if (!Anim.Enabled) { _enter.Snap(1); return; } // Windows animations off: just appear
            var fade = _p.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(1, 1, _p.Compositor.CreateLinearEasingFunction());
            fade.Duration = TimeSpan.FromMilliseconds(PhoneMotion.PlainFadeMs);
            _p.StartAnimation("v", fade); // CompSpring's model stays at 0, harmless: the next Bind snaps it
            return;
        }
        bool fromTyping = kind == ChatEntrance.FromTyping;
        _p.InsertScalar("dx", fromTyping ? 0 : (float)(mine ? PhoneMotion.ArriveSlideX : -PhoneMotion.ArriveSlideX));
        _p.InsertScalar("dy", fromTyping ? 0 : (float)PhoneMotion.ArriveRiseY);
        _p.InsertScalar("s0", (float)(fromTyping ? PhoneMotion.FromTypingStartScale : PhoneMotion.ArriveStartScale));
        _enter.Snap(0);
        _enter.SetTarget(1, PhoneMotion.Arrive, delay.TotalSeconds);
        Blur();
    }

    /// <summary>Motion blur (docs/BLUR-PLAN.md Phase D): a pool layer on the bubble while it arrives or leaves (after a
    /// burst's delay; at most four at once, the rest stay sharp). Reads the entrance spring through the body's Opacity.</summary>
    private void Blur()
    {
        double corner = Math.Max(Math.Max(_corners.TopLeft, _corners.TopRight), Math.Max(_corners.BottomLeft, _corners.BottomRight));
        ItemBlur.Follow(_body, _enter, BlurTerms.Item("e.Opacity"), BlurTuning.Item, corner);
    }

    /// <summary>Bubbles grow from their tail corner: bottom-right for mine, bottom-left for the phone's.</summary>
    private void UpdateGrowOrigin()
    {
        var v = Anim.VisualOf(_body);
        v.CenterPoint = new Vector3(_item?.Outgoing == true ? (float)_body.ActualWidth : 0, (float)_body.ActualHeight, 0);
    }

    // ---- State -----------------------------------------------------------------------------------------------------

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e) => Update(all: false, animate: true, e.PropertyName);

    private void Update(bool all, bool animate, string? name = null)
    {
        if (_item is not { } item) return;
        if (all || name == nameof(ChatItem.DayHeader))
        {
            _day.Text = item.DayHeader ?? "";
            _day.Visibility = item.DayHeader != null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (all || name is nameof(ChatItem.GroupStart) or nameof(ChatItem.GroupEnd) or nameof(ChatItem.DayHeader))
        {
            // Spacing is layout: the thread glides the rows below to their new place (implicit Offset animation).
            Margin = new Thickness(0, item.GroupStart && item.DayHeader == null ? PhoneMotion.GroupGap : PhoneMotion.GroupedGap, 0, 0);
            _meta.Visibility = item.GroupEnd ? Visibility.Visible : Visibility.Collapsed;
            SetCorners(CornersFor(item), animate);
        }
        if (all || name == nameof(ChatItem.State)) UpdateTicks();
        if (!all && name is nameof(ChatItem.Transfer) or nameof(ChatItem.State)) _file?.Update();
    }

    /// <summary>Round outside; tight where bubbles of a group meet; the last of a group gets the tail on its bottom outer corner.</summary>
    private static CornerRadius CornersFor(ChatItem item)
    {
        double r = PhoneMotion.CornerRound;
        double top = item.GroupStart ? r : PhoneMotion.CornerJoined;
        double bottom = item.GroupEnd ? PhoneMotion.CornerTail : PhoneMotion.CornerJoined;
        return item.Outgoing ? new CornerRadius(r, top, bottom, r) : new CornerRadius(top, r, r, bottom);
    }

    /// <summary>New corners: cross-fades the background layers (no flicker), or sets them at once.</summary>
    private void SetCorners(CornerRadius corners, bool animate)
    {
        if (corners == _corners && _bgShown.CornerRadius == corners) return;
        _corners = corners;
        var hidden = ReferenceEquals(_bgShown, _bgA) ? _bgB : _bgA;
        if (!animate || PhoneMotion.Plain)
        {
            _bgShown.CornerRadius = corners;
            hidden.CornerRadius = corners;
            _hover.CornerRadius = corners;
            SetOpacity(_bgShown, 1);
            SetOpacity(hidden, 0);
            return;
        }
        hidden.CornerRadius = corners;
        _hover.CornerRadius = corners;
        Fade(hidden, 1);
        Fade(_bgShown, 0);
        _bgShown = hidden;
    }

    private static void SetOpacity(UIElement el, float value)
    {
        var v = Anim.VisualOf(el);
        v.StopAnimation("Opacity");
        v.Opacity = value;
        el.Opacity = 1;
    }

    private static void Fade(UIElement el, float to)
    {
        el.Opacity = 1;
        var v = Anim.VisualOf(el);
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, to);
        a.Duration = PhoneMotion.Ms(PhoneMotion.CornerFadeMs);
        v.StartAnimation("Opacity", a);
    }

    /// <summary>Clock = waiting to go out, ✓ = sent, ✓✓ = delivered, accent ✓✓ = read; nothing while a file is prepared (its bubble says so).</summary>
    private void UpdateTicks()
    {
        _ticks.Children.Clear();
        _ticks.Width = double.NaN;
        if (_item is not { Outgoing: true } item) return;
        string state = item.State;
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
            default:
                ToolTipService.SetToolTip(_ticks, null);
                break;
        }
    }

    // ---- Content ---------------------------------------------------------------------------------------------------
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
            default: // files are a ChatFileView (see Bind)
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
}
