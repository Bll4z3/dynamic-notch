using System.Text.Json.Nodes;
using DynamicNotch.Animation;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.Interop;
using DynamicNotch.Views;

namespace DynamicNotch;

/// <summary>
/// Claude Code's permission prompts in the notch (Phase 4). When a prompt arrives the notch opens on its card
/// (<see cref="ClaudePermissionCard"/>), on its own layer ("PermOv") above the pages, Ask and the palette, and stays open
/// until every prompt is answered or has run out; then it closes again if it was the prompt that opened it. In a
/// fullscreen app it doesn't open by itself: the closed strip says "Allow Bash?" and hovering opens the card. Esc
/// closes the notch and leaves the prompt waiting (Claude Code's own prompt is still there too). The window never
/// takes focus for it; the optional shortcuts come through the keyboard hook.
/// </summary>
public sealed partial class NotchWindow
{
    private CompSpring _permOv = null!;
    private ClaudePermissions? _permSource, _claudeDemoPermissions;
    private bool _permShowing, _permOpened, _permWasVisible;

    private ClaudePermissions? PermSource => _claudeDemoPermissions ?? _claude?.Permissions;

    private void BuildPermissions()
    {
        _permOv = new CompSpring(_shape.Props, "PermOv", Motion.HeaderPopupOpen, 0);
        var card = _frame.Permission;
        card.Answered += (id, answer) => PermSource?.Answer(id, answer);
        card.NotchSizeChanged += () => { if (_state == NotchState.Expanded && _permShowing) ApplyTargets(); };
        card.ArmedChanged += UpdateKeyCapture;
        card.CursorDip = () => Native.GetCursorPos(out var pt) ? new Windows.Foundation.Point((pt.X - _winLeft) / _scale, (pt.Y - _winTop) / _scale) : null;
        Vm.Settings.Changed += UpdateKeyCapture;
    }

    /// <summary>Follows a prompt queue (the service's, or the demo's).</summary>
    private void AttachPermissions(ClaudePermissions source)
    {
        if (ReferenceEquals(_permSource, source)) return;
        if (_permSource != null) _permSource.Changed -= OnPermissionsChanged;
        _permSource = source;
        source.Changed += OnPermissionsChanged;
        OnPermissionsChanged();
    }

    private void OnPermissionsChanged()
    {
        try
        {
            var list = PermSource?.Pending ?? (IReadOnlyList<PendingPermission>)Array.Empty<PendingPermission>();
            _frame.Permission.SetQueue(list);
            bool want = list.Count > 0;
            if (want != _permShowing)
            {
                _permShowing = want;
                _permOv.SetTarget(want ? 1 : 0, want ? Motion.HeaderPopupOpen : Motion.HeaderPopupClose);
                if (want)
                {
                    _frame.Popup.CloseAll();
                    _frame.Preview.SetShown(false);
                    // Open on the prompt, as a hover would (not pinned), unless a fullscreen app or a screen selection has the screen.
                    if (_state != NotchState.Expanded && !_fullscreenHidden && !_selecting)
                    {
                        _permOpened = true;
                        _expandTimer.Stop();
                        _collapseTimer.Stop();
                        _hover = true;
                        UpdateState();
                    }
                }
                else
                {
                    // All answered: close again if the prompt opened the notch and nobody is using it now.
                    bool close = _permOpened && !_pinned && !_mouseOver && !_hasFocus && !Vm.Ask.IsBusy;
                    _permOpened = false;
                    if (close) { _hover = false; UpdateState(); }
                    else ScheduleCollapseCheck();
                }
            }
            ApplyTargets();
        }
        catch (Exception ex) { App.LogError(ex); } // raised from hook threads' posts: never let it end the app
    }

    /// <summary>Called from ApplyTargets: the card wakes its buttons afresh each time it comes into view.</summary>
    private void TrackPermissionVisible()
    {
        bool visible = _state == NotchState.Expanded && _permShowing;
        if (visible && !_permWasVisible) _frame.Permission.Rearm();
        _permWasVisible = visible;
    }

