using System.Text.Json.Nodes;
using DynamicNotch.Animation;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Design;
using DynamicNotch.Interop;
using DynamicNotch.Services;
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
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _permHold;

    private ClaudePermissions? PermSource => _claudeDemoPermissions ?? _claude?.Permissions;

    private void BuildPermissions()
    {
        _permOv = new CompSpring(_shape.Props, "PermOv", Motion.HeaderPopupOpen, 0);
        var card = _frame.Permission;
        card.Answered += (id, answer) => PermSource?.Answer(id, answer);
        card.NotchSizeChanged += () => { if (_state == NotchState.Expanded && _permShowing) ApplyTargets(); };
        card.ArmedChanged += UpdateKeyCapture;
        // A question's answer box: clicking it takes keyboard focus; Esc, Submit or the question leaving gives it back.
        card.FocusRequested += () => { TakeFocus(); Ui.Post(UpdateKeyCapture); };
        card.ReleaseFocusRequested += () => { if (_hasFocus) ReleaseFocus(restore: true); };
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
            // Just answered: the card stays a moment longer so its confirm is seen (the answer has already gone).
            bool holding = list.Count == 0 && _permShowing && _frame.Permission.ConfirmHolding;
            if (holding)
            {
                _permHold ??= OneShot(DispatcherQueue, ClaudeMotion.ConfirmHoldMs, OnPermissionsChanged);
                _permHold.Stop();
                _permHold.Interval = TimeSpan.FromMilliseconds(Math.Max(16, (_frame.Permission.ConfirmUntil - DateTime.UtcNow).TotalMilliseconds + 10));
                _permHold.Start();
            }
            bool want = list.Count > 0 || holding;
            if (want != _permShowing)
            {
                _permShowing = want;
                _permOv.SetTarget(want ? 1 : 0, want ? ClaudeMotion.CardIn : Motion.HeaderPopupClose);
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
                    if (_hasFocus) ReleaseFocus(restore: true); // a question's answer box had it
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
        if (visible && !_permWasVisible) { _frame.Permission.Rearm(); _frame.Permission.PlayEntrance(); }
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

    // ---- Dev: --claude-demo prompts / questions -----------------------------------------------------------------
    /// <summary>
    /// Fake prompts in a private queue: nothing reaches Claude Code, and the answers are only logged. "prompts": a command,
    /// an edit with its diff, a dangerous delete and a question; "questions": a single-choice question, a two-question set
    /// with a multi-select, and one whose options carry previews. A suffix shows just one (`prompts-edit`, `questions-multi`).
    /// </summary>
    private void ClaudePromptsDemo(string? only = null, bool questions = false)
    {
        // "prompts-auto": the command, edit and danger prompts, answered by themselves (Allow, Deny, Allow) through the
        // shortcut path, to watch the confirm ripple / tint without clicking.
        bool auto = only == "auto";
        if (auto)
        {
            only = null;
            int step = 0;
            var answerTimer = DispatcherQueue.CreateTimer();
            answerTimer.Interval = TimeSpan.FromSeconds(3.2);
            answerTimer.Tick += (_, _) =>
            {
                if (_claudeDemoPermissions?.Pending.Count is not > 0 || step >= 3) { answerTimer.Stop(); return; }
                _frame.Permission.AnswerByKey(allow: step++ != 1);
            };
            answerTimer.Start();
        }
        var demo = new ClaudePermissions(a => DispatcherQueue.TryEnqueue(() => a()));
        _claudeDemoPermissions = demo;
        AttachPermissions(demo);
        demo.Answered += (p, a) =>
        {
            string answers = a.Answers is { } map ? " " + string.Join("; ", map.Select(kv => $"{kv.Key} = {kv.Value}")) : "";
            ClaudeCodeLog.Info($"demo prompt {p.ToolName} → {a.Choice}{(a.Rule is { } r ? $" ({r.Text} → {r.DestinationName})" : "")}{answers}");
        };
        const string Cwd = @"C:\Projects\Dynamic Island Project";
        var t = DateTime.UtcNow;
        void Ask(string tool, JsonObject input, string session, JsonArray? suggestions = null, string? agent = null)
        {
            // A suffix (`prompts-edit`, `questions-multi`) shows just that one, for screenshots without clicking.
            string name = session switch { "demo-1" => "command", "demo-2" => "edit", "demo-3" => "danger", "demo-4" => "single", "demo-5" => "multi", _ => "preview" };
            bool isQuestion = tool == "AskUserQuestion";
            if (only != null ? only != name : questions ? !isQuestion : isQuestion && name != "single") return;
            var o = new JsonObject
            {
                ["hook_event_name"] = "PermissionRequest", ["session_id"] = session, ["cwd"] = Cwd,
                ["tool_name"] = tool, ["tool_input"] = input,
            };
            if (suggestions != null) o["permission_suggestions"] = suggestions;
            if (agent != null) { o["agent_id"] = "demo-agent"; o["agent_type"] = agent; }
            var e = ClaudeHookEvent.Parse(o, t = t.AddMilliseconds(5))!;
            _ = demo.Ask(e, null, TimeSpan.FromSeconds(isQuestion ? ClaudeCodeService.QuestionSeconds : Vm.Settings.Current.ClaudePromptTimeoutSeconds),Vm.Settings.Current.ClaudeRuleDestination, CancellationToken.None);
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

        static JsonObject Q(string text, string header, bool multi, params (string Label, string Description, string? Preview)[] options)
        {
            var list = new JsonArray();
            foreach (var o in options)
            {
                var j = new JsonObject { ["label"] = o.Label, ["description"] = o.Description };
                if (o.Preview != null) j["preview"] = o.Preview;
                list.Add(j);
            }
            return new JsonObject { ["question"] = text, ["header"] = header, ["multiSelect"] = multi, ["options"] = list };
        }
        Ask("AskUserQuestion", new JsonObject
        {
            ["questions"] = new JsonArray(Q("Which database should the shelf use for its history?", "Storage", false,
                ("SQLite", "One file in the data folder, like the chat store", null),
                ("JSON file", "Simplest; fine for a few hundred items", null),
                ("LiteDB", "Document store, one extra package", null))),
        }, "demo-4");
        Ask("AskUserQuestion", new JsonObject
        {
            ["questions"] = new JsonArray(
                Q("Which pages should get the new swipe gesture?", "Pages", true,
                    ("Music", "Swipe to skip tracks", null), ("Shelf", "Swipe to delete items", null),
                    ("Phone", "Swipe to reply", null), ("Claude", "Swipe between sessions", null)),
                Q("How fast should the swipe animation be?", "Speed", false,
                    ("Snappy", "Short spring, little overshoot", null), ("Relaxed", "Longer, softer spring", null))),
        }, "demo-5");
        Ask("AskUserQuestion", new JsonObject
        {
            ["questions"] = new JsonArray(Q("Which layout for the settings header?", "Layout", false,
                ("Compact", "Title and search on one row", "┌──────────────────────────────┐\n│ Settings        [ search… ]  │\n└──────────────────────────────┘"),
                ("Stacked", "Title above a full-width search", "┌──────────────────────────────┐\n│ Settings                     │\n│ [ search…                  ] │\n└──────────────────────────────┘"))),
        }, "demo-6");
    }
}
