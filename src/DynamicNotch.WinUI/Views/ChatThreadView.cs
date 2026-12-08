using System.Collections.Specialized;
using System.ComponentModel;
using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.NotchLink.Protocol;
using DynamicNotch.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;

namespace DynamicNotch.Views;

/// <summary>
/// The Phone page's message thread. A virtualising <see cref="ItemsRepeater"/> (bubble views are recycled as you
/// scroll, so a long history stays light) inside a scroller, with the bubbles bottom-aligned like a messenger and the
/// typing bubble under them.
/// <list type="bullet">
/// <item>New bubbles play their entrance (<see cref="ChatBubbleView.PlayEntrance"/>); several at once are staggered
/// (<see cref="PhoneMotion.StaggerMs"/>, capped). History loads, device switches and scroll-back don't animate.</item>
/// <item>Rows glide to new places with an implicit Offset animation (compositor), held off for the layout pass in which
/// a row is (re)realised or older messages are prepended, so nothing slides in from a stale spot.</item>
/// <item>At the bottom, new messages scroll into view smoothly; scrolled up, you stay put and a "New message ↓" pill
/// pops in (click: smooth scroll down).</item>
/// </list>
/// Values live in <see cref="PhoneMotion"/>.
/// </summary>
internal sealed class ChatThreadView : Grid
{
    private const double BubbleMaxShare = 0.78;
    private readonly PhoneViewModel _vm;
    private readonly ScrollViewer _scroll = new();
    private readonly ItemsRepeater _repeater = new();
    private readonly BubbleFactory _factory;
    private readonly TypingBubble _typing = new();
    private readonly Border _newPill = new();
    private readonly TextBlock _newPillText = new();
    private readonly CompSpring _newPillShow;
    private readonly HashSet<ChatBubbleView> _realized = new(), _glideHeld = new();
    private ImplicitAnimationCollection? _glide;
    private ChatBubbleView? _actionsOpen;
    private DateTime _nextSlot = DateTime.MinValue;
    private bool _loadingOlder, _scrollPending, _smoothScrolling, _userScrolling;
    /// <summary>Following the newest message (at the bottom, or just loaded): growth keeps the bottom in view.</summary>
    private bool _stick = true;
    private int _unseen;

