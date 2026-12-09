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
        var tabsClip = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        tabsClip.Children.Add(_tabs);
        _tabs.VerticalAlignment = VerticalAlignment.Center;
        _top.Children.Add(tabsClip);

        _contextRing.VerticalAlignment = VerticalAlignment.Center;
        _contextPart.Children.Add(_contextRing);
        _contextText.Style = PhonePage.StyleOf("CaptionText");
        _contextText.Foreground = Theme.SecondaryText;
        _contextText.VerticalAlignment = VerticalAlignment.Center;
        _contextText.Margin = new Thickness(Theme.S1 + 2, 0, 0, 0);
        _contextPart.Children.Add(_contextText);
        _contextPart.Margin = new Thickness(Theme.S3, 0, 0, 0);
        _contextPart.Background = Theme.TransparentBrush;
        Grid.SetColumn(_contextPart, 1);
        _top.Children.Add(_contextPart);

        _stop = new PillButton(Icons.Stop, "Stop after this step", quiet: true) { Compact = true, Margin = new Thickness(Theme.S3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _stop.Height = ClaudeMotion.TabHeight;
        _stop.Tooltip = "Ends Claude's turn before its next step (not mid-reply)";
        _stop.Click += () => { if (_session is { } s) _vm.RequestStop(s); };
        Grid.SetColumn(_stop, 2);
        _top.Children.Add(_stop);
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
        _tasksScroll.Content = _taskRows;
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
        Grid.SetRow(_cards, 2);
        _root.Children.Add(_cards);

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

    /// <summary>Blocks for the staggered entrance.</summary>
    public IEnumerable<(FrameworkElement element, int order)> StaggerBlocks =>
        new (FrameworkElement, int)[] { (_top, 1), (_activity, 1), (_tasksCard, 2), (_agentsCard, 3) };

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

        UpdateTabs(sessions, s, animate);
        if (s == null) { SetPulse(false); _tick.Stop(); return; }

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
        _stop.Visibility = canStop || s.StopRequested ? Visibility.Visible : Visibility.Collapsed;
        _stop.SetContent(Icons.Stop, s.StopRequested ? "Stopping…" : "Stop after this step");
        _stop.Active = canStop;

        // Activity line.
        var color2 = StateColor(s.State);
        _dotBrush.Color = color2;
        _activityText.Text = ActivityText(s);
        SetPulse(s.State is ClaudeSessionState.Working or ClaudeSessionState.Compacting && !ClaudeMotion.Plain);
        UpdateClocks();
        if (_vm.IsVisible) _tick.Start(); else _tick.Stop();

        UpdateTasks(s, animate && !switched);
        UpdateAgents(s, animate && !switched);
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
                _tabViews[s.Id] = tab;
                int at = Math.Min(LiveIndex(_tabs, i), _tabs.Children.Count);
                _tabs.Children.Insert(at, tab);
                if (animate) { Motions.SlideIntoPlace(tab, ClaudeMotion.RowGlideMs); Motions.PopIn(tab); }
            }
            tab.Apply(s, s.Id == selected?.Id, sessions.Count > 1, animate);
        }
    }

    // ---- Tasks ---------------------------------------------------------------------------------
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
                if (animate)
                {
                    Motions.SlideIntoPlace(row, ClaudeMotion.RowGlideMs);
                    Motions.PopIn(row, Math.Min(arriving++ * ClaudeMotion.RowStaggerMs, ClaudeMotion.RowStaggerCapMs) / 1000.0);
                }
                else ResetVisual(row);
            }
            else
            {
                // Keep the order the list says (a reorder glides).
                int want = LiveIndex(_taskRows, i), now = _taskRows.Children.IndexOf(row);
                if (now != want && want < _taskRows.Children.Count) { _taskRows.Children.Remove(row); _taskRows.Children.Insert(Math.Min(want, _taskRows.Children.Count), row); }
                row.Apply(item, animate);
            }
        }
        // Keep the task under way in view.
        var active = items.FirstOrDefault(i => i.Status == ClaudeTaskStatus.Active);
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

    // ---- Agents --------------------------------------------------------------------------------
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
                if (animate)
                {
                    Motions.SlideIntoPlace(row, ClaudeMotion.RowGlideMs);
                    Motions.PopIn(row, Math.Min(arriving++ * ClaudeMotion.RowStaggerMs, ClaudeMotion.RowStaggerCapMs) / 1000.0);
                }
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

    private void RemoveAnimated(Panel panel, FrameworkElement el, bool animate)
    {
        if (!animate) { panel.Children.Remove(el); return; }
        el.Tag = "leaving";
        Motions.Leave(el);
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

    internal static TextBlock Caption(Brush fg) => new()
    {
        Style = PhonePage.StyleOf("CaptionText"), Foreground = fg, TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center,
    };

    // ---- Pieces --------------------------------------------------------------------------------
    /// <summary>One session's tab: logo in the state's colour inside a ring of its progress, and the project name.</summary>
    private sealed class SessionTab : Grid
    {
        private readonly Border _back = new();
        private readonly ClaudeRing _ring = new(ClaudeMotion.TabRing, ClaudeMotion.TabRingThickness);
        private readonly SolidColorBrush _logoBrush = new(ClaudeMotion.Working);
        private readonly TextBlock _name = Caption(Theme.SecondaryText);
        private ClaudeSessionState? _state;

        public SessionTab()
        {
            Height = ClaudeMotion.TabHeight;
            Background = Theme.TransparentBrush;
            _back.CornerRadius = new CornerRadius(ClaudeMotion.TabHeight / 2);
            _back.BorderThickness = new Thickness(1);
            Children.Add(_back);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(5, 0, Theme.S3, 0), VerticalAlignment = VerticalAlignment.Center };
            var disc = new Grid { Width = ClaudeMotion.TabRing, Height = ClaudeMotion.TabRing, VerticalAlignment = VerticalAlignment.Center };
            disc.Children.Add(_ring);
            disc.Children.Add(new ClaudeLogo(ClaudeMotion.TabLogo, _logoBrush) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(disc);
            _name.Margin = new Thickness(Theme.S1 + 2, 0, 0, 0);
            _name.MaxWidth = 190;
            row.Children.Add(_name);
            Children.Add(row);
            Motions.PressScale(this);
            Tapped += (_, e) => { e.Handled = true; Clicked?.Invoke(); };
        }

        public string Id { get; private set; } = "";
        public event Action? Clicked;

        public void Apply(ClaudeSessionInfo s, bool selected, bool several, bool animate)
        {
            Id = s.Id;
            _name.Text = s.DisplayName;
            _name.Foreground = selected ? Theme.PrimaryText : Theme.SecondaryText;
            _back.Background = selected ? Theme.TileBrush : Theme.TransparentBrush;
            _back.BorderBrush = selected ? Theme.TileBorderBrush : Theme.TransparentBrush;
            var color = StateColor(s.State);
            _logoBrush.Color = color;
            _ring.Set(s.Progress?.Fraction ?? 0, color, animate);
            if (s.State != _state)
            {
                _state = s.State;
                // Waiting on the person: the tab breathes so a session needing you in the background is noticed.
                Pulse(this, s.State is ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput && !selected, ClaudeMotion.PermissionPulse, 0.55);
            }
            ToolTipService.SetToolTip(this, s.DisplayName == s.ProjectName ? $"{s.ProjectName} · {ClaudeCodeTabViewModel.StateText(s)}"
                : $"{s.DisplayName}\n{s.ProjectName} · {ClaudeCodeTabViewModel.StateText(s)}");
            IsHitTestVisible = several;
        }
    }

    /// <summary>One task: a status glyph and its label.</summary>
    private sealed class TaskRow : Grid
    {
        private readonly Grid _glyph = new() { Width = ClaudeMotion.GlyphBox, Height = ClaudeMotion.GlyphBox, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _label = Caption(Theme.SecondaryText);
        private ClaudeTaskStatus? _status;

        public TaskRow()
        {
            MinHeight = ClaudeMotion.RowHeight;
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Children.Add(_glyph);
            _label.FontSize = Theme.FontBody - 1;
            _label.Margin = new Thickness(Theme.S2, 0, 0, 0);
            SetColumn(_label, 1);
            Children.Add(_label);
        }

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
            FadeTo(_label, item.Status == ClaudeTaskStatus.Done ? ClaudeMotion.DoneOpacity : 1, animate);

            _glyph.Children.Clear();
            FrameworkElement g = item.Status switch
            {
                ClaudeTaskStatus.Done => new VectorIcon { Data = Icons.Check, Size = 12, Foreground = new SolidColorBrush(ClaudeMotion.Done) },
                ClaudeTaskStatus.Active => ActiveGlyph(),
                _ => new Ellipse { Width = 9, Height = 9, Stroke = Theme.TertiaryText, StrokeThickness = 1.4 },
            };
            g.HorizontalAlignment = HorizontalAlignment.Center;
            g.VerticalAlignment = VerticalAlignment.Center;
            _glyph.Children.Add(g);
            if (animate) Motions.PopIn(g);
        }

        private static FrameworkElement ActiveGlyph()
        {
            var g = new Grid { Width = 14, Height = 14 };
            g.Children.Add(new Ellipse { Width = 14, Height = 14, Stroke = new SolidColorBrush(ClaudeMotion.Working), StrokeThickness = 1.4, Opacity = 0.4 });
            var core = new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(ClaudeMotion.Working), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(core);
            g.Loaded += (_, _) => Pulse(core, true, Motion.ThinkingPulsePeriod);
            return g;
        }
    }

    /// <summary>One subagent: a spinner while it runs (a tick once done), what it's doing, and for how long.</summary>
    private sealed class AgentRow : Grid
    {
        private readonly Grid _glyph = new() { Width = ClaudeMotion.GlyphBox, Height = ClaudeMotion.GlyphBox, VerticalAlignment = VerticalAlignment.Center };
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

        public void Apply(ClaudeAgentInfo a, bool animate)
        {
            _agent = a;
            string type = string.IsNullOrEmpty(a.Type) ? "Agent" : a.Type!;
            _label.Text = a.Description is { Length: > 0 } d ? d : type;
            ToolTipService.SetToolTip(this, a.Description is { Length: > 0 } ? $"{type}: {a.Description}" : type);
            if (_running == a.Running) return;
            _running = a.Running;
            _label.Foreground = a.Running ? Theme.PrimaryText : Theme.TertiaryText;
            _glyph.Children.Clear();
            FrameworkElement g;
            if (a.Running)
            {
                var ring = new ClaudeRing(12, 1.6);
                ring.Set(0.3, ClaudeMotion.Working, animate: false);
                ring.Loaded += (_, _) => ring.Spin(true);
                g = ring;
            }
            else g = new VectorIcon { Data = Icons.Check, Size = 12, Foreground = new SolidColorBrush(ClaudeMotion.Done) };
            g.HorizontalAlignment = HorizontalAlignment.Center;
            g.VerticalAlignment = VerticalAlignment.Center;
            _glyph.Children.Add(g);
            if (animate) Motions.PopIn(g);
        }

        public void UpdateClock(DateTime now)
        {
            if (_agent is not { } a) return;
            _time.Text = ClaudeProgressView.Elapsed((a.FinishedAt ?? now) - a.StartedAt);
        }
    }

    private static void FadeTo(UIElement el, double to, bool animate)
    {
        var v = Anim.VisualOf(el);
        if (!animate) { v.StopAnimation("Opacity"); v.Opacity = (float)to; return; }
        var a = v.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, (float)to);
        a.Duration = TimeSpan.FromMilliseconds(ClaudeMotion.ColorMs);
        v.StartAnimation("Opacity", a);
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
