using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.Mascots;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// Dev (<c>--mascot-lab [tour|stress]</c>): the spec file's three sections side by side with it, without the notch (it
/// skips the single-instance lock, so it runs beside your notch): the seven roles and eight states at S 6 on the spec's
/// cards, and the real Claude page fed by a fake session (<see cref="ClaudeMascotDemo"/>) with buttons for every main
/// state, adding agents of each role, finishing one or all, the scripted tour and the stress run. Nothing is stored.
/// </summary>
public sealed class MascotLabWindow : Window
{
    private readonly ClaudeSessions _sessions;
    private readonly ClaudeMascotDemo _demo;
    private readonly ClaudePageViewModel _vm;
    private int _nextRole;

    public MascotLabWindow(SettingsService settings, string[] args)
    {
        Title = "Nib mascot lab";
        var q = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        _sessions = new ClaudeSessions(a => q.TryEnqueue(() => a()));
        _demo = new ClaudeMascotDemo(_sessions);
        _vm = new ClaudePageViewModel(settings, null) { IsDemo = true, DemoSleepAfter = TimeSpan.FromSeconds(6) };
        _vm.Source = _sessions;

        var stack = new StackPanel { Margin = new Thickness(24), Spacing = 0 };
        stack.Children.Add(H2("1 · Subagent roles"));
        var roles = Grid();
        for (int i = 0; i < MascotData.Roles.Length; i++)
        {
            var sprite = new MascotSprite(6);
            sprite.ShowRole((MascotRole)i, i, MascotPattern.Card);
            roles.Children.Add(Card(sprite, MascotData.Roles[i].Name, MascotData.Roles[i].Desc));
        }
        stack.Children.Add(roles);
        stack.Children.Add(H2("2 · Main character states"));
        var states = Grid();
        for (int i = 0; i < MascotData.States.Length; i++)
        {
            var sprite = new MascotSprite(6);
            sprite.ShowState((MascotState)i, animate: false);
            states.Children.Add(Card(sprite, MascotData.States[i].Name, MascotData.States[i].Desc));
        }
        stack.Children.Add(states);

        stack.Children.Add(H2("3 · Claude page (the real page, fake session)"));
        var page = new ClaudePage(_vm) { Width = Theme.ExpandedWidth - Theme.ExpandedPadding.Left - Theme.ExpandedPadding.Right };
        page.BaseHeight = Theme.ExpandedContentHeight - Theme.HeaderHeight - Theme.S2 - Theme.FooterHeight;
        var notch = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0)), CornerRadius = new CornerRadius(26),
            Padding = new Thickness(Theme.ExpandedPadding.Left, 14, Theme.ExpandedPadding.Right, 12),
            HorizontalAlignment = HorizontalAlignment.Left, Child = page,
        };
        stack.Children.Add(notch);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Button("Add agent", () => { _demo.AddAgent((MascotRole)(_nextRole++ % 7)); }));
        buttons.Children.Add(Button("Finish an agent", _demo.FinishOne));
        buttons.Children.Add(Button("Finish all agents", _demo.FinishAll));
        buttons.Children.Add(Button("Tour", () => _ = _demo.TourAsync()));
        buttons.Children.Add(Button("Stress", () => _ = _demo.StressAsync()));
        stack.Children.Add(buttons);
        var stateButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        for (int i = 0; i < MascotData.States.Length; i++)
        {
            var s = (MascotState)i;
            stateButtons.Children.Add(Button(MascotData.States[i].Name, () => _demo.SetState(s)));
        }
        stack.Children.Add(stateButtons);
        var roleButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        foreach (var (role, _, _) in ClaudeMascotDemo.Roles)
            roleButtons.Children.Add(Button("+ " + role, () => _demo.AddAgent(role)));
        stack.Children.Add(roleButtons);

        // Every page's icon as the navigator, header and Settings ▸ Layout draw it (the Claude page: the Claude logo).
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(14, 10, 14, 10), Background = new SolidColorBrush(Color.FromArgb(255, 0x10, 0x10, 0x10)), HorizontalAlignment = HorizontalAlignment.Left };
        foreach (var def in PageRegistry.All)
        {
            var cell = new StackPanel { Spacing = 4 };
            cell.Children.Add(ClaudeLogo.ForPage(def, 18, Theme.PrimaryText));
            cell.Children.Add(new TextBlock { Text = def.Name, FontSize = 10, Foreground = new SolidColorBrush(Color.FromArgb(255, 0x99, 0x99, 0x99)), HorizontalAlignment = HorizontalAlignment.Center });
            icons.Children.Add(cell);
        }
        stack.Children.Add(icons);

        // The page first (it is what changes), the sprite galleries below it.
        for (int i = 0; i < 4; i++) { var el = stack.Children[0]; stack.Children.RemoveAt(0); stack.Children.Add(el); }
        Content = new ScrollViewer
        {
            Content = stack, Background = new SolidColorBrush(Color.FromArgb(255, 0x2A, 0x2A, 0x2A)),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollMode = ScrollMode.Auto,
        };
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1500, 1150));

        _demo.Start();
        _vm.IsVisible = true;
        _demo.StartChatter();
        string? auto = Array.FindIndex(args, a => a.Equals("--mascot-lab", StringComparison.OrdinalIgnoreCase)) is var at and >= 0 && at + 1 < args.Length && !args[at + 1].StartsWith("--") ? args[at + 1] : null;
        if (auto == "tour") _ = _demo.TourAsync();
        else if (auto == "stress") _ = _demo.StressAsync();
        else if (auto == "transitions") _ = TransitionsAsync();
        else if (auto == "openclose") _ = OpenCloseAsync();
        else if (auto == "tabs")
        {
            // Seven chats: more tabs than fit, for the tab scroller, its fades and the × that hides a chat.
            foreach (var name in new[] { "Notch Link phone app", "Spotify playlists", "Lyrics timing", "Settings search", "Release 2.12", "Usage rings" })
                new ClaudeMascotDemo(_sessions, title: name).Start();
        }
        else if (auto is "three" or "alloc")
        {
            ClaudeAgentsPanel.AllocProbe = auto == "alloc";
            if (auto == "alloc") _demo.StopChatter(); // steady state: no text changes
            for (int i = 0; i < 3; i++) _demo.AddAgent((MascotRole)(_nextRole++ % 7));
        }
        Closed += (_, _) => { _demo.StopChatter(); Application.Current.Exit(); };
    }

    /// <summary>For frame-by-frame captures: three agents, all finish (staggered) at 4 s, alone mode, one new agent at 8.5 s.</summary>
    private async Task TransitionsAsync()
    {
        _demo.StopChatter();
        for (int i = 0; i < 3; i++) _demo.AddAgent((MascotRole)(_nextRole++ % 7));
        await Task.Delay(4000);
        _demo.FinishAll();
        await Task.Delay(4500);
        _demo.AddAgent(MascotRole.Coder);
    }

    /// <summary>
    /// Dev (<c>--mascot-lab openclose</c>): the page goes off screen and back every 3 s, as when the notch closes and opens
    /// onto it, with three agents chattering. Logs to %TEMP%\mascot-open.txt how long going live took on the UI thread
    /// and the frame gaps in the 1.5 s after it (frames over 25 ms are dropped frames at 60 Hz).
    /// </summary>
    private async Task OpenCloseAsync()
    {
        for (int i = 0; i < 3; i++) _demo.AddAgent((MascotRole)(_nextRole++ % 7));
        string log = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mascot-open.txt");
        var gaps = new List<double>();
        TimeSpan last = TimeSpan.Zero;
        bool watching = false;
        EventHandler<object> onFrame = (_, e) =>
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (watching && last != TimeSpan.Zero) gaps.Add((now - last).TotalMilliseconds);
            last = now;
        };
        CompositionTarget.Rendering += onFrame;
        await Task.Delay(2000);
        for (int round = 1; round <= 8; round++)
        {
            _vm.IsVisible = false;
            // Control: the same window with the page hidden (the panel idle), to see the machine's own noise.
            gaps.Clear();
            last = TimeSpan.Zero;
            watching = true;
            await Task.Delay(1500);
            watching = false;
            System.IO.File.AppendAllText(log, $"round {round} hidden: {gaps.Count} frames, {gaps.Count(g => g > 25)} over 25 ms, worst {(gaps.Count > 0 ? gaps.Max() : 0):0.0} ms\n");
            gaps.Clear();
            last = TimeSpan.Zero;
            watching = true;
            ClaudeAgentsPanel.ResetProbe();
            ClaudeAgentTag.RenderMaxMs = 0; ClaudeAgentTag.Renders = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            _vm.IsVisible = true;
            double goLive = sw.Elapsed.TotalMilliseconds;
            await Task.Delay(1500);
            watching = false;
            int dropped = gaps.Count(g => g > 25);
            System.IO.File.AppendAllText(log, $"round {round}: going live {goLive:0.0} ms, {gaps.Count} frames, {dropped} over 25 ms, " +
                $"worst {(gaps.Count > 0 ? gaps.Max() : 0):0.0} ms, frame loop avg {(ClaudeAgentsPanel.ProbeFrames > 0 ? ClaudeAgentsPanel.ProbeTotalMs / ClaudeAgentsPanel.ProbeFrames : 0):0.00} ms max {ClaudeAgentsPanel.ProbeMaxMs:0.00} ms, text redraws {ClaudeAgentTag.Renders} max {ClaudeAgentTag.RenderMaxMs:0.0} ms, frames baked {MascotFrameCache.TotalBaked}\n");
        }
        CompositionTarget.Rendering -= onFrame;
        System.IO.File.AppendAllText(log, "done\n");
    }

    private static TextBlock H2(string text) => new()
    {
        Text = text, FontSize = 16, Foreground = new SolidColorBrush(Color.FromArgb(255, 0xBB, 0xBB, 0xBB)), Margin = new Thickness(0, 28, 0, 10),
    };

    private static VariableSizedWrapGrid Grid() => new() { Orientation = Orientation.Horizontal, ItemWidth = 170, ItemHeight = 190, MaximumRowsOrColumns = 8 };

    private static Border Card(UIElement sprite, string name, string desc)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4 };
        if (sprite is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(sprite);
        panel.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = new SolidColorBrush(Color.FromArgb(255, 0xEE, 0xEE, 0xEE)), HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = new SolidColorBrush(Color.FromArgb(255, 0x99, 0x99, 0x99)), TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center });
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 0x1E, 0x1E, 0x1E)), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4, 10, 4, 10), Margin = new Thickness(0, 0, 10, 10), Child = panel,
        };
    }

    private static Button Button(string text, Action click)
    {
        var b = new Button { Content = text };
        b.Click += (_, _) => { try { click(); } catch (Exception ex) { App.LogError(ex); } };
        return b;
    }
}