    public ChatThreadView(PhoneViewModel vm)
    {
        _vm = vm;
        _factory = new BubbleFactory(this);

        _repeater.Layout = new StackLayout { Spacing = 0 };
        _repeater.ItemTemplate = _factory;
        _repeater.ElementPrepared += OnElementPrepared;
        _repeater.ElementClearing += OnElementClearing;
        _repeater.LayoutUpdated += (_, _) => ReleaseGlides();
        // The list is the scroller's own content (how ItemsRepeater virtualises best), aligned to the bottom so a short
        // thread sits above the message box like a messenger. The typing bubble floats over the bottom of the thread and
        // the list makes room for it with bottom padding (see SetTypingRoom).
        _repeater.VerticalAlignment = VerticalAlignment.Bottom;
        _repeater.Margin = new Thickness(0, 0, 0, Theme.S1);
        // A short thread glides as a whole (bottom-aligned: a new bubble lifts the rest).
        AddGlide(_repeater);

        _scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _scroll.HorizontalScrollMode = ScrollMode.Disabled;
        _scroll.IsTabStop = false;
        _scroll.VerticalAnchorRatio = 1; // content added above (scroll-back) or below keeps what you're reading in place
        _scroll.Content = _repeater;
        _scroll.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width != e.PreviousSize.Width) foreach (var v in _realized) v.SetColumnWidth(ColumnWidth);
        };
        _scroll.ViewChanged += (_, e) =>
        {
            if (AtBottom) HideNewPill();
            if (e.IsIntermediate) return;
            bool wasSmooth = _smoothScrolling;
            _smoothScrolling = false;
            if (_userScrolling)
            {
                // Only your own scrolling decides: up = stop following (and maybe load older), back down = follow again.
                _userScrolling = false;
                _stick = AtBottom;
                EndScrollHold();
                if (_scroll.VerticalOffset < 60) _ = LoadOlderAsync();
                return;
            }
            if (_stick && !AtBottom) { if (wasSmooth) ScrollToEnd(animate: true); else PinBottom(); } // more arrived on the way
        };
        // Your own scrolling (wheel, touchpad, touch) is what may stop the thread following the newest message; the
        // scroller's own layout-driven view changes never do.
        // Scrolling up lets go of the newest message at once: otherwise the pin below (on every size change, as scrolling
        // realises older rows and the list's height estimate moves) pulls the view back down while you scroll.
        _scroll.AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            int delta = e.GetCurrentPoint(_scroll).Properties.MouseWheelDelta;
            UserScrollStarted(up: delta > 0);
        }), handledEventsToo: true);
        _scroll.DirectManipulationStarted += (_, _) => { _manipulating = true; UserScrollStarted(up: true); }; // touch / touchpad: decided when it ends
        _scroll.DirectManipulationCompleted += (_, _) => { _manipulating = false; _scrollIdle.Stop(); _scrollIdle.Start(); };
        // A wheel tick that moves nothing (already at the top) ends no view change: settle after a quiet moment anyway.
        _scrollIdle = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _scrollIdle.IsRepeating = false;
        _scrollIdle.Interval = TimeSpan.FromMilliseconds(700);
        _scrollIdle.Tick += (_, _) =>
        {
            _scrollIdle.Stop();
            if (_manipulating || !_scrollHold) return;
            _userScrolling = false;
            _stick = AtBottom;
            EndScrollHold();
        };
        _scroll.Loaded += (_, _) => { if (_stick) PinBottom(); };
        // While following the newest message, keep the bottom pinned as the content grows or the list's height estimate
        // firms up (virtualised rows are measured as they're realised), unless a smooth scroll is already heading there.
        _repeater.SizeChanged += (_, _) => { if (_stick && !_smoothScrolling) PinBottom(); };
        Children.Add(_scroll);
        _typing.HorizontalAlignment = HorizontalAlignment.Left;
        _typing.VerticalAlignment = VerticalAlignment.Bottom;
        _typing.IsHitTestVisible = false;
        _typing.Hidden += () => SetTypingRoom(false, compensate: true);
        Children.Add(_typing);

        // "New message ↓": bottom centre, over the thread.
        _newPillText.Style = PhonePage.StyleOf("CaptionText");
        _newPillText.Foreground = Theme.OnAccentBrush;
        _newPillText.FontFamily = Theme.FontMedium;
        _newPillText.VerticalAlignment = VerticalAlignment.Center;
        _newPill.Child = _newPillText;
        _newPill.Height = 24;
        _newPill.Padding = new Thickness(Theme.S3, 0, Theme.S3, 0);
        _newPill.CornerRadius = new CornerRadius(12);
        _newPill.Background = Theme.AccentBrush;
        _newPill.HorizontalAlignment = HorizontalAlignment.Center;
        _newPill.VerticalAlignment = VerticalAlignment.Bottom;
        _newPill.Margin = new Thickness(0, 0, 0, Theme.S2);
        _newPill.IsHitTestVisible = false;
        _newPill.Tapped += (_, e) => { e.Handled = true; HideNewPill(); ScrollToEnd(animate: true); };
        Children.Add(_newPill);
        var pv = Anim.VisualOf(_newPill, translation: true);
        var c = pv.Compositor;
        var (spring, set) = Motions.Value(c, PhoneMotion.NewPillIn, 0);
        _newPillShow = spring;
        pv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        pv.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.8 + 0.2 * p.v, 0.8 + 0.2 * p.v, 1)", ("p", set)));
        pv.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, (1 - p.v) * 8, 0)", ("p", set)));
        _newPill.SizeChanged += (_, e) => pv.CenterPoint = new Vector3((float)e.NewSize.Width / 2, (float)e.NewSize.Height, 0);

        // A click anywhere else closes an open Copy / Delete row.
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            if (_actionsOpen is { } open && !open.IsInActions(e.OriginalSource as DependencyObject)) CloseActions();
        }), handledEventsToo: true);

        _repeater.ItemsSource = _vm.Items;
        _vm.Items.CollectionChanged += OnItemsChanged;
        _vm.PropertyChanged += OnVmChanged;
        _typing.Show(_vm.IsPhoneTyping, animate: false);
        ScrollToEnd(animate: false);
    }

    internal double ColumnWidth => (_scroll.ActualWidth > 0 ? _scroll.ActualWidth : 330) * BubbleMaxShare;

    private bool AtBottom => _scroll.VerticalOffset >= _scroll.ScrollableHeight - PhoneMotion.BottomSlack;

    // ---- Items -----------------------------------------------------------------------------------------------------

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Decided against the layout before this change: were you reading the newest messages?
        bool atBottom = _stick || AtBottom; // following the newest (mid smooth-scroll counts)
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems != null:
            {
                bool appended = e.NewStartingIndex + e.NewItems.Count >= _vm.Items.Count;
                if (!appended) { HoldAllGlides(); break; } // older page prepended (LoadOlderAsync keeps the place)
                var added = e.NewItems.Cast<ChatItem>().Where(i => i.Entrance != ChatEntrance.None).ToList();
                if (added.Count == 0)
                {
                    // History being loaded (a reload adds its page one by one): no glide, no smooth scroll.
                    HoldAllGlides();
                    if (atBottom) ScrollToEnd(animate: false);
                    break;
                }
                if (added.Any(i => i.Outgoing) || atBottom) ScrollToEnd(animate: true);
                else
                {
                    _unseen += added.Count(i => !i.Outgoing && i.Entrance != ChatEntrance.None);
                    if (_unseen > 0) ShowNewPill();
                }
                break;
            }
            case NotifyCollectionChangedAction.Remove:
                if (_actionsOpen?.Item is { } open && !_vm.Items.Contains(open)) _actionsOpen = null;
                break; // the rows below glide up (implicit Offset)
            case NotifyCollectionChangedAction.Reset:
                // Another phone's thread, or a reload: no entrance, no glide, straight to the newest.
                HoldAllGlides();
                _actionsOpen = null;
                _unseen = 0;
                HideNewPill();
                ScrollToEnd(animate: false);
                break;
        }
    }

    private void OnElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is not ChatBubbleView view || view.Item is not { } item) return;
        _realized.Add(view);
        HoldGlide(view); // its first arrange here must not slide it in from wherever the recycled view last was
        var entrance = item.TakeEntrance();
        if (entrance != ChatEntrance.None) view.PlayEntrance(entrance, NextStagger());
    }

    private void OnElementClearing(ItemsRepeater sender, ItemsRepeaterElementClearingEventArgs args)
    {
        if (args.Element is not ChatBubbleView view) return;
        _realized.Remove(view);
        _glideHeld.Remove(view);
        if (_actionsOpen == view) _actionsOpen = null;
    }

    /// <summary>The delay for the next arriving bubble: back to back ones of a burst wait their turn, up to the cap.</summary>
    private TimeSpan NextStagger()
    {
        if (PhoneMotion.Plain) return TimeSpan.Zero;
        var now = DateTime.UtcNow;
        var step = PhoneMotion.Ms(PhoneMotion.StaggerMs);
        var cap = PhoneMotion.Ms(PhoneMotion.StaggerCapMs);
        var delay = _nextSlot > now ? _nextSlot - now : TimeSpan.Zero;
        if (delay > cap) delay = cap;
        _nextSlot = now + delay + step;
        return delay;
    }

    // ---- Glide (implicit Offset) -----------------------------------------------------------------------------------

    private ImplicitAnimationCollection Glide(Compositor c)
    {
        if (_glide != null) return _glide;
        var offset = c.CreateVector3KeyFrameAnimation();
        offset.Target = "Offset";
        offset.InsertExpressionKeyFrame(1, "this.FinalValue", c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.25f, 1f)));
        offset.Duration = PhoneMotion.Ms(PhoneMotion.GlideMs);
        _glide = c.CreateImplicitAnimationCollection();
        _glide["Offset"] = offset;
        return _glide;
    }

    private void AddGlide(UIElement el)
    {
        var v = Anim.VisualOf(el);
        v.ImplicitAnimations = PhoneMotion.Plain ? null : Glide(v.Compositor);
    }

    private void HoldGlide(ChatBubbleView view)
    {
        Anim.VisualOf(view).ImplicitAnimations = null;
        _glideHeld.Add(view);
    }

    /// <summary>Nothing glides in the next layout pass (a prepend, a reset): rows jump straight to their places.</summary>
    private void HoldAllGlides()
    {
        foreach (var v in _realized) HoldGlide(v);
        Anim.VisualOf(_repeater).ImplicitAnimations = null;
        _stackHeld = true;
    }

    private bool _stackHeld;

    /// <summary>
    /// While you scroll, rows that virtualisation re-lays out (estimated heights firming up) jump to their place instead
    /// of gliding: a glide there reads as the list dragging behind your finger.
    /// </summary>
    private bool _scrollHold, _manipulating;
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _scrollIdle;

    private void UserScrollStarted(bool up)
    {
        _userScrolling = true;
        _smoothScrolling = false;
        if (up) _stick = false;
        if (!_manipulating) { _scrollIdle.Stop(); _scrollIdle.Start(); }
        if (_scrollHold) return;
        _scrollHold = true;
        HoldAllGlides();
    }

    private void EndScrollHold()
    {
        if (!_scrollHold) return;
        _scrollHold = false;
        ReleaseGlides();
    }

    /// <summary>After the layout pass: the held rows get their glide back (not while you're scrolling).</summary>
    private void ReleaseGlides()
    {
        if (_scrollHold || _glideHeld.Count == 0 && !_stackHeld) return;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_scrollHold) return;
            foreach (var v in _glideHeld) if (_realized.Contains(v)) AddGlide(v);
            _glideHeld.Clear();
            if (_stackHeld) { _stackHeld = false; AddGlide(_repeater); }
        });
    }

    // ---- Scrolling -------------------------------------------------------------------------------------------------

    /// <summary>To the newest message, after the coming layout pass (smoothly, unless <paramref name="animate"/> is false or plain mode).</summary>
    private void ScrollToEnd(bool animate)
    {
        _stick = true;
        animate &= !PhoneMotion.Plain;
        if (animate) _smoothScrolling = true; // the pin below doesn't jump ahead of the smooth scroll
        if (_scrollPending) return;
        _scrollPending = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _scrollPending = false;
            _scroll.UpdateLayout();
            bool smooth = _smoothScrolling;
            if (!_scroll.ChangeView(null, _scroll.ScrollableHeight, null, disableAnimation: !smooth) || !smooth) _smoothScrolling = false;
        });
    }

    /// <summary>Straight to the bottom, no animation (the content grew while following it).</summary>
    private void PinBottom()
    {
        if (_scroll.ScrollableHeight - _scroll.VerticalOffset > 0.5) _scroll.ChangeView(null, _scroll.ScrollableHeight, null, disableAnimation: true);
    }

    /// <summary>Near the top: the next older page, keeping the bubble you were looking at where it was.</summary>
    private async Task LoadOlderAsync()
    {
        if (_loadingOlder || !_vm.HasMore || _vm.Items.Count == 0) return;
        _loadingOlder = true;
        try
        {
            var anchor = _vm.Items[0];
            double? before = TopOf(anchor);
            int added = await _vm.LoadOlderAsync();
            if (added == 0 || before == null) return;
            _scroll.UpdateLayout();
            // The scroller's own anchoring may already have kept it in place; correct whatever is left.
            if (TopOf(anchor) is { } after && Math.Abs(after - before.Value) > 0.5)
                _scroll.ChangeView(null, _scroll.VerticalOffset + (after - before.Value), null, disableAnimation: true);
        }
        finally { _loadingOlder = false; }
    }

    /// <summary>Where this message's row sits relative to the top of the view, if it's realised.</summary>
    private double? TopOf(ChatItem item)
    {
        int i = _vm.Items.IndexOf(item);
        if (i < 0 || _repeater.TryGetElement(i) is not UIElement el) return null;
        try { return el.TransformToVisual(_scroll).TransformPoint(default).Y; }
        catch { return null; }
    }

    private void ShowNewPill()
    {
        _newPillText.Text = _unseen == 1 ? "New message ↓" : $"{_unseen} new messages ↓";
        _newPill.IsHitTestVisible = true;
        if (PhoneMotion.Plain) _newPillShow.Snap(1);
        else _newPillShow.SetTarget(1, PhoneMotion.NewPillIn);
    }

    private void HideNewPill()
    {
        _unseen = 0;
        if (!_newPill.IsHitTestVisible) return;
        _newPill.IsHitTestVisible = false;
        if (PhoneMotion.Plain) _newPillShow.Snap(0);
        else _newPillShow.SetTarget(0, Motion.FadeOut);
    }

    // ---- Typing ----------------------------------------------------------------------------------------------------

    private void OnVmChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PhoneViewModel.IsPhoneTyping)) return;
        bool typing = _vm.IsPhoneTyping;
        // A message replacing the bubble: the bubble goes at once and the message grows out of its spot (FromTyping).
        bool replaced = !typing && _vm.Items.Count > 0 && _vm.Items[^1] is { Outgoing: false, Entrance: ChatEntrance.FromTyping };
        bool atBottom = _stick || AtBottom; // following the newest (mid smooth-scroll counts)
        _typing.Show(typing, animate: !replaced);
        if (typing)
        {
            SetTypingRoom(true, compensate: false);
            if (atBottom) ScrollToEnd(animate: true);
        }
        else if (replaced) SetTypingRoom(false, compensate: false); // the message takes the room in the same pass
        // A plain stop: the bubble fades, then Hidden gives the room back (SetTypingRoom with compensation).
    }

    /// <summary>
    /// Room under the last bubble for the floating typing bubble (bottom padding on the list). Taking it away moves what
    /// you see down; with <paramref name="compensate"/> that move is turned into a glide (a compositor Translation from
    /// where it was to 0) instead of a jump. Only when it would show: a short thread, or following the newest message.
    /// </summary>
    private void SetTypingRoom(bool on, bool compensate)
    {
        double room = 0;
        if (on)
        {
            _typing.Measure(new Windows.Foundation.Size(_scroll.ActualWidth > 0 ? _scroll.ActualWidth : 400, double.PositiveInfinity));
            room = _typing.DesiredSize.Height + PhoneMotion.GroupGap;
        }
        double before = _repeater.Margin.Bottom, after = Theme.S1 + room;
        if (Math.Abs(before - after) < 0.5) return;
        bool visible = _stick || AtBottom || _scroll.ScrollableHeight <= 0.5;
        if (!on && compensate && visible && !PhoneMotion.Plain)
        {
            HoldAllGlides();
            var v = Anim.VisualOf(_repeater, translation: true);
            var c = v.Compositor;
            var down = c.CreateVector3KeyFrameAnimation();
            down.InsertKeyFrame(0, new Vector3(0, -(float)(before - after), 0));
            down.InsertKeyFrame(1, Vector3.Zero, c.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.25f, 1f)));
            down.Duration = PhoneMotion.Ms(PhoneMotion.GlideMs);
            v.StartAnimation("Translation", down);
        }
        _repeater.Margin = new Thickness(0, 0, 0, after);
    }

    // ---- Copy / Delete ---------------------------------------------------------------------------------------------

    internal void ToggleActions(ChatBubbleView view)
    {
        bool open = _actionsOpen != view;
        CloseActions();
        if (!open) return;
        _actionsOpen = view;
        view.ShowActions(true);
    }

    internal void CloseActions()
    {
        _actionsOpen?.ShowActions(false);
        _actionsOpen = null;
    }

    /// <summary>Copies a message to the clipboard (the bubble shows "Copied" and closes its row itself). False if there's nothing to copy.</summary>
    internal bool CopyToClipboard(ChatItem item)
    {
        var m = item.Message;
        string text = m.Kind switch
        {
            MessageKinds.Link => string.IsNullOrWhiteSpace(m.Text) ? m.Url ?? "" : $"{m.Url}\n{m.Text}",
            MessageKinds.File => m.FileName ?? "",
            _ => m.Text ?? "",
        };
        if (text.Length == 0) return false;
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);
            return true;
        }
        catch (Exception ex) { App.LogError(ex); return false; }
    }

    /// <summary>Delete: the bubble plays its exit (shrinks toward its tail and fades), then it's removed and the rest glides up.</summary>
    internal async void Delete(ChatItem item)
    {
        CloseActions();
        try
        {
            var view = _realized.FirstOrDefault(v => ReferenceEquals(v.Item, item));
            var wait = view?.PlayLeave() ?? TimeSpan.Zero;
            if (wait > TimeSpan.Zero) await Task.Delay(wait);
            await _vm.DeleteAsync(item);
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    // ---- Files -----------------------------------------------------------------------------------------------------

    internal void CancelTransfer(ChatItem item) => _vm.CancelTransfer(item);

    internal async void SendAgain(ChatItem item)
    {
        try { await _vm.SendAgainAsync(item); }
        catch (Exception ex) { App.LogError(ex); }
    }

    /// <summary>Opens a file with its default app (like a double-click in Explorer).</summary>
    internal void OpenFile(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { App.LogError(ex); }
    }

    /// <summary>Opens Explorer with the file selected.</summary>
    internal void ShowInFolder(string path)
    {
        CloseActions();
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }); }
        catch (Exception ex) { App.LogError(ex); }
    }

    /// <summary>Makes and recycles the bubble views for the repeater (so scrolling a long history creates almost nothing).</summary>
    private sealed partial class BubbleFactory : IElementFactory
    {
        private readonly ChatThreadView _thread;
        private readonly Stack<ChatBubbleView> _pool = new();

        public BubbleFactory(ChatThreadView thread) => _thread = thread;

        public UIElement GetElement(ElementFactoryGetArgs args)
        {
            var view = _pool.Count > 0 ? _pool.Pop() : new ChatBubbleView(_thread);
            if (args.Data is ChatItem item) view.Bind(item, _thread.ColumnWidth);
            return view;
        }

        public void RecycleElement(ElementFactoryRecycleArgs args)
        {
            if (args.Element is not ChatBubbleView view) return;
            view.Unbind();
            _pool.Push(view);
        }
    }
}

