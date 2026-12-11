using System.Numerics;
using DynamicNotch.Animation;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.ViewModels;
using DynamicNotch.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace DynamicNotch;

/// <summary>
/// Claude Code on the closed notch: while a session works, the closed notch shows its progress strip
/// (<see cref="ClaudeProgressView"/>: stage, X/Y tasks, percentage or elapsed time) in place of the usual content, or a
/// compact indicator beside it, as Settings ▸ Claude Code ▸ Priority says:
/// <list type="bullet">
/// <item>"claude": the strip whenever Claude works.</item>
/// <item>"balanced" (default): the strip, except that a running focus or quick timer keeps the closed notch (Claude then
/// shows compact beside it).</item>
/// <item>"content": the usual content stays; Claude shows compact.</item>
/// </list>
/// In every mode the moments that need the person (permission, a question, an error) and the completion moment take the
/// full strip while they last. Like the lyric line, the strip cross-fades with the closed content ("Claude" spring) and
/// the notch's width springs to fit it.
/// </summary>
public sealed partial class NotchWindow
{
    private ClaudeCodeService? _claude;
    private ClaudeProgressView _claudeStrip = null!, _claudeCompact = null!;
    private CompSpring _claudeShow = null!;
    private bool _claudeStripOn, _claudeCompactOn;
    private ClaudeStripState? _claudeLastShownState;
    private ClaudeStripModel? _claudeModel;
    private string? _claudeFocusId, _claudeTextFocus;
    private DateTime _claudeTextAt, _claudeFocusAt;
    private DispatcherQueueTimer _claudeExpiry = null!, _claudeDwell = null!;

    /// <summary>Dev (--claude-demo): sessions played by the demo instead of the real hooks.</summary>
    private ClaudeSessions? _claudeDemoSessions;

    private void BuildClaude()
    {
        var n = _shape.Props;
        var c = _shape.Compositor;
        _claudeStrip = new ClaudeProgressView(compact: false)
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
        };
        ContentRoot.Children.Insert(ContentRoot.Children.IndexOf(CollapsedLayer) + 1, _claudeStrip);
        _claudeShow = new CompSpring(n, "Claude", ClaudeMotion.Show, 0);
        var sv = Anim.VisualOf(_claudeStrip);
        sv.CenterPoint = new Vector3((float)ClaudeMotion.StripWidth / 2, (float)Theme.CollapsedHeight / 2, 0);
        sv.StartAnimation("Opacity", Anim.Expr(c, "Clamp(N.Collapsed, 0, 1) * Clamp(N.Claude, 0, 1)", ("N", n)));
        sv.StartAnimation("Scale", Anim.Expr(c, "Vector3(0.94 + 0.06 * Clamp(N.Claude, 0, 1), 0.94 + 0.06 * Clamp(N.Claude, 0, 1), 1)", ("N", n)));
        // Motion blur (docs/BLUR-PLAN.md Phase B): a layer riding on the strip, blurred while it shows or leaves, sharp
        // once up. Only while the closed content can show (the strip is invisible in the open notch). Reads N.Claude only.
        var stripBlur = new BlurLayer(c, "strip");
        var stripBlurHost = c.CreateContainerVisual();
        Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetElementChildVisual(_claudeStrip, stripBlurHost);
        stripBlur.Attach(stripBlurHost);
        stripBlur.SetBounds(Vector3.Zero, new Vector2((float)ClaudeMotion.StripWidth, (float)Theme.CollapsedHeight));
        _claudeStrip.SizeChanged += (_, e) => stripBlur.SetBounds(Vector3.Zero, new Vector2((float)e.NewSize.Width, (float)e.NewSize.Height));
        stripBlur.Drive(BlurExpr.Appear("N.Claude"), BlurTuning.ClaudeStrip, ("N", n));
        stripBlur.Follow(_claudeShow, when: () => _collapsedContent.Target > 0 || _collapsedContent.Value > 0.01);