    private void OnPromptKey(bool allow)
    {
        if (_state == NotchState.Expanded && _permShowing) _frame.Permission.AnswerByKey(allow);
    }

    /// <summary>Hands the keyboard hook the prompt shortcuts, live only while a prompt shows with its buttons awake.</summary>
    private void UpdatePromptKeys()
    {
        if (_keys == null) return;
        var s = Vm.Settings.Current;
        _keys.SetPromptKeys(s.ClaudeAllowKeyModifiers, s.ClaudeAllowKey, s.ClaudeDenyKeyModifiers, s.ClaudeDenyKey);
        _keys.PromptKeysActive = s.ClaudePromptKeysEnabled && _state == NotchState.Expanded && _permShowing && _frame.Permission.IsArmed;
    }

    // ---- Dev: --claude-demo prompts -----------------------------------------------------------------------------
    /// <summary>
    /// Three fake prompts in a private queue (a command, an edit with its diff, a dangerous delete): nothing reaches
    /// Claude Code, and the answers are only logged. Each waits 45 s like a real one.
    /// </summary>
    private void ClaudePromptsDemo(string? only = null)
    {
        var demo = new ClaudePermissions(a => DispatcherQueue.TryEnqueue(() => a()));
        _claudeDemoPermissions = demo;
        AttachPermissions(demo);
        demo.Answered += (p, a) => ClaudeCodeLog.Info($"demo prompt {p.ToolName} → {a.Choice}{(a.Rule is { } r ? $" ({r.Text} → {r.DestinationName})" : "")}");
        const string Cwd = @"C:\Projects\Dynamic Island Project";
        var t = DateTime.UtcNow;
        void Ask(string tool, JsonObject input, string session, JsonArray? suggestions = null, string? agent = null)
        {
            // `prompts-command`, `prompts-edit`, `prompts-danger`: just that one (screenshots without clicking).
            if (only != null && only != session switch { "demo-1" => "command", "demo-2" => "edit", _ => "danger" }) return;
            var o = new JsonObject
            {
                ["hook_event_name"] = "PermissionRequest", ["session_id"] = session, ["cwd"] = Cwd,
                ["tool_name"] = tool, ["tool_input"] = input,
            };
            if (suggestions != null) o["permission_suggestions"] = suggestions;
            if (agent != null) { o["agent_id"] = "demo-agent"; o["agent_type"] = agent; }
            var e = ClaudeHookEvent.Parse(o, t = t.AddMilliseconds(5))!;
            _ = demo.Ask(e, null, TimeSpan.FromSeconds(Vm.Settings.Current.ClaudePromptTimeoutSeconds), Vm.Settings.Current.ClaudeRuleDestination, CancellationToken.None);
        }
        Ask("Bash", new JsonObject { ["command"] = "npm run test -- --watch=false", ["description"] = "Run the unit tests once" }, "demo-1",
            (JsonArray)JsonNode.Parse("[{\"type\":\"addRules\",\"rules\":[{\"toolName\":\"Bash\",\"ruleContent\":\"npm run test:*\"}],\"behavior\":\"allow\",\"destination\":\"localSettings\"}]")!);
        Ask("Edit", new JsonObject
        {
            ["file_path"] = Cwd + @"\src\Views\ClaudePage.cs",
            ["old_string"] = "        _stop.Height = ClaudeMotion.TabHeight;\n        _stop.Tooltip = \"Ends Claude's turn\";\n        _stop.Click += () => Stop();",
            ["new_string"] = "        _stop.Height = ClaudeMotion.TabHeight;\n        _stop.Tooltip = \"Ends Claude's turn before its next step\";\n        _stop.Click += () => { if (_session is { } s) _vm.RequestStop(s); };\n        _stop.Visibility = Visibility.Collapsed;",
        }, "demo-2", agent: "general-purpose");
        Ask("Bash", new JsonObject { ["command"] = "rm -rf ../build && git push --force origin main", ["description"] = "Clean the build and push" }, "demo-3");
    }
}