/// <summary>
/// The phone's "typing…" bubble: three dots pulsing in turn inside a left bubble with the tail corner. Grows and fades in
/// with a spring; fades out when typing stops, or goes at once when a message replaces it (the message then grows out of
/// its spot). Plain mode: no pulse, a quick fade.
/// </summary>
internal sealed class TypingBubble : Grid
{
    private readonly Ellipse[] _dots = new Ellipse[3];
    private readonly CompSpring _show;
    private readonly DispatcherQueueTimer _collapse;
    private bool _shown, _pulsing;

    public TypingBubble()
    {
        Margin = new Thickness(0, 0, 0, Theme.S1);
        Visibility = Visibility.Collapsed;
        var bubble = new Border
        {
            Background = Theme.QuestionCardBrush,
            CornerRadius = new CornerRadius(PhoneMotion.CornerRound, PhoneMotion.CornerRound, PhoneMotion.CornerRound, PhoneMotion.CornerTail),
            Padding = new Thickness(Theme.S3, Theme.S2 + 2, Theme.S3, Theme.S2 + 2),
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        for (int i = 0; i < 3; i++)
        {
            _dots[i] = new Ellipse { Width = 6, Height = 6, Fill = Theme.SecondaryText };
            row.Children.Add(_dots[i]);
        }
        bubble.Child = row;
        Children.Add(bubble);

        var v = Anim.VisualOf(this);
        var c = v.Compositor;
        var (spring, set) = Motions.Value(c, PhoneMotion.TypingIn, 0);
        _show = spring;
        v.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.v, 0, 1)", ("p", set)));
        var scale = Anim.Expr(c, "Vector3(S + (1 - S) * Clamp(p.v, 0, 1.1), S + (1 - S) * Clamp(p.v, 0, 1.1), 1)", ("p", set));
        scale.SetScalarParameter("S", (float)PhoneMotion.TypingStartScale);
        v.StartAnimation("Scale", scale);
        SizeChanged += (_, e) => v.CenterPoint = new Vector3(0, (float)e.NewSize.Height, 0); // grows from its tail

        _collapse = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _collapse.IsRepeating = false;
        _collapse.Tick += (_, _) => { _collapse.Stop(); if (!_shown) { Visibility = Visibility.Collapsed; SetPulse(false); Hidden?.Invoke(); } };
    }