        _claudeCompact = new ClaudeProgressView(compact: true)
        {
            Margin = new Thickness(0, 0, Theme.S2, 0),
            Visibility = Visibility.Collapsed,
        };
        CollapsedRight.Children.Insert(0, _claudeCompact);
        _claudeCompact.LayoutWidthChanged += () => ApplyTargets();

        var q = DispatcherQueue.GetForCurrentThread();
        _claudeExpiry = OneShot(q, 1000, RefreshClaude);
        _claudeDwell = OneShot(q, ClaudeMotion.StageDwellMs, RefreshClaude);
        ClaudeMotion.Apply(Vm.Settings.Current);
        Mascots.MascotMotion.Apply(Vm.Settings.Current);
        Vm.Settings.Changed += () => { ClaudeMotion.Apply(Vm.Settings.Current); Mascots.MascotMotion.Apply(Vm.Settings.Current); };
        Vm.Settings.Changed += RefreshClaude;
    }

    /// <summary>Hands the notch the Claude Code service (App, after the window is built).</summary>
    public void AttachClaudeCode(ClaudeCodeService service)
    {
        _claude = service;
        service.Sessions.Changed += RefreshClaude;
        service.Changed += RefreshClaude;
        AttachPermissions(service.Permissions);
        RefreshClaude();
    }

    private ClaudeSessions? ClaudeSource => _claudeDemoSessions ?? (_claude is { State: ClaudeCodeState.Running } s ? s.Sessions : null);

    /// <summary>Re-reads the sessions: which one the notch follows, what its strip says, and where it shows.</summary>
    private void RefreshClaude()
    {
        if (_claudeStrip is null) return;
        try
        {
            var model = PickClaude(out var nextExpiry);
            _claudeExpiry.Stop();
            if (nextExpiry is { } at)
            {
                _claudeExpiry.Interval = TimeSpan.FromMilliseconds(Math.Max(50, (at - DateTime.UtcNow).TotalMilliseconds + 30));
                _claudeExpiry.Start();
            }

            // Stage text: a new line waits until the previous one has been up a moment (quick tools don't flicker),
            // unless the state changed.
            // A different session (a wheel step, another took over) shows at once.
            bool sameSession = _claudeFocusId == _claudeTextFocus;
            _claudeTextFocus = _claudeFocusId;
            if (sameSession && model != null && _claudeModel != null && model.State == _claudeModel.State && model.Text != _claudeModel.Text)
            {
                double since = (DateTime.UtcNow - _claudeTextAt).TotalMilliseconds;
                if (since < ClaudeMotion.StageDwellMs)
                {
                    model = model with { Text = _claudeModel.Text };
                    _claudeDwell.Stop();
                    _claudeDwell.Interval = TimeSpan.FromMilliseconds(ClaudeMotion.StageDwellMs - since + 20);
                    _claudeDwell.Start();
                }
            }
            if (model != null && model.Text != _claudeModel?.Text) _claudeTextAt = DateTime.UtcNow;

            bool wasShown = _claudeModel != null;
            _claudeModel = model;
            if (model != null)
            {
                bool animate = wasShown || _claudeStripOn;
                _claudeStrip.Apply(model, animate);
                _claudeCompact.Apply(model, animate);
            }
            ApplyTargets();
            SyncClaudePage();
        }
        catch (Exception ex) { App.LogError(ex); } // raised from timers and session events: never let it end the app
    }

    /// <summary>
    /// The session to follow (needs permission › needs input › just failed › working › just finished; newest first
    /// within each) and its strip. <paramref name="nextExpiry"/> is when a finished / failed one stops showing.
    /// </summary>
    private ClaudeStripModel? PickClaude(out DateTime? nextExpiry)
    {
        nextExpiry = null;
        var settings = Vm.Settings.Current;
        if (ClaudeSource is not { } source || !settings.ClaudeProgressEnabled) { _claudeFocusId = null; return null; }
        var now = DateTime.UtcNow;
        var doneFor = TimeSpan.FromMilliseconds(ClaudeMotion.DoneHoldMs);
        var errorFor = TimeSpan.FromMilliseconds(ClaudeMotion.ErrorHoldMs);
        DateTime? expiry = null;

        int Rank(ClaudeSessionInfo s)
        {
            switch (s.State)
            {
                case ClaudeSessionState.NeedsPermission: return 5;
                case ClaudeSessionState.NeedsInput: return 4;
                case ClaudeSessionState.Failed when now - s.StateChangedAt < errorFor:
                    Soonest(ref expiry, s.StateChangedAt + errorFor);
                    return 3;
                case ClaudeSessionState.Working or ClaudeSessionState.Compacting: return 2;
                // The completion moment only for a session that was showing (or just stopped working).
                case ClaudeSessionState.Finished when settings.ClaudeCompletionMoment && now - s.StateChangedAt < doneFor:
                    Soonest(ref expiry, s.StateChangedAt + doneFor);
                    return 1;
                default: return 0;
            }
        }

        var all = source.All;
        // A picked session (wheel, or a tab on the page) is followed while it works; once it goes quiet the notch picks again.
        if (_claudeManualId != null && all.FirstOrDefault(s => s.Id == _claudeManualId) is not
            { State: ClaudeSessionState.Working or ClaudeSessionState.Compacting or ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput })
            _claudeManualId = null;
        // Among equals: the picked one, else the most recently active, but the followed one keeps the strip a moment
        // so two busy sessions don't flicker back and forth.
        bool sticky = now - _claudeFocusAt < TimeSpan.FromMilliseconds(ClaudeMotion.FocusDwellMs);
        var ranked = all.Select(s => (s, r: Rank(s))).Where(x => x.r > 0)
            .OrderByDescending(x => x.r)
            .ThenByDescending(x => x.s.Id == _claudeManualId)
            .ThenByDescending(x => sticky && x.s.Id == _claudeFocusId)
            .ThenByDescending(x => x.s.LastEventAt).ToList();
        nextExpiry = expiry;
        if (ranked.Count == 0) { _claudeFocusId = null; return null; }
        var focus = ranked[0].s;
        if (focus.Id != _claudeFocusId) _claudeFocusAt = now;
        _claudeFocusId = focus.Id;
        if (sticky && ranked.Count > 1) Soonest(ref expiry, _claudeFocusAt + TimeSpan.FromMilliseconds(ClaudeMotion.FocusDwellMs));
        if (now < _claudeCycleShownUntil) Soonest(ref expiry, _claudeCycleShownUntil);
        nextExpiry = expiry;
        int others = ranked.Count(x => x.s.Id != focus.Id && x.r >= 2);

        var state = focus.State switch
        {
            ClaudeSessionState.NeedsPermission => ClaudeStripState.Permission,
            ClaudeSessionState.NeedsInput => ClaudeStripState.Input,
            ClaudeSessionState.Failed => ClaudeStripState.Error,
            ClaudeSessionState.Finished => ClaudeStripState.Done,
            ClaudeSessionState.Compacting => ClaudeStripState.Compacting,
            _ => ClaudeStripState.Working,
        };
        string text = state switch
        {
            ClaudeStripState.Permission => focus.CurrentTool is { } tool ? $"Allow {ClaudeCodeTabViewModel.ToolWord(tool)}?" : "Needs your permission",
            ClaudeStripState.Input => focus.CurrentTool switch
            {
                "AskUserQuestion" => "Claude has a question",
                "ExitPlanMode" => "Plan ready for review",
                _ => "Waiting for you",
            },
            ClaudeStripState.Error => "Stopped with an error",
            ClaudeStripState.Done => $"Done · {focus.DisplayName}",
            ClaudeStripState.Compacting => "Compacting the conversation",
            // Working: the tool under way; between tools the task under way (or the last tool); else thinking.
            _ => focus.CurrentTool != null && focus.Stage != null ? focus.Stage
                 : focus.Progress?.TaskLabel ?? focus.Stage ?? "Thinking…",
        };
        // Just after a wheel step: which session, of how many.
        if (now < _claudeCycleShownUntil && focus.Id == _claudeManualId)
            text = $"{focus.DisplayName} · {_claudeCyclePosition.At}/{_claudeCyclePosition.Of}";
        var p = focus.Progress;
        return new ClaudeStripModel(state, text, p?.Fraction, p?.Done ?? 0, p?.Total ?? 0, others, focus.WorkStartedAt ?? focus.StateChangedAt);
    }

    private static void Soonest(ref DateTime? current, DateTime at)
    {
        if (current is not { } c || at < c) current = at;
    }

    /// <summary>Called from ApplyTargets (before the lyric line): whether the strip or the compact indicator shows.</summary>
    private void UpdateClaudeLayout()
    {
        if (_claudeStrip is null) return;
        var m = _claudeModel;
        bool strip = false, compact = false;
        if (m != null && !Vm.MinimalNotch)
        {
            bool attention = m.State is ClaudeStripState.Permission or ClaudeStripState.Input or ClaudeStripState.Error or ClaudeStripState.Done;
            strip = attention || Vm.Settings.Current.ClaudeClosedPriority switch
            {
                "claude" => true,
                "content" => false,
                _ => !CompactTimerShown,
            };
            compact = !strip;
        }
        _claudeStripOn = strip;
        _claudeCompactOn = compact;
        // After the completion moment the strip shrinks away softly (the Leave spring) instead of the quick fade.
        if (_state == NotchState.Collapsed || !strip)
            _claudeShow.SetTarget(strip ? 1 : 0, strip ? ClaudeMotion.Show
                : _claudeLastShownState == ClaudeStripState.Done && !ClaudeMotion.Plain ? ClaudeMotion.Leave : Motion.FadeOut);
        if (strip && m != null) _claudeLastShownState = m.State;
        _claudeCompact.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        UpdateClaudeActive();
    }

    /// <summary>The views' loops run only while they're on screen.</summary>
    private void UpdateClaudeActive()
    {
        if (_claudeStrip is null) return;
        bool closed = _state == NotchState.Collapsed && !_fullscreenHidden;
        _claudeStrip.SetActive(_claudeStripOn && closed);
        _claudeCompact.SetActive(_claudeCompactOn && closed);
    }

    /// <summary>The strip has the closed notch (the lyric line and the usual width give way).</summary>
    private bool ClaudeStripShown => _claudeStripOn;

    /// <summary>Extra closed width on each side for the compact indicator.</summary>
    private double ClaudeCompactExtra => _claudeCompactOn ? _claudeCompact.LayoutWidth + Theme.S2 : 0;

    // ---- Dev: --claude-demo [run|permission|input|error|done|notasks|all] -------------------------------------------
    /// <summary>Plays fake hook events into a private session list (nothing reaches Claude Code or the real sessions).</summary>
    public async Task ClaudeDemoAsync(string which)
    {
        var sessions = new ClaudeSessions(a => DispatcherQueue.TryEnqueue(() => a()));
        _claudeDemoSessions = sessions;
        sessions.Changed += RefreshClaude;
        var id = Guid.NewGuid().ToString();
        DateTime t = DateTime.UtcNow;
        void Send(string name, string? tool = null, System.Text.Json.Nodes.JsonObject? extra = null)
        {
            var o = new System.Text.Json.Nodes.JsonObject
            {
                ["hook_event_name"] = name,
                ["session_id"] = id,
                ["cwd"] = @"C:\Projects\Dynamic Island Project",
            };
            if (tool != null) o["tool_name"] = tool;
            if (extra != null) foreach (var (k, v) in extra) o[k] = v?.DeepClone();
            t = t.AddMilliseconds(1);
            if (ClaudeHookEvent.Parse(o, DateTime.UtcNow > t ? DateTime.UtcNow : t) is { } e) sessions.Apply(e);
        }
        System.Text.Json.Nodes.JsonObject Input(string json) => new() { ["tool_input"] = System.Text.Json.Nodes.JsonNode.Parse(json) };
        string Todos(int done, int active = -1)
        {
            string[] names = { "Read the notch layout", "Add the progress strip", "Wire the closed notch", "Add the settings", "Test every state" };
            var items = names.Select((n, i) => $"{{\"content\":\"{n}\",\"activeForm\":\"{n.Replace("Read", "Reading").Replace("Add", "Adding").Replace("Wire", "Wiring").Replace("Test", "Testing")}\",\"status\":\"{(i < done ? "completed" : i == (active < 0 ? done : active) ? "in_progress" : "pending")}\"}}");
            return $"{{\"todos\":[{string.Join(",", items)}]}}";
        }
        async Task Tool(string tool, string input, int ms = 1400)
        {
            Send("PreToolUse", tool, Input(input));
            await Task.Delay(ms);
            Send("PostToolUse", tool, Input(input));
        }
        async Task Run(bool tasks, string ending)
        {
            Send("SessionStart", extra: new() { ["source"] = "startup" });
            Send("UserPromptSubmit");
            await Task.Delay(1500);
            if (tasks) await Tool("TodoWrite", Todos(0), 200);
            await Tool("Read", "{\"file_path\":\"C:\\\\Projects\\\\src\\\\NotchWindow.xaml\"}");
            await Tool("Grep", "{\"pattern\":\"Collapsed\"}", 900);
            if (tasks) await Tool("TodoWrite", Todos(1), 200);
            await Tool("Edit", "{\"file_path\":\"C:\\\\Projects\\\\src\\\\Views\\\\ClaudeProgressView.cs\"}", 1800);
            await Tool("Bash", "{\"description\":\"Build the notch app in Debug and check every new view compiles without warnings\"}", 4200);
            if (tasks) await Tool("TodoWrite", Todos(2), 200);
            switch (ending)
            {
                case "permission":
                    Send("PreToolUse", "Bash", Input("{\"description\":\"Run the tests\"}"));
                    Send("PermissionRequest", "Bash");
                    await Task.Delay(5000);
                    Send("PostToolUse", "Bash");
                    break;
                case "input":
                    Send("PreToolUse", "AskUserQuestion", Input("{}"));
                    await Task.Delay(5000);
                    Send("PostToolUse", "AskUserQuestion");
                    break;
                case "error":
                    Send("StopFailure");
                    await Task.Delay(ClaudeMotion.ErrorHoldMs + 1000);
                    return;
            }
            await Tool("Write", "{\"file_path\":\"C:\\\\Projects\\\\src\\\\NotchWindow.Claude.cs\"}");
            if (tasks) await Tool("TodoWrite", Todos(3), 200);
            await Tool("Edit", "{\"file_path\":\"C:\\\\Projects\\\\src\\\\Views\\\\ClaudeCodeTabView.cs\"}");
            if (tasks) await Tool("TodoWrite", Todos(4), 200);
            await Tool("Bash", "{\"description\":\"Run the demo\"}", 1600);
            if (tasks) await Tool("TodoWrite", Todos(5), 200);
            Send("Stop");
            await Task.Delay(ClaudeMotion.DoneHoldMs + 1500);
        }
        // Rapid back-to-back updates and interruptions: everything should retarget, never snap or flicker.
        async Task Stress()
        {
            Send("SessionStart", extra: new() { ["source"] = "startup" });
            Send("UserPromptSubmit");
            await Task.Delay(800);
            string[] files = { "A.cs", "B.cs", "C.cs", "D.cs" };
            for (int done = 0; done <= 4; done++)
            {
                await Tool("TodoWrite", Todos(done), 60);
                // Stage text changing every ~100 ms (the dwell keeps the line readable).
                foreach (var f in files) await Tool("Read", $"{{\"file_path\":\"C:\\\\p\\\\{f}\"}}", 100);
            }
            // The list jumping back and forth faster than the fill can settle.
            for (int i = 0; i < 6; i++) await Tool("TodoWrite", Todos(i % 2 == 0 ? 1 : 4), 120);
            // Working ⇄ permission flips inside 200 ms.
            for (int i = 0; i < 4; i++)
            {
                Send("PreToolUse", "Bash", Input("{\"description\":\"Run the tests\"}"));
                Send("PermissionRequest", "Bash");
                await Task.Delay(180);
                Send("PostToolUse", "Bash");
                await Task.Delay(150);
            }
            await Tool("TodoWrite", Todos(5), 60);
            // Done, interrupted mid-celebration by a new prompt.
            Send("Stop");
            await Task.Delay(450);
            Send("UserPromptSubmit");
            await Tool("TodoWrite", Todos(0), 60);
            await Tool("Edit", "{\"file_path\":\"C:\\\\p\\\\E.cs\"}", 600);
            await Tool("TodoWrite", Todos(3), 60);
            Send("StopFailure");
            await Task.Delay(700);
            Send("UserPromptSubmit");
            await Tool("TodoWrite", Todos(5), 900);
            Send("Stop");
            await Task.Delay(ClaudeMotion.DoneHoldMs + 1500);
        }
        try
        {
            await Task.Delay(1500);
            if (which == "stress") { await Stress(); return; }
            if (which == "page") { await ClaudePageDemoAsync(sessions); return; }
            if (which == "chats")
            {
                // Eight fake chats on the Claude page for 30 minutes (tabs, scrolling, the × that hides one), some with
                // agents at work; then the real sessions come back.
                var chats = new List<ClaudeMascotDemo>();
                string[] names = { "Pixel mascots", "Notch Link phone app", "Spotify playlists", "Lyrics timing", "Settings search", "Release 2.12", "Usage rings", "Focus timer" };
                for (int i = 0; i < names.Length; i++)
                {
                    var chat = new ClaudeMascotDemo(sessions, title: names[i]);
                    chats.Add(chat);
                    chat.Start();
                    if (i % 3 == 0) { chat.AddAgent((Mascots.MascotRole)(i % 7)); chat.AddAgent((Mascots.MascotRole)((i + 2) % 7)); chat.StartChatter(); }
                    else if (i % 3 == 1) chat.SetState(Mascots.MascotState.Coding);
                    else chat.SetState(Mascots.MascotState.Idle);
                    await Task.Delay(150);
                }
                try { await Task.Delay(TimeSpan.FromMinutes(30)); }
                finally { foreach (var chat in chats) chat.StopChatter(); }
                return;
            }
            if (which is "mascots" or "mascots-stress")
            {
                // The Claude page's mascots: every main state and agent role (with --open claude), or rapid events.
                var demo = new ClaudeMascotDemo(sessions);
                Vm.Claude.DemoSleepAfter = TimeSpan.FromSeconds(6);
                try { if (which == "mascots") await demo.TourAsync(); else await demo.StressAsync(); }
                finally { demo.StopChatter(); Vm.Claude.DemoSleepAfter = null; }
                return;
            }
            if (which.StartsWith("prompts")) { ClaudePromptsDemo(which.Length > 8 ? which[8..] : null); return; }
            if (which.StartsWith("questions")) { ClaudePromptsDemo(which.Length > 10 ? which[10..] : null, questions: true); return; }
            string[] runs = which switch
            {
                "all" => new[] { "run", "notasks", "permission", "input", "error" },
                _ => new[] { which },
            };
            foreach (var r in runs)
            {
                id = Guid.NewGuid().ToString();
                await Run(tasks: r != "notasks", ending: r is "permission" or "input" or "error" ? r : "done");
                await Task.Delay(1200);
            }
        }
        finally
        {
            sessions.Changed -= RefreshClaude;
            _claudeDemoSessions = null;
            sessions.Dispose();
            RefreshClaude();
        }
    }
}
