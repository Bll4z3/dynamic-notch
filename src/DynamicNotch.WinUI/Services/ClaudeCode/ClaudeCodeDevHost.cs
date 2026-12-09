using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// Dev tools that run without the notch window (Program.Main, before the single-instance check):
/// <list type="bullet">
/// <item><c>--claude-hooks-server [--pipe name] [--seconds N]</c>: receives hook events like the notch does and logs each
/// one with the session's state after it (claude-code.log, and the console when redirected). With <c>--pipe</c> it runs
/// beside the real notch; point a test hook at it with <c>DynamicNotch.exe --claude-hook --pipe name</c>.</item>
/// <item><c>--claude-hooks-install|--claude-hooks-uninstall|--claude-hooks-status [--claude-settings path]</c>: the
/// Settings buttons from the command line, on Claude Code's settings or on a scratch copy. The uninstaller runs
/// <c>--claude-hooks-uninstall</c> so no hook is left pointing at a deleted exe.</item>
/// </list>
/// </summary>
public static class ClaudeCodeDevHost
{
    public static void Run(string[] args)
    {
        ClaudeCodeLog.Echo = true;
        if (Has(args, "--claude-hooks-selftest")) { Environment.ExitCode = SelfTest() ? 0 : 1; return; }
        string? settingsPath = ArgAfter(args, "--claude-settings");
        if (Has(args, "--claude-hooks-install") || Has(args, "--claude-hooks-uninstall") || Has(args, "--claude-hooks-status"))
        {
            var installer = new ClaudeHookInstaller(settingsPath);
            string? error = Has(args, "--claude-hooks-install") ? installer.Install()
                          : Has(args, "--claude-hooks-uninstall") ? installer.Uninstall() : null;
            var status = installer.Status();
            ClaudeCodeLog.Info(error ?? $"{installer.SettingsPath}: {status.State} ({status.Detail})");
            Environment.ExitCode = error == null ? 0 : 1;
            return;
        }

        string pipe = ArgAfter(args, "--pipe") ?? ClaudeHookPipe.DefaultName;
        int seconds = int.TryParse(ArgAfter(args, "--seconds"), out int s) ? s : 600;
        // --stop-after N: press the Stop button for a session once it has finished N tool calls (tests the PostToolBatch answer).
        int stopAfter = int.TryParse(ArgAfter(args, "--stop-after"), out int sa) ? sa : 0;
        var toolCounts = new Dictionary<string, int>();
        var sessions = new ClaudeSessions(a => a());
        using var server = new ClaudeHookServer(pipe)
        {
            Handler = (e, _) =>
            {
                var after = sessions.Apply(e);
                if (stopAfter > 0 && e.Name == "PostToolUse" && !e.IsFromAgent)
                {
                    lock (toolCounts)
                    {
                        int n = toolCounts[e.SessionId] = toolCounts.GetValueOrDefault(e.SessionId) + 1;
                        if (n == stopAfter && sessions.RequestStop(e.SessionId)) ClaudeCodeLog.Info($"stop requested after {n} tool calls");
                    }
                }
                var answer = ClaudeCodeService.AnswerFor(sessions, e);
                if (answer is not null) ClaudeCodeLog.Info($"PostToolBatch answered: {answer.ToJsonString()}");
                if (e.Name == "PostToolBatch") ClaudeCodeLog.Info($"PostToolBatch took {(DateTime.UtcNow - e.StartedAt).TotalMilliseconds:F0} ms from hook start");
                ClaudeCodeLog.Info($"{e.Name}{(e.ToolName is { } t ? $" {t}" : "")}{(e.IsFromAgent ? $" (agent {e.AgentType})" : "")} · " +
                                   $"{ClaudeCodeLog.Short(e.SessionId)} {after.ProjectName} → {after.State}" +
                                   $"{(after.RunningAgents > 0 ? $", {after.RunningAgents} agents" : "")}" +
                                   $"{(after.Progress is { } p ? $" · {p.Done}/{p.Total} {p.Fraction:P0}" : "")}");
                // The stage holds file names: console only, never the log.
                if (after.Stage is { } stage) Console.WriteLine($"    stage: {stage}");
                if (after.Context is { } ctx) Console.WriteLine($"    context: {ctx.Tokens} of {ctx.WindowSize}");
                return Task.FromResult(answer);
            },
        };
        if (server.Start() is { } startError) { ClaudeCodeLog.Error(startError); Environment.ExitCode = 1; return; }
        ClaudeCodeLog.Info($"dev server on pipe {pipe} for {seconds} s");
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        sessions.Dispose();
    }

