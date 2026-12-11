using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// The Claude page: Claude Code in the open notch.
/// <list type="bullet">
/// <item>Top row: one tab per open session (logo in the state's colour, project name, a ring with its own progress), the
/// context meter (how full the session's context window is, amber when compaction is near) and "Stop after this step".</item>
/// <item>The activity line: what Claude is doing ("Reading 4 files", "Run npm test") and for how long.</item>
/// <item>The task list (done ticked and dimmed, the one in progress highlighted and breathing, pending hollow), rows
/// animating in, ticking and leaving; and beside it the subagents, running or ticked, folding away when there are none.</item>
/// </list>
/// Every size and motion value is in <see cref="ClaudeMotion"/>.
/// </summary>
public sealed class ClaudePage : UserControl
{
    private readonly ClaudePageViewModel _vm;
    private readonly Grid _root = new();
    private readonly Grid _top = new(), _activity = new(), _cards = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = Theme.S1 + 2 };
    private readonly Dictionary<string, SessionTab> _tabViews = new();
    private readonly StackPanel _contextPart = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly ClaudeRing _contextRing = new(ClaudeMotion.ContextRing, ClaudeMotion.ContextRingThickness);
    private readonly TextBlock _contextText = new();
    private readonly PillButton _stop;
    private readonly Ellipse _dot = new();
    private readonly SolidColorBrush _dotBrush = new(ClaudeMotion.Working);
    private readonly MarqueeText _activityText = new();
    private readonly TextBlock _elapsed = new();
    private readonly Border _tasksCard = new(), _agentsCard = new();
    private readonly TextBlock _tasksCount = new(), _tasksEmpty = new(), _agentsTitle = new();
    private readonly ScrollViewer _tasksScroll = new();
    private readonly StackPanel _taskRows = new(), _agentRows = new();
    private readonly Dictionary<string, TaskRow> _taskViews = new();
    private readonly Dictionary<string, AgentRow> _agentViews = new();
    private readonly TextBlock _off = new();
    private readonly Grid _tabLayer = new(), _stopWrap = new(), _taskLayer = new();
    private readonly ClaudeGlidePill _pill = new(ClaudeMotion.TabHeight);
    private readonly Grid _lane = new() { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top };
    private readonly Border _laneFill = new();
    private const double LaneInset = 5;
    private bool _laneShown;
    private readonly DispatcherQueueTimer _tick;
    private string? _shownId;
    private bool _pulsing, _agentsShown;
    private ClaudeSessionInfo? _session;

    public ClaudePage(ClaudePageViewModel vm)
    {
        _vm = vm;
        Background = Theme.TransparentBrush;
        Content = _root;
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // ---- Top row: tabs · context meter · Stop ----
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _top.MinHeight = Theme.PillButtonHeight;
        // The tabs sit on one layer with the selection pill behind them (it glides between tabs, see MovePill).
        _tabLayer.HorizontalAlignment = HorizontalAlignment.Left;
        _tabLayer.VerticalAlignment = VerticalAlignment.Center;
        _tabLayer.Height = ClaudeMotion.TabHeight;
        _tabLayer.Children.Add(_pill);
        _tabLayer.Children.Add(_tabs);
        _tabs.VerticalAlignment = VerticalAlignment.Stretch;
        _tabs.HorizontalAlignment = HorizontalAlignment.Left;
        _tabs.LayoutUpdated += (_, _) => { MovePill(animate: _vm.IsVisible && !ClaudeMotion.Plain); KeepSelectedTabInView(_vm.IsVisible); };
        BuildTabScroller();
        _top.Children.Add(_tabArea);

        _contextRing.VerticalAlignment = VerticalAlignment.Center;
        _contextPart.Children.Add(_contextRing);
        _contextText.Style = PhonePage.StyleOf("CaptionText");
        _contextText.Foreground = Theme.SecondaryText;
        _contextText.VerticalAlignment = VerticalAlignment.Center;
        _contextText.Margin = new Thickness(Theme.S1 + 2, 0, 0, 0);
        _contextPart.Children.Add(_contextText);
        _contextPart.Margin = new Thickness(Theme.S3, 0, 0, 0);
        // Black behind the meter, so nothing from the tabs row can ever show through it.
        _contextPart.Background = Theme.NotchBrush;
        Grid.SetColumn(_contextPart, 1);
        _top.Children.Add(_contextPart);

        _stop = new PillButton(Icons.Stop, "Stop after this step", quiet: true) { Compact = true, VerticalAlignment = VerticalAlignment.Center };
        _stop.Height = ClaudeMotion.TabHeight;
        _stop.Tooltip = "Ends Claude's turn before its next step (not mid-reply)";
        _stop.Click += () => { if (_session is { } s) _vm.RequestStop(s); };
        Motions.HoverLift(_stop, () => ClaudeMotion.HoverLift, () => ClaudeMotion.Rich);
        // A plain wrapper takes the entrance (the button's own visual carries its hover lift and press).
        _stopWrap.Margin = new Thickness(Theme.S3, 0, 0, 0);
        _stopWrap.VerticalAlignment = VerticalAlignment.Center;
        _stopWrap.Children.Add(_stop);
        Grid.SetColumn(_stopWrap, 2);
        _top.Children.Add(_stopWrap);
        _root.Children.Add(_top);

        // ---- Activity line ----
        _activity.Margin = new Thickness(Theme.S1, Theme.S2, Theme.S1, 0);
        _activity.Height = 20;
        _activity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _activity.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _activity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _dot.Width = _dot.Height = 7;
        _dot.Fill = _dotBrush;
        _dot.VerticalAlignment = VerticalAlignment.Center;
        _dot.Margin = new Thickness(0, 0, Theme.S2, 0);
        _activity.Children.Add(_dot);
        _activityText.Height = 18;
        _activityText.VerticalAlignment = VerticalAlignment.Center;
        _activityText.SetStyle(t => { t.FontFamily = Theme.FontMedium; t.FontSize = Theme.FontBody; });
        _activityText.Foreground = Theme.PrimaryText;
        Grid.SetColumn(_activityText, 1);
        _activity.Children.Add(_activityText);
        _elapsed.Style = PhonePage.StyleOf("CaptionText");
        _elapsed.Foreground = Theme.TertiaryText;
        _elapsed.VerticalAlignment = VerticalAlignment.Center;
        _elapsed.Margin = new Thickness(Theme.S2, 0, 0, 0);
        Grid.SetColumn(_elapsed, 2);
        _activity.Children.Add(_elapsed);
        Grid.SetRow(_activity, 1);
        _root.Children.Add(_activity);

        // ---- Cards: tasks | subagents ----
        _cards.Margin = new Thickness(0, Theme.S2, 0, 0);
        _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _cards.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Card(_tasksCard);
        var tasks = new Grid();
        tasks.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        tasks.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        tasks.Children.Add(Header("Tasks", _tasksCount));
        // The rows sit on a layer with the "lane" behind them: the active task's highlight, which glides to the next
        // active row as the list advances.
        BuildLane();
        _taskRows.Margin = new Thickness(LaneInset, 0, LaneInset, 0);
        _taskLayer.Children.Add(_lane);
        _taskLayer.Children.Add(_taskRows);
        _taskRows.LayoutUpdated += (_, _) => MoveLane(animate: _vm.IsVisible && !ClaudeMotion.Plain);
        _tasksScroll.Content = _taskLayer;
        _tasksScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _tasksScroll.HorizontalScrollMode = ScrollMode.Disabled;
        _tasksScroll.Margin = new Thickness(0, Theme.S1, 0, 0);
        Grid.SetRow(_tasksScroll, 1);
        tasks.Children.Add(_tasksScroll);
        _tasksEmpty.Style = PhonePage.StyleOf("CaptionText");
        _tasksEmpty.Foreground = Theme.TertiaryText;
        _tasksEmpty.HorizontalAlignment = HorizontalAlignment.Center;
        _tasksEmpty.VerticalAlignment = VerticalAlignment.Center;
        _tasksEmpty.TextAlignment = TextAlignment.Center;
        _tasksEmpty.TextWrapping = TextWrapping.Wrap;
        Grid.SetRow(_tasksEmpty, 1);
        tasks.Children.Add(_tasksEmpty);
        _tasksCard.Child = tasks;
        _cards.Children.Add(_tasksCard);

        Card(_agentsCard);
        _agentsCard.Width = ClaudeMotion.AgentsWidth;
        _agentsCard.Margin = new Thickness(Theme.S3, 0, 0, 0);
        _agentsCard.Visibility = Visibility.Collapsed;
        var agents = new Grid();
        agents.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        agents.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        agents.Children.Add(Header("Agents", _agentsTitle));
        var agentScroll = new ScrollViewer { Content = _agentRows, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Margin = new Thickness(0, Theme.S1, 0, 0) };
        Grid.SetRow(agentScroll, 1);
        agents.Children.Add(agentScroll);
        _agentsCard.Child = agents;
        Grid.SetColumn(_agentsCard, 1);
        _cards.Children.Add(_agentsCard);

        // The Agents panel with mascots (Settings ▸ Claude Code ▸ Show mascots), in the same column.
        _mascots.Margin = new Thickness(Mascots.MascotMotion.PanelGap, 0, 0, 0);
        _mascots.Visibility = Visibility.Collapsed;
        _mascots.HeightChanged += UpdatePageHeight;
        _mascots.TargetHeightChanged += () => TargetExtraChanged?.Invoke();
        Grid.SetColumn(_mascots, 1);
        _cards.Children.Add(_mascots);
        Grid.SetRow(_cards, 2);
        _root.Children.Add(_cards);
        // The pager's motion blur leaves the Agents panel sharp: tell it when the panel's spot changes.
        _mascots.SizeChanged += (_, _) => CheckMascotBounds();
        SizeChanged += (_, _) => CheckMascotBounds();

        // ---- Off / no sessions ----
        _off.Style = PhonePage.StyleOf("CaptionText");
        _off.Foreground = Theme.SecondaryText;
        _off.TextAlignment = TextAlignment.Center;
        _off.TextWrapping = TextWrapping.Wrap;
        _off.HorizontalAlignment = HorizontalAlignment.Center;
        _off.VerticalAlignment = VerticalAlignment.Center;
        _off.MaxWidth = 360;
        Grid.SetRowSpan(_off, 3);
        _root.Children.Add(_off);

        _tick = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _tick.Interval = TimeSpan.FromSeconds(1);
        _tick.Tick += (_, _) => UpdateClocks();
        _vm.Changed += Refresh;
        Refresh();
    }

    /// <summary>Blocks for the staggered entrance: the tabs, then the context meter and Stop, the activity line, the
    /// tasks and the agents, one step apart (the task rows then cascade in, <see cref="PlayEntrance"/>).</summary>
    public IEnumerable<(FrameworkElement element, int order)> StaggerBlocks =>
        new (FrameworkElement, int)[] { (_tabLayer, 1), (_contextPart, 2), (_stopWrap, 2), (_activity, 3), (_tasksCard, 4), (_agentsCard, 5) };

    /// <summary>
    /// The open notch's entrance is playing on this page: the visible task rows arrive one after another, and the
    /// active task's lane stretches open from a slim bar (an echo of the closed strip's bar).
    /// </summary>
    public void PlayEntrance()
    {
        if (_session == null || ClaudeMotion.Plain || Motion.StaggerScale <= 0) return;
        double first = 3 * Motion.StaggerStepMs / 1000.0 * Motion.StaggerScale + 0.04;
        int i = 0;
        // Rows past the cap arrive with the last staggered one.
        foreach (var child in _taskRows.Children)
            if (child is ClaudeRow { Tag: not "leaving" } row)
                row.Enter(first + Math.Min(i++, ClaudeMotion.EntranceRowCap) * ClaudeMotion.EntranceRowStep, fromHidden: true);
        if (_laneShown) StretchLane(first);
    }

    // ---- Refresh -------------------------------------------------------------------------------
    private void Refresh()
    {
        try { RefreshCore(); }
        catch (Exception ex) { App.LogError(ex); } // raised from hook events: never let it end the app
    }

    private void RefreshCore()
    {
        var sessions = _vm.Sessions;
        var s = _vm.Selected;
        _session = s;
        bool animate = _vm.IsVisible && !ClaudeMotion.Plain;

        bool any = s != null;
        _off.Text = _vm.IsOff ? "Claude Code is switched off in Settings ▸ Claude Code"
            : "No Claude Code sessions open. Start one and it shows up here";
        _off.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        foreach (var el in new UIElement[] { _top, _activity, _cards }) el.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        CheckMascotBounds();

        UpdateTabs(sessions, s, animate);
        if (s == null)
        {
            SetPulse(false); _tick.Stop(); _activeRow = null; MoveLane(false);
            _mascots.SetLive(false);
            UpdatePageHeight();
            TargetExtraChanged?.Invoke();
            return;
        }
        if (_shownId == null) TargetExtraChanged?.Invoke(); // the first session: the notch may need its taller size

        bool switched = s.Id != _shownId;
        _shownId = s.Id;

        // Context meter.
        if (s.Context is { } ctx)
        {
            _contextPart.Visibility = Visibility.Visible;
            var color = ctx.CompactSoon ? ProgressPalette.Warn : Theme.SecondaryText.Color;
            _contextRing.Set(ctx.Fraction, color, animate && !switched);
            _contextText.Text = s.State == ClaudeSessionState.Compacting ? "Compacting…"
                : ctx.CompactSoon ? $"{ctx.Fraction:P0} · compacts soon" : $"{ctx.Fraction:P0}";
            _contextText.Foreground = ctx.CompactSoon ? new SolidColorBrush(ProgressPalette.Warn) : Theme.SecondaryText;
            ToolTipService.SetToolTip(_contextPart, $"Context: {Tokens(ctx.Tokens)} of {Tokens(ctx.WindowSize)} tokens" +
                (ctx.CompactSoon ? ". Claude Code will compact the conversation soon" : ""));
        }
        else if (s.State == ClaudeSessionState.Compacting)
        {
            _contextPart.Visibility = Visibility.Visible;
            _contextRing.Set(1, ProgressPalette.Warn, animate);
            _contextText.Text = "Compacting…";
            _contextText.Foreground = new SolidColorBrush(ProgressPalette.Warn);
        }
        else _contextPart.Visibility = Visibility.Collapsed;

        // Stop.
        bool canStop = _vm.CanStop(s);
        _stopWrap.Visibility = canStop || s.StopRequested ? Visibility.Visible : Visibility.Collapsed;
        _stop.SetContent(Icons.Stop, s.StopRequested ? "Stopping…" : "Stop after this step");
        _stop.Active = canStop;

        // Activity line.
        AnimateBrush(_dotBrush, StateColor(s.State), animate && !switched);
        _activityText.Text = ActivityText(s);
        // Loops (the dot's breath, the lane's, spinners) run only while the page is on screen.
        SetPulse(s.State is ClaudeSessionState.Working or ClaudeSessionState.Compacting && !ClaudeMotion.Plain && _vm.IsVisible);
        UpdateClocks();
        if (_vm.IsVisible) _tick.Start(); else _tick.Stop();

        UpdateTasks(s, animate && !switched);
        UpdateAgentsOrMascots(s, animate && !switched);
        SetLive(_vm.IsVisible);
        UpdateLaneBreath();
    }

    private static string Tokens(long n) => n >= 1_000_000 ? $"{n / 1_000_000.0:0.#}M" : n >= 1000 ? $"{n / 1000.0:0}k" : n.ToString();

    private static string ActivityText(ClaudeSessionInfo s) => s.State switch
    {
        ClaudeSessionState.NeedsPermission => s.CurrentTool is { } t ? $"Waiting for permission: {ClaudeCodeTabViewModel.ToolWord(t)}" : "Waiting for your permission",
        ClaudeSessionState.NeedsInput => s.CurrentTool switch
        {
            "AskUserQuestion" => "Claude has a question for you",
            "ExitPlanMode" => "Plan ready for your review",
            _ => "Waiting for you",
        },
        ClaudeSessionState.Compacting => "Compacting the conversation",
        ClaudeSessionState.Finished => "Finished",
        ClaudeSessionState.Failed => "Stopped with an error",
        ClaudeSessionState.Idle => "Waiting for a prompt",
        _ => s.StopRequested ? "Stopping after this step…"
            : s.Activity?.Text ?? s.Progress?.TaskLabel ?? "Thinking…",
    };

    private void UpdateClocks()
    {
        if (_session is not { } s) return;
        var now = DateTime.UtcNow;
        _elapsed.Text = s.State switch
        {
            ClaudeSessionState.Working or ClaudeSessionState.Compacting =>
                ClaudeProgressView.Elapsed(now - (s.Activity?.Since ?? s.WorkStartedAt ?? s.StateChangedAt)),
            ClaudeSessionState.Finished or ClaudeSessionState.Failed or ClaudeSessionState.Idle => ClaudeCodeTabViewModel.Ago(s.StateChangedAt),
            _ => ClaudeProgressView.Elapsed(now - s.StateChangedAt),
        };
        foreach (var row in _agentViews.Values) row.UpdateClock(now);
    }

    internal static Color StateColor(ClaudeSessionState s) => s switch
    {
        ClaudeSessionState.NeedsPermission => ClaudeMotion.Permission,
        ClaudeSessionState.NeedsInput => ClaudeMotion.Input,
        ClaudeSessionState.Failed => ClaudeMotion.Error,
        ClaudeSessionState.Finished => ClaudeMotion.Done,
        ClaudeSessionState.Idle => Theme.TertiaryText.Color,
        _ => ClaudeMotion.Working,
    };

    // ---- Tabs ----------------------------------------------------------------------------------
    private void UpdateTabs(IReadOnlyList<ClaudeSessionInfo> sessions, ClaudeSessionInfo? selected, bool animate)
    {
        var ids = sessions.Select(x => x.Id).ToHashSet();
        foreach (var (id, tab) in _tabViews.ToList())
        {
            if (ids.Contains(id)) continue;
            _tabViews.Remove(id);
            RemoveAnimated(_tabs, tab, animate);
        }
        // A lone session needs no switcher: its tab still names the project.
        for (int i = 0; i < sessions.Count; i++)
        {
            var s = sessions[i];
            if (!_tabViews.TryGetValue(s.Id, out var tab))
            {
                tab = new SessionTab();
                tab.Clicked += () => _vm.Pick(tab.Id);
                tab.Hidden += () => _vm.Hide(tab.Id);
                _tabViews[s.Id] = tab;
                int at = Math.Min(LiveIndex(_tabs, i), _tabs.Children.Count);
                _tabs.Children.Insert(at, tab);
                if (animate) tab.Enter(0); else tab.Show();
            }
            tab.Apply(s, s.Id == selected?.Id, sessions.Count > 1, animate);
        }
        MovePill(animate);
        KeepSelectedTabInView(animate);
    }

    // ---- The tabs' scroller ------------------------------------------------------------------------------------------
    private readonly Grid _tabArea = new();
    private readonly ScrollViewer _tabScroll = new();
    private readonly Microsoft.UI.Xaml.Shapes.Rectangle _fadeLeft = new(), _fadeRight = new();
    private const double TabFade = 28;
    private string? _scrolledTo;

    /// <summary>
    /// The tabs scroll sideways inside their column (they used to run on under the context meter): the mouse wheel and
    /// the touchpad scroll them, the chosen tab is kept in view, and the side with tabs out of sight fades into the notch's
    /// black.
    /// </summary>
    private void BuildTabScroller()
    {
        _tabScroll.Content = _tabLayer;
        _tabScroll.HorizontalScrollMode = ScrollMode.Enabled;
        _tabScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        _tabScroll.VerticalScrollMode = ScrollMode.Disabled;
        _tabScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _tabScroll.ZoomMode = ZoomMode.Disabled;
        _tabScroll.VerticalAlignment = VerticalAlignment.Center;
        _tabArea.Children.Add(_tabScroll);
        foreach (var (fade, left) in new[] { (_fadeLeft, true), (_fadeRight, false) })
        {
            var clear = Color.FromArgb(0, Theme.NotchColor.R, Theme.NotchColor.G, Theme.NotchColor.B);
            var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0.5), EndPoint = new Windows.Foundation.Point(1, 0.5) };
            brush.GradientStops.Add(new GradientStop { Color = left ? Theme.NotchColor : clear, Offset = 0 });
            brush.GradientStops.Add(new GradientStop { Color = left ? clear : Theme.NotchColor, Offset = 1 });
            fade.Fill = brush;
            fade.Width = TabFade;
            fade.IsHitTestVisible = false;
            fade.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            fade.Opacity = 0;
            _tabArea.Children.Add(fade);
        }
        _tabScroll.ViewChanged += (_, _) => UpdateTabFades();
        _tabScroll.SizeChanged += (_, _) => UpdateTabFades();
        _tabs.SizeChanged += (_, _) => UpdateTabFades();
        // A vertical wheel scrolls the tabs sideways (when there's anywhere to go; otherwise it's left to the notch).
        _tabScroll.AddHandler(PointerWheelChangedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (_tabScroll.ScrollableWidth <= 0) return;
            var props = e.GetCurrentPoint(_tabScroll).Properties;
            double delta = props.IsHorizontalMouseWheel ? props.MouseWheelDelta : -props.MouseWheelDelta;
            _tabScroll.ChangeView(Math.Clamp(_tabScroll.HorizontalOffset + delta, 0, _tabScroll.ScrollableWidth), null, null, disableAnimation: ClaudeMotion.Plain);
            e.Handled = true;
        }), handledEventsToo: true);
    }

    private void UpdateTabFades()
    {
        double off = _tabScroll.HorizontalOffset, max = _tabScroll.ScrollableWidth;
        _fadeLeft.Opacity = max > 0.5 ? Math.Clamp(off / TabFade, 0, 1) : 0;
        _fadeRight.Opacity = max > 0.5 ? Math.Clamp((max - off) / TabFade, 0, 1) : 0;
    }

    /// <summary>The chosen tab scrolls into view (when it changes).</summary>
    private void KeepSelectedTabInView(bool animate)
    {
        var tab = _tabViews.Values.FirstOrDefault(t => t.Selected && t.Tag is not "leaving");
        if (tab == null || tab.Id == _scrolledTo || tab.ActualWidth <= 0) return;
        _scrolledTo = tab.Id;
        tab.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = animate && !ClaudeMotion.Plain, HorizontalAlignmentRatio = 0.5 });
    }

    // ---- The selection pill behind the tabs (it glides between them with the navigator's jelly) ---------------------
    /// <summary>Sends the pill to the selected tab (called after layout too; does nothing when it's already there).</summary>
    private void MovePill(bool animate)
    {
        var tab = _tabViews.Values.FirstOrDefault(t => t.Selected && t.Tag is not "leaving");
        if (tab == null || tab.ActualWidth <= 0) { _pill.Hide(animate); return; }
        double l = tab.ActualOffset.X;
        _pill.MoveTo(l, l + tab.ActualWidth, animate);
    }

    // ---- Tasks ---------------------------------------------------------------------------------
    private TaskRow? _activeRow;

    private void UpdateTasks(ClaudeSessionInfo s, bool animate)
    {
        var items = s.Progress?.Items ?? (IReadOnlyList<ClaudeTaskItem>)Array.Empty<ClaudeTaskItem>();
        _tasksCount.Text = items.Count == 0 ? "" : $"{s.Progress!.Done} of {s.Progress.Total}";
        _tasksEmpty.Text = s.State == ClaudeSessionState.Idle ? "Nothing under way" : "No task list in this session";
        _tasksEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var keys = items.Select(i => i.Key).ToHashSet();
        foreach (var (key, row) in _taskViews.ToList())
        {
            if (keys.Contains(key)) continue;
            _taskViews.Remove(key);
            RemoveAnimated(_taskRows, row, animate);
        }
        int arriving = 0;
        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (!_taskViews.TryGetValue(item.Key, out var row))
            {
                row = new TaskRow();
                _taskViews[item.Key] = row;
                _taskRows.Children.Insert(Math.Min(LiveIndex(_taskRows, i), _taskRows.Children.Count), row);
                row.Apply(item, animate: false);
                if (animate) row.Enter(Math.Min(arriving++ * ClaudeMotion.RowStaggerMs, ClaudeMotion.RowStaggerCapMs) / 1000.0);
                else row.Show();
            }
            else
            {
                // Keep the order the list says (a reorder glides).
                int want = LiveIndex(_taskRows, i), now = _taskRows.Children.IndexOf(row);
                if (now != want && want < _taskRows.Children.Count) { _taskRows.Children.Remove(row); _taskRows.Children.Insert(Math.Min(want, _taskRows.Children.Count), row); }
                row.Apply(item, animate);
            }
        }
        // The lane follows the task under way, and that task stays in view.
        var active = items.FirstOrDefault(i => i.Status == ClaudeTaskStatus.Active);
        _activeRow = active != null && s.State is ClaudeSessionState.Working or ClaudeSessionState.Compacting
            or ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput
            && _taskViews.TryGetValue(active.Key, out var ar) ? ar : null;
        MoveLane(animate);
        if (active != null && _taskViews.TryGetValue(active.Key, out var activeRow))
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ScrollIntoView(activeRow, animate));
    }

    private void ScrollIntoView(FrameworkElement row, bool animate)
    {
        if (_tasksScroll.ViewportHeight <= 0) return;
        double top = row.ActualOffset.Y, bottom = top + row.ActualHeight;
        double view = _tasksScroll.VerticalOffset, height = _tasksScroll.ViewportHeight;
        if (top >= view && bottom <= view + height) return;
        double to = Math.Max(0, top - height / 3);
        _tasksScroll.ChangeView(null, to, null, disableAnimation: !animate);
    }

    // ---- The active task's lane --------------------------------------------------------------------
    private CompositionPropertySet _laneP = null!;
    private CompSpring _laneY = null!, _laneO = null!, _laneSx = null!, _laneSy = null!;
    private double _laneToY = double.NaN, _laneH;
    private bool _laneBreathing;

    private void BuildLane()
    {
        _laneFill.CornerRadius = Theme.RadiusSmall;
        _laneFill.Background = new SolidColorBrush(Color.FromArgb(ClaudeMotion.LaneAlpha, ClaudeMotion.Working.R, ClaudeMotion.Working.G, ClaudeMotion.Working.B));
        _lane.Children.Add(_laneFill);
        _lane.Height = ClaudeMotion.RowHeight;
        var v = Anim.VisualOf(_lane, translation: true);
        var c = v.Compositor;
        _laneP = c.CreatePropertySet();
        _laneY = new CompSpring(_laneP, "y", ClaudeMotion.LaneMove, 0, precision: 10);
        _laneO = new CompSpring(_laneP, "o", Motion.FadeIn, 0);
        _laneSx = new CompSpring(_laneP, "sx", ClaudeMotion.RowEnter, 1);
        _laneSy = new CompSpring(_laneP, "sy", ClaudeMotion.RowEnter, 1);
        v.StartAnimation("Translation", Anim.Expr(c, "Vector3(0, p.y, 0)", ("p", _laneP)));
        v.StartAnimation("Opacity", Anim.Expr(c, "Clamp(p.o, 0, 1)", ("p", _laneP)));
        v.StartAnimation("Scale", Anim.Expr(c, "Vector3(Max(0, p.sx), Max(0, p.sy), 1)", ("p", _laneP)));
        _lane.SizeChanged += (_, e) => v.CenterPoint = new Vector3(0, (float)e.NewSize.Height / 2, 0);
    }

    /// <summary>Sends the lane to the active row (or fades it when there is none); called after layout too, so it follows
    /// rows pushed by an insert. Does nothing when it's already there.</summary>
    private void MoveLane(bool animate)
    {
        var row = _activeRow;
        if (row == null || row.Tag is "leaving" || row.ActualHeight <= 0)
        {
            if (_laneShown) { _laneShown = false; if (animate) _laneO.SetTarget(0, Motion.FadeOut); else _laneO.Snap(0); }
            _laneToY = double.NaN;
            UpdateLaneBreath();
            return;
        }
        double y = row.ActualOffset.Y, h = row.ActualHeight;
        if (Math.Abs(h - _laneH) > 0.5) { _laneH = h; _lane.Height = h; }
        if (_laneShown && Math.Abs(y - _laneToY) < 0.5) return;
        if (!_laneShown || double.IsNaN(_laneToY) || !animate)
        {
            _laneY.Snap(y);
            if (animate) _laneO.SetTarget(1, Motion.FadeIn); else _laneO.Snap(1);
        }
        else _laneY.SetTarget(y, ClaudeMotion.Spring(ClaudeMotion.LaneMove));
        _laneShown = true;
        _laneToY = y;
        UpdateLaneBreath();
    }

    /// <summary>The entrance: the lane opens out from a slim bar, like the closed strip's bar stretching into the row.</summary>
    private void StretchLane(double delay)
    {
        _laneSx.Snap(0.25);
        _laneSy.Snap(0.3);
        var p = ClaudeMotion.Spring(ClaudeMotion.RowEnter);
        _laneSx.SetTarget(1, p, delay);
        _laneSy.SetTarget(1, p, delay + 0.04);
    }

    /// <summary>The lane breathes softly, only while the page is on screen.</summary>
    private void UpdateLaneBreath()
    {
        bool on = _laneShown && _vm.IsVisible && !ClaudeMotion.Plain;
        if (on == _laneBreathing) return;
        _laneBreathing = on;
        Pulse(_laneFill, on, ClaudeMotion.LaneBreathPeriod, ClaudeMotion.LaneBreathLow);
    }

    // ---- Agents --------------------------------------------------------------------------------
    private readonly ClaudeAgentsPanel _mascots = new();
    private bool _mascotsShown;
    private double _baseHeight = Theme.ExpandedContentHeight - Theme.HeaderHeight - Theme.S2 - Theme.FooterHeight;

    /// <summary>The top row, the activity line and the gaps above the cards (fixed heights).</summary>
    private const double AboveCards = Theme.PillButtonHeight + Theme.S2 + 20 + Theme.S2;
    private const double NormalPageHeight = Theme.ExpandedContentHeight - Theme.HeaderHeight - Theme.S2 - Theme.FooterHeight;

    /// <summary>The page's height in the pager (ExpandedFrame sets it); the mascot panel can make the page taller.</summary>
    public double BaseHeight
    {
        get => _baseHeight;
        set { _baseHeight = value; InStrip = true; UpdatePageHeight(); }
    }

    /// <summary>In the pager (true) or the header pop-up (false: the pop-up sizes the page, and it keeps the plain
    /// agent list, the orbit panel doesn't fit).</summary>
    public bool InStrip
    {
        get => _inStrip;
        set { if (_inStrip == value) return; _inStrip = value; _vm.InPopup = !value; CheckMascotBounds(); }
    }
    private bool _inStrip = true;

    /// <summary>How much taller than a normal page the notch should be for the Claude page (the panel's final height).</summary>
    public double TargetExtraHeight => _mascotsShown && _session != null ? Math.Max(0, AboveCards + _mascots.TargetHeight - NormalPageHeight) : 0;

    /// <summary>Raised when <see cref="TargetExtraHeight"/> changes (the window resizes the notch).</summary>
    public event Action? TargetExtraChanged;

    /// <summary>
    /// Where the Agents panel (mascots) sits in the page, at rest (layout offsets, no compositor transforms), or null when
    /// it isn't showing or the page is in the header pop-up. Only its left, top and width are kept up to date: the motion
    /// blur leaves everything from there down sharp, so the panel's own growing height doesn't matter.
    /// </summary>
    public Windows.Foundation.Rect? MascotBounds { get; private set; }

    /// <summary>Raised when <see cref="MascotBounds"/> changes.</summary>
    public event Action? MascotBoundsChanged;

    private void CheckMascotBounds()
    {
        Windows.Foundation.Rect? r = null;
        if (_inStrip && _mascotsShown && _mascots.Visibility == Visibility.Visible && _cards.Visibility == Visibility.Visible && _mascots.ActualWidth > 0)
        {
            var o = _root.ActualOffset + _cards.ActualOffset + _mascots.ActualOffset;
            r = new Windows.Foundation.Rect(o.X, o.Y, _mascots.ActualWidth, Math.Max(1, _mascots.ActualHeight));
        }
        bool same = r is { } a && MascotBounds is { } b
            ? Math.Abs(a.X - b.X) < 0.5 && Math.Abs(a.Y - b.Y) < 0.5 && Math.Abs(a.Width - b.Width) < 0.5
            : r == null && MascotBounds == null;
        if (same) return;
        MascotBounds = r;
        MascotBoundsChanged?.Invoke();
    }

    private void UpdatePageHeight()
    {
        if (!_inStrip) return;
        double extra = _mascotsShown && _session != null ? Math.Max(0, AboveCards + _mascots.CurrentHeight - NormalPageHeight) : 0;
        double h = _baseHeight + extra;
        if (double.IsNaN(Height) || Math.Abs(Height - h) > 0.01) Height = h;
    }

    private void UpdateAgentsOrMascots(ClaudeSessionInfo s, bool animate)
    {
        bool on = _vm.MascotsOn;
        if (on != _mascotsShown)
        {
            _mascotsShown = on;
            _mascots.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on) { _agentsShown = false; _agentsCard.Visibility = Visibility.Collapsed; _agentViews.Clear(); _agentRows.Children.Clear(); }
            else _mascots.SetLive(false);
            UpdatePageHeight();
            TargetExtraChanged?.Invoke();
            CheckMascotBounds();
        }
        if (!on) { UpdateAgents(s, animate); return; }
        _mascots.SleepAfter = _vm.MascotSleepAfter;
        _mascots.RoleOverrides = _vm.MascotRoles;
        _mascots.SetLive(_vm.IsVisible);
        _mascots.Show(s, animate);
    }

    private void UpdateAgents(ClaudeSessionInfo s, bool animate)
    {
        var agents = s.Agents ?? (IReadOnlyList<ClaudeAgentInfo>)Array.Empty<ClaudeAgentInfo>();
        int running = agents.Count(a => a.Running);
        _agentsTitle.Text = agents.Count == 0 ? "" : running > 0 ? $"{running} running" : "all done";
        var ids = agents.Select(a => a.Id).ToHashSet();
        foreach (var (id, row) in _agentViews.ToList())
        {
            if (ids.Contains(id)) continue;
            _agentViews.Remove(id);
            RemoveAnimated(_agentRows, row, animate);
        }
        int arriving = 0;
        foreach (var a in agents)
        {
            if (!_agentViews.TryGetValue(a.Id, out var row))
            {
                row = new AgentRow();
                _agentViews[a.Id] = row;
                _agentRows.Children.Add(row);
                if (animate) row.Enter(Math.Min(arriving++ * ClaudeMotion.RowStaggerMs, ClaudeMotion.RowStaggerCapMs) / 1000.0);
                else row.Show();
            }
            row.Apply(a, animate);
        }
        foreach (var r in _agentViews.Values) r.UpdateClock(DateTime.UtcNow);

        bool show = agents.Count > 0;
        if (show == _agentsShown) return;
        _agentsShown = show;
        if (show)
        {
            _agentsCard.Visibility = Visibility.Visible;
            if (animate) Motions.PopIn(_agentsCard); else ResetVisual(_agentsCard);
        }
        else if (animate)
        {
            Motions.Leave(_agentsCard);
            After(ClaudeMotion.RowLeaveMs, () => { if (!_agentsShown) { _agentsCard.Visibility = Visibility.Collapsed; ResetVisual(_agentsCard); } });
        }
        else _agentsCard.Visibility = Visibility.Collapsed;
    }

    /// <summary>Spinners turn only while the page is on screen.</summary>
    private void SetLive(bool live)
    {
        foreach (var r in _taskViews.Values) r.SetLive(live);
        foreach (var r in _agentViews.Values) r.SetLive(live);
    }

    // ---- Helpers -------------------------------------------------------------------------------
    /// <summary>Position among the children that aren't leaving (leaving ones stay until their fade ends).</summary>
    private static int LiveIndex(Panel panel, int liveIndex)
    {
        int seen = 0;
        for (int i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i] is FrameworkElement { Tag: "leaving" }) continue;
            if (seen == liveIndex) return i;
            seen++;
        }
        return panel.Children.Count;
    }

    private void RemoveAnimated(Panel panel, ClaudeRow el, bool animate)
    {
        if (!animate) { panel.Children.Remove(el); return; }
        el.Tag = "leaving";
        el.Leave();
        After(ClaudeMotion.RowLeaveMs, () => panel.Children.Remove(el));
    }

    private void After(int ms, Action a)
    {
        var t = DispatcherQueue.CreateTimer();
        t.Interval = TimeSpan.FromMilliseconds(ms);
        t.IsRepeating = false;
        t.Tick += (_, _) => { t.Stop(); a(); };
        t.Start();
    }

    private static void ResetVisual(UIElement el)
    {
        var v = Anim.VisualOf(el);
        v.StopAnimation("Opacity");
        v.StopAnimation("Scale");
        v.Opacity = 1;
        v.Scale = Vector3.One;
    }

    private static Grid Header(string title, TextBlock right)
    {
        var g = new Grid();
        g.Children.Add(new TextBlock { Text = title, Style = PhonePage.StyleOf("CaptionText"), Foreground = Theme.SecondaryText, FontFamily = Theme.FontSemiBold });
        right.Style = PhonePage.StyleOf("CaptionText");
        right.Foreground = Theme.TertiaryText;
        right.HorizontalAlignment = HorizontalAlignment.Right;
        g.Children.Add(right);
        return g;
    }

    private static void Card(Border card)
    {
        card.Background = Theme.CardBrush;
        card.BorderBrush = Theme.CardBorderBrush;
        card.BorderThickness = new Thickness(1);
        card.CornerRadius = Theme.Radius;
        card.Padding = Theme.CardPadding;
    }

    private void SetPulse(bool on)
    {
        if (on == _pulsing) return;
        _pulsing = on;
        Pulse(_dot, on, Motion.ThinkingPulsePeriod);
    }

    /// <summary>A looping opacity breath (or none).</summary>
    internal static void Pulse(UIElement el, bool on, double period, double low = 0.35)
    {
        var v = Anim.VisualOf(el);
        if (!on || ClaudeMotion.Plain) { v.StopAnimation("Opacity"); v.Opacity = 1; return; }
        var c = v.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        var linear = c.CreateLinearEasingFunction();
        const int keys = 24;
        for (int i = 0; i <= keys; i++)
        {
            double p = (double)i / keys;
            a.InsertKeyFrame((float)p, (float)(low + (1 - low) * (0.5 + 0.5 * Math.Cos(2 * Math.PI * p))), linear);
        }
        a.Duration = TimeSpan.FromSeconds(ClaudeMotion.Seconds(period));
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        v.StartAnimation("Opacity", a);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SolidColorBrush, Microsoft.UI.Xaml.Media.Animation.Storyboard> BrushAnimations = new();

    /// <summary>
    /// A XAML brush's colour change, from wherever it is now (so a change mid-change carries on). A finished Storyboard
    /// keeps holding its last value over the brush's own, so a later change without animation was ignored: the strip's
    /// spark and number stayed Done-green while Claude worked again. The previous animation is now stopped (at its current
    /// colour) before every change, and each one hands its end colour back to the brush when it finishes.
    /// </summary>
    internal static void AnimateBrush(SolidColorBrush brush, Color to, bool animate, int ms = ClaudeMotion.ColorMs)
    {
        if (BrushAnimations.TryGetValue(brush, out var running))
        {
            var now = brush.Color; // the animated value
            running.Stop();
            BrushAnimations.Remove(brush);
            brush.Color = now;
        }
        if (!animate || ClaudeMotion.Plain) { brush.Color = to; return; }
        var anim = new Microsoft.UI.Xaml.Media.Animation.ColorAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(ms),
            EasingFunction = new Microsoft.UI.Xaml.Media.Animation.CubicEase { EasingMode = Microsoft.UI.Xaml.Media.Animation.EasingMode.EaseOut },
            EnableDependentAnimation = true,
        };
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(anim, brush);
        Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(anim, "Color");
        var sb = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
        sb.Children.Add(anim);
        sb.Completed += (_, _) =>
        {
            if (!BrushAnimations.TryGetValue(brush, out var current) || !ReferenceEquals(current, sb)) return;
            brush.Color = to;
            sb.Stop();
            BrushAnimations.Remove(brush);
        };
        BrushAnimations.AddOrUpdate(brush, sb);
        sb.Begin();
    }

    internal static TextBlock Caption(Brush fg) => new()
    {
        Style = PhonePage.StyleOf("CaptionText"), Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
    };

    // ---- Pieces --------------------------------------------------------------------------------
    /// <summary>
    /// A row on the page (tab, task, agent) whose arrival and exit are springs on its own property set: it rises in from
    /// a little below while growing slightly, leaves sliding left, and when layout moves it (a row inserted above, one
    /// removed) it glides to its new spot on a spring. Every move retargets from where the row is.
    /// </summary>
    private abstract class ClaudeRow : Grid
    {
        private readonly CompSpring _o, _y, _x, _s;

        protected ClaudeRow()
        {
            var v = Anim.VisualOf(this, translation: true);
            var c = v.Compositor;
            var m = c.CreatePropertySet();
            _o = new CompSpring(m, "o", Motion.FadeIn, 1);
            _y = new CompSpring(m, "y", Motion.FadeIn, 0, precision: 10);
            _x = new CompSpring(m, "x", Motion.FadeIn, 0, precision: 10);
            _s = new CompSpring(m, "s", Motion.FadeIn, 1);
            v.StartAnimation("Opacity", Anim.Expr(c, "Clamp(m.o, 0, 1)", ("m", m)));
            v.StartAnimation("Translation", Anim.Expr(c, "Vector3(m.x, m.y, 0)", ("m", m)));
            v.StartAnimation("Scale", Anim.Expr(c, "Vector3(m.s, m.s, 1)", ("m", m)));
            Motions.CentreOrigin(this);
            // The glide is attached once the row has its first place, so it never flies in from the corner.
            void First(object sender, SizeChangedEventArgs e)
            {
                SizeChanged -= First;
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => Motions.SpringIntoPlace(this, ClaudeMotion.RowPush));
            }
            SizeChanged += First;
        }

        /// <summary>Arrives after <paramref name="delay"/> s (from hidden, or from wherever it is mid-way).</summary>
        public void Enter(double delay, bool fromHidden = false)
        {
            if (ClaudeMotion.Plain) { Show(); return; }
            if (fromHidden || _o.Value < 0.02)
            {
                _o.Snap(0);
                _y.Snap(ClaudeMotion.RowRise);
                _x.Snap(0);
                _s.Snap(ClaudeMotion.RowStartScale);
            }
            var p = ClaudeMotion.Spring(ClaudeMotion.RowEnter);
            _o.SetTarget(1, Motion.FadeIn, delay);
            _y.SetTarget(0, p, delay);
            _x.SetTarget(0, p, delay);
            _s.SetTarget(1, p, delay);
        }

        public void Show()
        {
            _o.Snap(1);
            _y.Snap(0);
            _x.Snap(0);
            _s.Snap(1);
        }

        public void Leave()
        {
            IsHitTestVisible = false;
            if (ClaudeMotion.Plain) { _o.Snap(0); return; }
            _o.SetTarget(0, Motion.FadeOut);
            _x.SetTarget(-ClaudeMotion.RowLeaveSlide, Motion.RowLeave);
        }

        public virtual void SetLive(bool live) { }
    }

    /// <summary>One session's tab: logo in the state's colour inside a ring of its progress, and the project name.</summary>
    private sealed class SessionTab : ClaudeRow
    {
        private readonly Grid _body = new();
        private readonly Border _hover = new();
        private readonly ClaudeRing _ring = new(ClaudeMotion.TabRing, ClaudeMotion.TabRingThickness);
        private readonly SolidColorBrush _logoBrush = new(ClaudeMotion.Working);
        private readonly TextBlock _name = Caption(Theme.SecondaryText);
        private ClaudeSessionState? _state;

        public SessionTab()
        {
            Height = ClaudeMotion.TabHeight;
            Background = Theme.TransparentBrush;
            // The body carries the hover lift and the soft hover fill; the selected look is the shared pill behind.
            _hover.CornerRadius = new CornerRadius(ClaudeMotion.TabHeight / 2);
            _hover.Background = Theme.CardHoverBrush;
            _body.Children.Add(_hover);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            var disc = new Grid { Width = ClaudeMotion.TabRing, Height = ClaudeMotion.TabRing, VerticalAlignment = VerticalAlignment.Center };
            disc.Children.Add(_ring);
            disc.Children.Add(new ClaudeLogo(ClaudeMotion.TabLogo, _logoBrush) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(disc);
            _name.Margin = new Thickness(Theme.S1 + 2, 0, 0, 0);
            _name.MaxWidth = 190;
            row.Children.Add(_name);
            // × : takes the chat off the page (it isn't ended or deleted). Shows while the pointer is over the tab.
            var closeIcon = new VectorIcon { Data = Icons.Close, Size = 8, Foreground = Theme.TertiaryText, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var closeFill = new Border { CornerRadius = new CornerRadius(8), Background = Theme.CardHoverBrush };
            var close = new Grid { Width = 16, Height = 16, Margin = new Thickness(Theme.S1, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Background = Theme.TransparentBrush };
            close.Children.Add(closeFill);
            close.Children.Add(closeIcon);
            ToolTipService.SetToolTip(close, "Remove from this page (the chat isn't closed)");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(close, "Remove from the Claude page");
            Motions.HoverFade(close, closeFill);
            Motions.HoverFade(this, closeIcon);
            close.Tapped += (_, e) => { e.Handled = true; Hidden?.Invoke(); };
            row.Children.Add(close);
            _body.Children.Add(row);
            Children.Add(_body);
            Motions.HoverFade(this, _hover, () => _several && !Selected);
            Motions.HoverLift(_body, () => ClaudeMotion.HoverLift, () => ClaudeMotion.Rich && _several && IsHitTestVisible);
            Motions.PressScale(_body);
            Tapped += (_, e) => { e.Handled = true; if (_several) Clicked?.Invoke(); };
        }

        private bool _several;
        public string Id { get; private set; } = "";
        public bool Selected { get; private set; }
        public event Action? Clicked, Hidden;

        public void Apply(ClaudeSessionInfo s, bool selected, bool several, bool animate)
        {
            Id = s.Id;
            Selected = selected;
            _name.Text = s.DisplayName;
            _name.Foreground = selected ? Theme.PrimaryText : Theme.SecondaryText;
            var color = StateColor(s.State);
            AnimateBrush(_logoBrush, color, animate);
            _ring.Set(s.Progress?.Fraction ?? 0, color, animate);
            if (s.State != _state)
            {
                _state = s.State;
                // Waiting on the person: the tab breathes so a session needing you in the background is noticed.
                Pulse(_body, s.State is ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput && !selected, ClaudeMotion.PermissionPulse, 0.55);
            }
            ToolTipService.SetToolTip(this, s.DisplayName == s.ProjectName ? $"{s.ProjectName} · {ClaudeCodeTabViewModel.StateText(s)}"
                : $"{s.DisplayName}\n{s.ProjectName} · {ClaudeCodeTabViewModel.StateText(s)}");
            // A lone tab still takes the pointer (for its ×), but there's nothing to switch to.
            _several = several;
        }
    }

    /// <summary>One task: a status mark that morphs between states, its label, and a strike-through once done.</summary>
    private sealed class TaskRow : ClaudeRow
    {
        private readonly ClaudeStatusGlyph _glyph = new();
        private readonly TextBlock _label = Caption(Theme.SecondaryText);
        private readonly Rectangle _strike = new() { Height = 1, IsHitTestVisible = false };
        private readonly CompSpring _k, _d; // strike-through 0..1, label opacity
        private ClaudeTaskStatus? _status;

        public TaskRow()
        {
            MinHeight = ClaudeMotion.RowHeight;
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Children.Add(_glyph);
            var text = new Grid { Margin = new Thickness(Theme.S2, 0, 0, 0) };
            _label.FontSize = Theme.FontBody - 1;
            _label.HorizontalAlignment = HorizontalAlignment.Left;
            text.Children.Add(_label);
            _strike.Fill = Theme.TertiaryText;
            _strike.HorizontalAlignment = HorizontalAlignment.Left;
            _strike.VerticalAlignment = VerticalAlignment.Center;
            _strike.Margin = new Thickness(-1, 1, 0, 0);
            text.Children.Add(_strike);
            _label.SizeChanged += (_, e) => _strike.Width = e.NewSize.Width + 2;
            SetColumn(text, 1);
            Children.Add(text);

            var lv = Anim.VisualOf(_label);
            var c = lv.Compositor;
            var m = c.CreatePropertySet();
            _k = new CompSpring(m, "k", ClaudeMotion.Strike, 0);
            _d = new CompSpring(m, "d", Motion.FadeIn, 1);
            lv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(m.d, 0, 1)", ("m", m)));
            var sv = Anim.VisualOf(_strike);
            sv.StartAnimation("Scale", Anim.Expr(c, "Vector3(Clamp(m.k, 0, 1), 1, 1)", ("m", m)));
            sv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(m.k * 4, 0, 1) * 0.7", ("m", m)));
        }

        public override void SetLive(bool live) => _glyph.SetLive(live);

        public void Apply(ClaudeTaskItem item, bool animate)
        {
            _label.Text = item.Status == ClaudeTaskStatus.Active ? item.ActiveLabel ?? item.Label : item.Label;
            if (item.Status == _status) return;
            _status = item.Status;
            _label.Foreground = item.Status switch
            {
                ClaudeTaskStatus.Active => new SolidColorBrush(ClaudeMotion.Working),
                ClaudeTaskStatus.Done => Theme.TertiaryText,
                _ => Theme.SecondaryText,
            };
            _label.FontFamily = item.Status == ClaudeTaskStatus.Active ? Theme.FontSemiBold : Theme.Font;
            _glyph.Set(item.Status switch
            {
                ClaudeTaskStatus.Done => ClaudeGlyphState.Done,
                ClaudeTaskStatus.Active => ClaudeGlyphState.Active,
                _ => ClaudeGlyphState.Pending,
            }, animate);

            bool done = item.Status == ClaudeTaskStatus.Done;
            animate &= !ClaudeMotion.Plain;
            // Done: once the tick has drawn, the strike sweeps across from the left and the label dims after it.
            if (animate)
            {
                _k.SetTarget(done ? 1 : 0, ClaudeMotion.Strike, done ? 0.22 : 0);
                _d.SetTarget(done ? ClaudeMotion.DoneOpacity : 1, Motion.FadeIn, done ? 0.32 : 0);
            }
            else
            {
                _k.Snap(done ? 1 : 0);
                _d.Snap(done ? ClaudeMotion.DoneOpacity : 1);
            }
        }
    }

    /// <summary>One subagent: a spinner while it runs (morphing into a tick once done), what it's doing, and for how long.</summary>
    private sealed class AgentRow : ClaudeRow
    {
        private readonly ClaudeStatusGlyph _glyph = new();
        private readonly TextBlock _label = Caption(Theme.PrimaryText), _time = Caption(Theme.TertiaryText);
        private ClaudeAgentInfo? _agent;
        private bool? _running;

        public AgentRow()
        {
            MinHeight = ClaudeMotion.RowHeight;
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Children.Add(_glyph);
            _label.Margin = new Thickness(Theme.S2, 0, Theme.S1, 0);
            SetColumn(_label, 1);
            Children.Add(_label);
            SetColumn(_time, 2);
            Children.Add(_time);
        }

        public override void SetLive(bool live) => _glyph.SetLive(live);

        public void Apply(ClaudeAgentInfo a, bool animate)
        {
            _agent = a;
            string type = string.IsNullOrEmpty(a.Type) ? "Agent" : a.Type!;
            _label.Text = a.Description is { Length: > 0 } d ? d : type;
            ToolTipService.SetToolTip(this, a.Description is { Length: > 0 } ? $"{type}: {a.Description}" : type);
            if (_running == a.Running) return;
            _running = a.Running;
            _label.Foreground = a.Running ? Theme.PrimaryText : Theme.TertiaryText;
            _glyph.Set(a.Running ? ClaudeGlyphState.Running : ClaudeGlyphState.Done, animate);
        }

        public void UpdateClock(DateTime now)
        {
            if (_agent is not { } a) return;
            _time.Text = ClaudeProgressView.Elapsed((a.FinishedAt ?? now) - a.StartedAt);
        }
    }
}

/// <summary>A small progress ring drawn on the compositor: a track and an arc from 12 o'clock that springs to its value.</summary>
public sealed class ClaudeRing : Grid
{
    private readonly ShapeVisual _shapes;
    private readonly CompositionEllipseGeometry _arc;
    private readonly CompositionColorBrush _brush;
    private double _value = -1;

    public ClaudeRing(double size, double thickness)
    {
        Width = Height = size;
        IsHitTestVisible = false;
        var c = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _shapes = c.CreateShapeVisual();
        _shapes.Size = new Vector2((float)size);
        _shapes.CenterPoint = new Vector3((float)size / 2, (float)size / 2, 0);
        _shapes.RotationAngleInDegrees = -90;
        float r = (float)(size / 2 - thickness / 2);
        var centre = new Vector2((float)size / 2);
        var track = c.CreateEllipseGeometry();
        track.Center = centre;
        track.Radius = new Vector2(r);
        var trackShape = c.CreateSpriteShape(track);
        trackShape.StrokeBrush = c.CreateColorBrush(Theme.TrackColor);
        trackShape.StrokeThickness = (float)thickness;
        _shapes.Shapes.Add(trackShape);
        _arc = c.CreateEllipseGeometry();
        _arc.Center = centre;
        _arc.Radius = new Vector2(r);
        _arc.TrimEnd = 0;
        _brush = c.CreateColorBrush(ClaudeMotion.Working);
        var arcShape = c.CreateSpriteShape(_arc);
        arcShape.StrokeBrush = _brush;
        arcShape.StrokeThickness = (float)thickness;
        arcShape.StrokeStartCap = arcShape.StrokeEndCap = CompositionStrokeCap.Round;
        _shapes.Shapes.Add(arcShape);
        ElementCompositionPreview.SetElementChildVisual(this, _shapes);
    }

    public void Set(double fraction, Color color, bool animate)
    {
        _brush.Color = color;
        fraction = Math.Clamp(fraction, 0, 1);
        if (Math.Abs(fraction - _value) < 0.0001) return;
        _value = fraction;
        if (!animate || ClaudeMotion.Plain) { _arc.StopAnimation("TrimEnd"); _arc.TrimEnd = (float)fraction; return; }
        var a = _arc.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, (float)fraction, _arc.Compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.3f, 1f)));
        a.Duration = TimeSpan.FromMilliseconds(ClaudeMotion.RingFillMs);
        _arc.StartAnimation("TrimEnd", a);
    }

    /// <summary>
    /// A countdown: the arc starts at <paramref name="remaining"/> / <paramref name="total"/> and runs down to empty, linearly,
    /// over the time remaining (one compositor animation, so it stays smooth however busy the UI thread is).
    /// </summary>
    public void Countdown(TimeSpan remaining, TimeSpan total, Color color)
    {
        _brush.Color = color;
        double from = total.TotalSeconds <= 0 ? 0 : Math.Clamp(remaining.TotalSeconds / total.TotalSeconds, 0, 1);
        _value = -1; // a later Set always applies
        _arc.StopAnimation("TrimEnd");
        _arc.TrimEnd = (float)from;
        if (remaining <= TimeSpan.Zero) return;
        var c = _arc.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, (float)from);
        a.InsertKeyFrame(1, 0, c.CreateLinearEasingFunction());
        a.Duration = remaining;
        _arc.StartAnimation("TrimEnd", a);
    }

    /// <summary>Changes the arc's colour without touching its value or animation.</summary>
    public void SetColor(Color color) => _brush.Color = color;

    /// <summary>Cross-fades the arc's colour (from wherever it is), leaving its value and animation alone.</summary>
    public void FadeColor(Color color)
    {
        if (ClaudeMotion.Plain) { _brush.StopAnimation("Color"); _brush.Color = color; return; }
        var c = _brush.Compositor;
        var a = c.CreateColorKeyFrameAnimation();
        a.InsertKeyFrame(1, color, c.CreateCubicBezierEasingFunction(new Vector2(0.215f, 0.61f), new Vector2(0.355f, 1)));
        a.Duration = TimeSpan.FromMilliseconds(ClaudeMotion.ColorMs);
        _brush.StartAnimation("Color", a);
    }

    /// <summary>Turns the ring endlessly (a spinner), or stops it.</summary>
    public void Spin(bool on)
    {
        if (!on || ClaudeMotion.Plain) { _shapes.StopAnimation("RotationAngleInDegrees"); _shapes.RotationAngleInDegrees = -90; return; }
        var c = _shapes.Compositor;
        var a = c.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(0, -90);
        a.InsertKeyFrame(1, 270, c.CreateLinearEasingFunction());
        a.Duration = TimeSpan.FromSeconds(ClaudeMotion.Seconds(ClaudeMotion.SpinPeriod));
        a.IterationBehavior = AnimationIterationBehavior.Forever;
        _shapes.StartAnimation("RotationAngleInDegrees", a);
    }
}
