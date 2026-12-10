using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;

namespace DynamicNotch;

/// <summary>
/// The Claude page's window-level rules: it shows the sessions the closed strip reads (demo ones under --claude-demo),
/// it follows the session the closed notch follows until the person picks a tab (which the closed notch then follows
/// too), a click on the closed Claude strip opens the notch on it, and the mouse wheel over the closed strip steps
/// through the open sessions.
/// </summary>
public sealed partial class NotchWindow
{
    /// <summary>The session the person picked (wheel on the closed strip, or a tab on the page); null = automatic.</summary>
    private string? _claudeManualId;

    private void BuildClaudePage()
    {
        Vm.Claude.Picked += id => { _claudeManualId = id; RefreshClaude(); };
        // The mascot panel grows and shrinks the Claude page: the notch follows on its own spring.
        _frame.Claude.TargetExtraChanged += () => { if (_state != NotchState.Collapsed && ClaudePageTall) ApplyTargets(); };
        NotchRoot.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(ClaudeWheel), handledEventsToo: false);
    }

    /// <summary>Points the page at the sessions the strip reads, and at the session the strip follows.</summary>
    private void SyncClaudePage()
    {
        Vm.Claude.IsDemo = _claudeDemoSessions != null;
        Vm.Claude.Source = ClaudeSource;
        Vm.Claude.FollowId = _claudeFocusId ?? _claudeManualId;
    }

    /// <summary>On screen: the notch is open and settled on the Claude page (or its header pop-up), nothing over it.</summary>
    private void UpdateClaudePageVisible()
    {
        if (_frame?.Claude is null) return;
        bool onPage = Vm.CurrentPage == PageId.Claude && Vm.Overlay == NotchOverlay.None && !_frame.Popup.IsOpen;
        Vm.Claude.IsVisible = OpenAndSettled && (onPage || _frame.Popup.Current == PageId.Claude);
    }

    /// <summary>The Claude page is the one showing in the notch (its height may follow the mascot panel).</summary>
    private bool ClaudePageTall => Vm.CurrentPage == PageId.Claude && !Vm.IsAskPage && !Vm.IsPaletteOpen && !_frame.Popup.IsOpen;

    /// <summary>The open notch's height on the Claude page.</summary>
    private double ClaudePageHeight => Theme.ExpandedHeight + _frame.Claude.TargetExtraHeight;

    /// <summary>A press on the closed notch while the Claude strip has it opens the notch on the Claude page.</summary>
    private void ClaudeClosedPress()
    {
        if (_state == NotchState.Collapsed && ClaudeStripShown && Vm.Pages.IsEnabled(PageId.Claude)) Vm.GoTo(PageId.Claude);
    }

    private DateTime _claudeWheelAt;

    /// <summary>The wheel over the closed Claude strip (or its compact form) steps through the open sessions.</summary>
    private void ClaudeWheel(object sender, PointerRoutedEventArgs e)
    {
        if (_state != NotchState.Collapsed || !(_claudeStripOn || _claudeCompactOn) || ClaudeSource is not { } source) return;
        var open = source.All.Where(s => s.State is ClaudeSessionState.Working or ClaudeSessionState.Compacting
            or ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput).OrderBy(s => s.StartedAt).ToList();
        if (open.Count < 2) return;
        e.Handled = true;
        if (DateTime.UtcNow - _claudeWheelAt < TimeSpan.FromMilliseconds(Views.NavigatorTuning.WheelCooldownMs)) return;
        _claudeWheelAt = DateTime.UtcNow;
        int delta = e.GetCurrentPoint(NotchRoot).Properties.MouseWheelDelta;
        int at = Math.Max(0, open.FindIndex(s => s.Id == (_claudeFocusId ?? _claudeManualId)));
        int next = ((at + (delta < 0 ? 1 : -1)) % open.Count + open.Count) % open.Count;
        _claudeManualId = open[next].Id;
        _claudeCycleShownUntil = DateTime.UtcNow.AddMilliseconds(Views.ClaudeMotion.CyclePositionMs);
        _claudeCyclePosition = (next + 1, open.Count);
        RefreshClaude();
    }

    /// <summary>
    /// Dev (--claude-demo page): two sessions for the Claude page. The first works through a task list, starts two
    /// subagents and fills its context window past the warning; the second works in the background and then asks for
    /// permission. Nothing reaches Claude Code.
    /// </summary>
    private static async Task ClaudePageDemoAsync(ClaudeSessions sessions)
    {
        string main = Guid.NewGuid().ToString(), other = Guid.NewGuid().ToString();
        DateTime t = DateTime.UtcNow;
        void Send(string sid, string name, string? tool = null, string? input = null, System.Text.Json.Nodes.JsonObject? extra = null)
        {
            var o = new System.Text.Json.Nodes.JsonObject
            {
                ["hook_event_name"] = name,
                ["session_id"] = sid,
                ["cwd"] = sid == main ? @"C:\Projects\Dynamic Island Project" : @"C:\Projects\notch-link-phone",
            };
            if (tool != null) o["tool_name"] = tool;
            if (input != null) o["tool_input"] = System.Text.Json.Nodes.JsonNode.Parse(input);
            if (extra != null) foreach (var (k, v) in extra) o[k] = v?.DeepClone();
            t = DateTime.UtcNow > t ? DateTime.UtcNow : t.AddMilliseconds(1);
            if (ClaudeHookEvent.Parse(o, t) is { } e) sessions.Apply(e);
        }
        long tokens = 61_000;
        async Task Tool(string sid, string tool, string input, int ms = 1100)
        {
            Send(sid, "PreToolUse", tool, input);
            await Task.Delay(ms);
            Send(sid, "PostToolUse", tool, input);
            if (sid == main)
            {
                tokens += 6_000; // ends near 90 %: past the "compacts soon" mark
                sessions.SetContext(main, new ClaudeContextInfo(tokens, 200_000, DateTime.UtcNow));
            }
        }
        string Plan(int done)
        {
            string[] names = { "Look at the notch pages", "Extend the session data", "Build the Claude page", "Wire the page and palette", "Add wheel cycling", "Run the demo" };
            return "{\"items\":[" + string.Join(",", names.Select((n, i) =>
                $"{{\"content\":\"{n}\",\"status\":\"{(i < done ? "completed" : i == done ? "in_progress" : "pending")}\"}}")) + "]}";
        }

        Send(main, "SessionStart", extra: new() { ["source"] = "startup", ["model"] = "claude-opus-5-5", ["session_title"] = "Claude page in expanded notch" });
        Send(other, "SessionStart", extra: new() { ["source"] = "startup", ["session_title"] = "Phone file transfer" });
        Send(main, "UserPromptSubmit");
        sessions.SetContext(main, new ClaudeContextInfo(tokens, 200_000, DateTime.UtcNow));

        var background = Task.Run(async () =>
        {
            await Task.Delay(6000); // the page opens on the first session; this one joins in a moment later
            Send(other, "UserPromptSubmit");
            for (int i = 0; i < 4; i++)
            {
                await Tool(other, "Read", $"{{\"file_path\":\"C:\\\\p\\\\Chat{i}.kt\"}}", 1800);
                await Tool(other, "Bash", "{\"description\":\"build the debug APK\"}", 2600);
            }
            Send(other, "PreToolUse", "Bash", "{\"description\":\"install the APK on the phone\"}");
            Send(other, "PermissionRequest", "Bash");
        });

        await Tool(main, "mcp__ccd_turn__update_plan", Plan(0), 300);
        await Tool(main, "Read", "{\"file_path\":\"C:\\\\p\\\\PageRegistry.cs\"}");
        await Tool(main, "Read", "{\"file_path\":\"C:\\\\p\\\\ExpandedFrame.cs\"}");
        await Tool(main, "Read", "{\"file_path\":\"C:\\\\p\\\\PhonePage.cs\"}");
        Send(main, "PreToolUse", "Agent", "{\"description\":\"Find the page wiring\",\"subagent_type\":\"Explore\"}");
        Send(main, "SubagentStart", extra: new() { ["agent_id"] = "a1", ["agent_type"] = "Explore" });
        Send(main, "PreToolUse", "Agent", "{\"description\":\"Check hook stop semantics\",\"subagent_type\":\"claude-code-guide\"}");
        Send(main, "SubagentStart", extra: new() { ["agent_id"] = "a2", ["agent_type"] = "claude-code-guide" });
        await Task.Delay(3500);
        Send(main, "SubagentStop", extra: new() { ["agent_id"] = "a2", ["agent_type"] = "claude-code-guide" });
        await Task.Delay(2500);
        Send(main, "SubagentStop", extra: new() { ["agent_id"] = "a1", ["agent_type"] = "Explore" });
        await Tool(main, "mcp__ccd_turn__update_plan", "{\"advance\":true}", 300);
        await Tool(main, "Edit", "{\"file_path\":\"C:\\\\p\\\\ClaudeSessions.cs\"}", 1600);
        await Tool(main, "Bash", "{\"description\":\"run the hooks selftest\"}", 2400);
        await Tool(main, "mcp__ccd_turn__update_plan", "{\"advance\":true}", 300);
        await Tool(main, "Write", "{\"file_path\":\"C:\\\\p\\\\ClaudePage.cs\"}", 2000);
        await Tool(main, "mcp__ccd_turn__update_plan", "{\"advance\":true}", 300);
        await Tool(main, "Edit", "{\"file_path\":\"C:\\\\p\\\\ExpandedFrame.cs\"}", 1400);
        await Tool(main, "Edit", "{\"file_path\":\"C:\\\\p\\\\CommandPaletteViewModel.cs\"}", 1400);
        await Tool(main, "mcp__ccd_turn__update_plan", "{\"advance\":true}", 300);
        await Tool(main, "Edit", "{\"file_path\":\"C:\\\\p\\\\NotchWindow.ClaudePage.cs\"}", 1800);
        await Tool(main, "mcp__ccd_turn__update_plan", "{\"advance\":true}", 300);
        await Tool(main, "Bash", "{\"description\":\"build and play the page demo\"}", 3000);
        await Tool(main, "mcp__ccd_turn__update_plan", "{\"advance\":true}", 300);
        Send(main, "Stop");
        await background;
        await Task.Delay(8000);
    }

    /// <summary>After a wheel step the strip briefly says which session of how many it shows ("2/3").</summary>
    private DateTime _claudeCycleShownUntil;
    private (int At, int Of) _claudeCyclePosition;
}