    /// <summary>
    /// <c>--claude-hooks-selftest</c>: plays sample hook payloads through <see cref="ClaudeSessions"/> and checks the
    /// progress, stage and states the notch would show. Prints each check; exit code 1 on any failure.
    /// </summary>
    private static bool SelfTest()
    {
        int failures = 0;
        void Check(string what, bool ok, string got)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(ok ? "" : $" (got {got})")}");
            if (!ok) failures++;
        }
        var sessions = new ClaudeSessions(a => a());
        var t = DateTime.UtcNow;
        ClaudeSessionInfo Send(string json)
        {
            t = t.AddMilliseconds(5);
            var e = ClaudeHookEvent.Parse(JsonNode.Parse(json), t) ?? throw new InvalidOperationException("bad sample: " + json);
            return sessions.Apply(e);
        }
        const string S = "\"session_id\":\"s1\",\"cwd\":\"C:\\\\x\\\\proj\"";
        string Todos(params string[] statuses) =>
            "{\"todos\":[" + string.Join(",", statuses.Select((st, i) => $"{{\"content\":\"Step {i + 1}\",\"activeForm\":\"Doing step {i + 1}\",\"status\":\"{st}\"}}")) + "]}";

        var s = Send($"{{\"hook_event_name\":\"UserPromptSubmit\",{S},\"prompt\":\"hi\"}}");
        Check("prompt → working", s.State == ClaudeSessionState.Working, s.State.ToString());
        Check("no list yet", s.Progress is null, s.Progress?.ToString() ?? "");
        Check("work clock started", s.WorkStartedAt is not null, "null");

        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"TodoWrite\",\"tool_input\":{Todos("completed", "in_progress", "pending", "pending")}}}");
        Check("TodoWrite 1/4", s.Progress is { Done: 1, Total: 4 }, s.Progress?.ToString() ?? "null");
        Check("task label", s.Progress?.TaskLabel == "Doing step 2", s.Progress?.TaskLabel ?? "null");
        Check("TodoWrite isn't a stage", s.Stage is null, s.Stage ?? "");

        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Edit\",\"tool_input\":{{\"file_path\":\"C:\\\\x\\\\NotchWindow.xaml\"}}}}");
        Check("Edit stage", s.Stage == "Editing NotchWindow.xaml", s.Stage ?? "null");
        s = Send($"{{\"hook_event_name\":\"PostToolUse\",{S},\"tool_name\":\"Edit\"}}");
        Check("tool done clears current tool", s.CurrentTool is null, s.CurrentTool ?? "");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Bash\",\"tool_input\":{{\"command\":\"dotnet test\",\"description\":\"run the unit tests.\"}}}}");
        Check("Bash stage from its description", s.Stage == "Run the unit tests", s.Stage ?? "null");
        s = Send($"{{\"hook_event_name\":\"PermissionRequest\",{S},\"tool_name\":\"Bash\"}}");
        Check("permission", s.State == ClaudeSessionState.NeedsPermission && s.CurrentTool == "Bash", $"{s.State} {s.CurrentTool}");
        s = Send($"{{\"hook_event_name\":\"PostToolUse\",{S},\"tool_name\":\"Bash\"}}");
        Check("permission answered → working", s.State == ClaudeSessionState.Working, s.State.ToString());
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"AskUserQuestion\",\"tool_input\":{{}}}}");
        Check("question → needs input", s.State == ClaudeSessionState.NeedsInput, s.State.ToString());
        s = Send($"{{\"hook_event_name\":\"PostToolUse\",{S},\"tool_name\":\"AskUserQuestion\"}}");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"mcp__github__create_pull_request\",\"tool_input\":{{}}}}");
        Check("MCP stage", s.Stage == "Using create pull request", s.Stage ?? "null");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"TodoWrite\",\"tool_input\":{Todos("completed", "completed", "completed", "completed")}}}");
        Check("TodoWrite 4/4", s.Progress is { Done: 4, Total: 4 } && s.Progress.Fraction == 1, s.Progress?.ToString() ?? "null");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Edit\",\"tool_input\":{{\"file_path\":\"a.cs\"}},\"agent_id\":\"ag1\"}}");
        Check("a subagent's tool isn't the stage", s.Stage == "Using create pull request", s.Stage ?? "null");
        s = Send($"{{\"hook_event_name\":\"Stop\",{S}}}");
        Check("stop → finished", s.State == ClaudeSessionState.Finished, s.State.ToString());
        s = Send($"{{\"hook_event_name\":\"UserPromptSubmit\",{S},\"prompt\":\"next\"}}");
        Check("finished list cleared on the next prompt", s.Progress is null, s.Progress?.ToString() ?? "");

        // Task tools, one at a time by id.
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"TaskCreate\",\"tool_input\":{{\"subject\":\"Write tests\",\"activeForm\":\"Writing tests\"}}}}");
        s = Send($"{{\"hook_event_name\":\"PostToolUse\",{S},\"tool_name\":\"TaskCreate\",\"tool_input\":{{\"subject\":\"Write tests\",\"activeForm\":\"Writing tests\"}},\"tool_response\":{{\"task\":{{\"id\":\"1\"}}}}}}");
        s = Send($"{{\"hook_event_name\":\"PostToolUse\",{S},\"tool_name\":\"TaskCreate\",\"tool_input\":{{\"subject\":\"Ship it\"}},\"tool_response\":\"Task #2 created successfully: Ship it\"}}");
        Check("TaskCreate 0/2", s.Progress is { Done: 0, Total: 2 }, s.Progress?.ToString() ?? "null");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"TaskUpdate\",\"tool_input\":{{\"taskId\":\"1\",\"status\":\"in_progress\"}}}}");
        Check("TaskUpdate label", s.Progress?.TaskLabel == "Writing tests", s.Progress?.TaskLabel ?? "null");
        s = Send($"{{\"hook_event_name\":\"TaskCompleted\",{S},\"task_id\":\"1\",\"task_subject\":\"Write tests\"}}");
        Check("TaskCompleted 1/2", s.Progress is { Done: 1, Total: 2 }, s.Progress?.ToString() ?? "null");

        // The desktop app's plan list.
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"mcp__ccd_turn__update_plan\",\"tool_input\":{{\"items\":[{{\"content\":\"A\",\"status\":\"in_progress\"}},{{\"content\":\"B\",\"status\":\"pending\"}},{{\"content\":\"C\",\"status\":\"pending\"}}]}}}}");
        Check("update_plan 0/3", s.Progress is { Done: 0, Total: 3, TaskLabel: "A" }, s.Progress?.ToString() ?? "null");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"mcp__ccd_turn__update_plan\",\"tool_input\":{{\"advance\":true}}}}");
        Check("update_plan advance 1/3", s.Progress is { Done: 1, Total: 3, TaskLabel: "B" }, s.Progress?.ToString() ?? "null");

        // Plan-progress bars.
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"mcp__plan-progress__plan_progress\",\"tool_input\":{{\"id\":\"p\",\"stages\":[{{\"name\":\"One\",\"steps\":[\"Read\",\"Write\"]}},{{\"name\":\"Two\",\"steps\":[\"Test\"]}}]}}}}");
        Check("plan_progress 0/3, first step active", s.Progress is { Done: 0, Total: 3, TaskLabel: "Read" }, s.Progress?.ToString() ?? "null");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"mcp__plan-progress__plan_progress\",\"tool_input\":{{\"id\":\"p\",\"next\":true}}}}");
        Check("plan_progress next 1/3", s.Progress is { Done: 1, Total: 3, TaskLabel: "Write" }, s.Progress?.ToString() ?? "null");

        s = Send($"{{\"hook_event_name\":\"StopFailure\",{S}}}");
        Check("stop failure → failed", s.State == ClaudeSessionState.Failed, s.State.ToString());

        // Phase 3: the page's task items, activity line, subagents, stop and context.
        s = Send($"{{\"hook_event_name\":\"UserPromptSubmit\",{S},\"prompt\":\"again\"}}");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"mcp__ccd_turn__update_plan\",\"tool_input\":{{\"items\":[{{\"content\":\"A\",\"status\":\"completed\"}},{{\"content\":\"B\",\"status\":\"in_progress\"}},{{\"content\":\"B\",\"status\":\"pending\"}}]}}}}");
        var items = s.Progress?.Items ?? Array.Empty<ClaudeTaskItem>();
        Check("items with statuses", items.Select(i => i.Status).SequenceEqual(new[] { ClaudeTaskStatus.Done, ClaudeTaskStatus.Active, ClaudeTaskStatus.Pending }),
            string.Join(",", items.Select(i => i.Status)));
        Check("same-named items get their own keys", items.Select(i => i.Key).Distinct().Count() == 3, string.Join(",", items.Select(i => i.Key)));
        var before = s.Progress;
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Read\",\"tool_input\":{{\"file_path\":\"a.cs\"}}}}");
        Check("unchanged list keeps its snapshot", ReferenceEquals(before, s.Progress), "a new list");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Read\",\"tool_input\":{{\"file_path\":\"b.cs\"}}}}");
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Read\",\"tool_input\":{{\"file_path\":\"c.cs\"}}}}");
        Check("reads fold into one activity line", s.Activity?.Text == "Reading 3 files", s.Activity?.Text ?? "null");
        var since = s.Activity?.Since;
        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Bash\",\"tool_input\":{{\"description\":\"run npm test\"}}}}");
        Check("a new kind of tool starts a new line", s.Activity?.Text == "Run npm test" && s.Activity.Since > since, s.Activity?.Text ?? "null");

        s = Send($"{{\"hook_event_name\":\"PreToolUse\",{S},\"tool_name\":\"Agent\",\"tool_input\":{{\"description\":\"Find the auth code\",\"subagent_type\":\"Explore\"}}}}");
        s = Send($"{{\"hook_event_name\":\"SubagentStart\",{S},\"agent_id\":\"ag7\",\"agent_type\":\"Explore\"}}");
        Check("subagent running with its description", s.Agents is [{ Description: "Find the auth code", Type: "Explore", Running: true }] && s.RunningAgents == 1,
            string.Join(",", s.Agents?.Select(a => $"{a.Type}:{a.Description}:{a.Running}") ?? Array.Empty<string>()));
        s = Send($"{{\"hook_event_name\":\"SubagentStop\",{S},\"agent_id\":\"ag7\",\"agent_type\":\"Explore\"}}");
        Check("finished subagent stays, ticked", s.Agents is [{ Running: false }] && s.RunningAgents == 0, s.RunningAgents.ToString());

        Check("stop request", sessions.RequestStop("s1") && sessions.Get("s1")?.StopRequested == true, "not taken");
        var batch = ClaudeHookEvent.Parse(JsonNode.Parse($"{{\"hook_event_name\":\"PostToolBatch\",{S}}}"), t = t.AddMilliseconds(5))!;
        sessions.Apply(batch);
        var answer = ClaudeCodeService.AnswerFor(sessions, batch);
        Check("PostToolBatch answers continue:false", answer?["continue"]?.GetValue<bool>() == false, answer?.ToJsonString() ?? "null");
        s = sessions.Get("s1")!;
        Check("stopped session shows finished", s.State == ClaudeSessionState.Finished && !s.StopRequested, $"{s.State} {s.StopRequested}");
        Check("the next batch gets no answer", ClaudeCodeService.AnswerFor(sessions, batch) is null, "answered again");
        Check("a finished session can't be stopped", !sessions.RequestStop("s1"), "accepted");
        s = Send($"{{\"hook_event_name\":\"UserPromptSubmit\",{S},\"prompt\":\"more\"}}");
        Check("finished subagents cleared on the next prompt", s.Agents is { Count: 0 }, s.Agents?.Count.ToString() ?? "null");

        const string Tail = "ated\":1}}\n" +
            "{\"type\":\"assistant\",\"message\":{\"usage\":{\"input_tokens\":5,\"cache_read_input_tokens\":1000,\"cache_creation_input_tokens\":200,\"output_tokens\":9}}}\n" +
            "{\"type\":\"assistant\",\"isSidechain\":true,\"message\":{\"usage\":{\"input_tokens\":99999}}}\n" +
            "{\"type\":\"user\",\"message\":{\"content\":\"hi\"}}\n";
        Check("context tokens from the transcript tail", ClaudeContextReader.TokensFromTail(Tail) == 1205, ClaudeContextReader.TokensFromTail(Tail)?.ToString() ?? "null");
        Check("1M window for [1m] models", ClaudeContextReader.WindowFor("claude-opus-5-5[1m]", 10) == 1_000_000, "");
        Check("window grows past 200k when use does", ClaudeContextReader.WindowFor("claude-opus-5-5", 250_000) == 1_000_000, "");

        sessions.Dispose();
        Console.WriteLine(failures == 0 ? "all checks passed" : $"{failures} check(s) failed");
        return failures == 0;
    }

    private static bool Has(string[] args, string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static string? ArgAfter(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