    /// <summary>Faded out and collapsed after typing stopped (not raised when a message replaced it at once).</summary>
    public event Action? Hidden;

    public void Show(bool show, bool animate)
    {
        if (show == _shown && (show || Visibility == Visibility.Collapsed)) return;
        _shown = show;
        _collapse.Stop();
        if (show)
        {
            Visibility = Visibility.Visible;
            SetPulse(true);
            if (!animate || PhoneMotion.Plain) _show.Snap(1);
            else { _show.Snap(0); _show.SetTarget(1, PhoneMotion.TypingIn); }
            return;
        }
        if (!animate || PhoneMotion.Plain)
        {
            _show.Snap(0);
            Visibility = Visibility.Collapsed;
            SetPulse(false);
            return;
        }
        // Fade out, then give the space back (the bubbles above glide down into it).
        var fade = PhoneMotion.Ms(PhoneMotion.TypingOutMs);
        _show.SetTarget(0, Motion.FadeOut);
        _collapse.Interval = fade;
        _collapse.Start();
    }

    /// <summary>The dots breathe one after another (looping keyframes, staggered); still in plain mode.</summary>
    private void SetPulse(bool on)
    {
        on &= !PhoneMotion.Plain;
        if (on == _pulsing) return;
        _pulsing = on;
        for (int i = 0; i < 3; i++)
        {
            var v = Anim.VisualOf(_dots[i]);
            if (!on) { v.StopAnimation("Opacity"); v.StopAnimation("Scale"); v.Opacity = 1; v.Scale = Vector3.One; continue; }
            var c = v.Compositor;
            v.CenterPoint = new Vector3(3, 3, 0);
            var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.6f, 1f));
            var period = PhoneMotion.Ms(PhoneMotion.DotPeriodMs);
            var delay = PhoneMotion.Ms(PhoneMotion.DotStaggerMs * i);
            var o = c.CreateScalarKeyFrameAnimation();
            o.InsertKeyFrame(0, 0.35f);
            o.InsertKeyFrame(0.3f, 1f, ease);
            o.InsertKeyFrame(0.6f, 0.35f, ease);
            o.InsertKeyFrame(1, 0.35f);
            o.Duration = period;
            o.DelayTime = delay;
            o.IterationBehavior = AnimationIterationBehavior.Forever;
            v.StartAnimation("Opacity", o);
            var s = c.CreateVector3KeyFrameAnimation();
            s.InsertKeyFrame(0, new Vector3(0.8f, 0.8f, 1));
            s.InsertKeyFrame(0.3f, new Vector3(1.1f, 1.1f, 1), ease);
            s.InsertKeyFrame(0.6f, new Vector3(0.8f, 0.8f, 1), ease);
            s.InsertKeyFrame(1, new Vector3(0.8f, 0.8f, 1));
            s.Duration = period;
            s.DelayTime = delay;
            s.IterationBehavior = AnimationIterationBehavior.Forever;
            v.StartAnimation("Scale", s);
        }
    }
}
