using System.Text.Json.Nodes;
using DynamicNotch.Mascots;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// Dev: a fake Claude Code session for the mascots, sent as real hook events into a private <see cref="ClaudeSessions"/>
/// (nothing reaches Claude Code). It can put the main ghost in every state, start subagents of every role (each then
/// reports its own tool calls, some long enough to scroll), finish one or all of them, and run the scripted tour and
/// stress runs that <c>--claude-demo mascots | mascots-stress</c> and the <c>--mascot-lab</c> window use.
/// </summary>
public sealed class ClaudeMascotDemo
{
    private readonly ClaudeSessions _sessions;
    private readonly Random _rng = new(7);
    private DateTime _t = DateTime.UtcNow;
    private readonly List<(string Id, string Type)> _running = new();
    private int _nextAgent = 1;
    private CancellationTokenSource? _chatter;

    public ClaudeMascotDemo(ClaudeSessions sessions, string? sessionId = null, string title = "Pixel mascots")
    {
        _sessions = sessions;
        SessionId = sessionId ?? Guid.NewGuid().ToString();
        _title = title;
    }

    public string SessionId { get; }
    private readonly string _title;

    /// <summary>A subagent type and description per role (the automatic mapping turns each into that role).</summary>
    public static readonly (MascotRole Role, string Type, string Description)[] Roles =
    {
        (MascotRole.Researcher, "researcher", "Investigate hook semantics"),
        (MascotRole.Coder, "code-fixer", "Fix the marquee timing"),
        (MascotRole.Explorer, "Explore", "Find the page wiring"),
        (MascotRole.Tester, "qa-tester", "Verify every main state"),
        (MascotRole.Planner, "Plan", "Plan the orbit panel"),
        (MascotRole.Reviewer, "code-reviewer", "Review the diff"),
        (MascotRole.General, "general-purpose", "Tidy the settings tab"),
    };

    private static readonly string[] Files = { "NotchPages.cs", "ClaudeSession.cs", "ClaudeAgentsPanel.cs", "MascotPainter.cs", "ExpandedFrame.cs", "SettingsService.cs" };
    private static readonly string[] Commands =
    {
        "dotnet build", "Run the hooks selftest", "Search hook docs for the Stop event",
        "Check ClaudePage.xaml for layout regressions", "Compare every sprite frame with the spec's own JavaScript",
    };

    private void Send(string name, string? tool = null, string? input = null, JsonObject? extra = null, string? agent = null, string? agentType = null)
    {
        var o = new JsonObject
        {
            ["hook_event_name"] = name,
            ["session_id"] = SessionId,
            ["cwd"] = @"C:\Projects\Dynamic Island Project",
        };
        if (tool != null) o["tool_name"] = tool;
        if (input != null) o["tool_input"] = JsonNode.Parse(input);
        if (agent != null) o["agent_id"] = agent;
        if (agentType != null) o["agent_type"] = agentType;
        if (extra != null) foreach (var (k, v) in extra) o[k] = v?.DeepClone();
        lock (_running) _t = DateTime.UtcNow > _t ? DateTime.UtcNow : _t.AddMilliseconds(1);
        if (ClaudeHookEvent.Parse(o, _t) is { } e) _sessions.Apply(e);
    }

    private static string Q(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    /// <summary>Opens the session (idle, named) and starts a turn.</summary>
    public void Start()
    {
        Send("SessionStart", extra: new() { ["source"] = "startup", ["model"] = "claude-opus-5-5", ["session_title"] = _title });
        Send("UserPromptSubmit");
        Send("PreToolUse", "mcp__ccd_turn__update_plan", "{\"items\":[" +
            "{\"content\":\"Look at the notch pages\",\"status\":\"completed\"},{\"content\":\"Extend the session data\",\"status\":\"completed\"}," +
            "{\"content\":\"Build the Claude page\",\"status\":\"in_progress\"},{\"content\":\"Wire the page and palette\",\"status\":\"pending\"}," +
            "{\"content\":\"Add wheel cycling\",\"status\":\"pending\"}]}");
        Send("PostToolUse", "mcp__ccd_turn__update_plan");
    }

    /// <summary>Puts the main ghost in a state through the events that cause it (Sleeping needs the sleep timeout to pass).</summary>
    public void SetState(MascotState state)
    {
        switch (state)
        {
            case MascotState.Idle:
            case MascotState.Sleeping:
                Send("SessionStart", extra: new() { ["source"] = "resume" });
                break;
            case MascotState.Thinking:
                Send("UserPromptSubmit");
                break;
            case MascotState.Coding:
                Send("PreToolUse", "Edit", $"{{\"file_path\":{Q(@"C:\p\" + Files[_rng.Next(Files.Length)])}}}");
                break;
            case MascotState.Searching:
                Send("PreToolUse", "Grep", "{\"pattern\":\"PageId\"}");
                break;
            case MascotState.NeedsYou:
                Send("PreToolUse", "Bash", "{\"description\":\"Install the APK on the phone\"}");
                Send("PermissionRequest", "Bash");
                break;
            case MascotState.Done:
                Send("Stop");
                break;
            case MascotState.Error:
                Send("PreToolUse", "Bash", "{\"description\":\"Run the tests\"}");
                Send("PostToolUseFailure", "Bash");
                break;
        }
    }

    /// <summary>Starts a subagent of <paramref name="role"/>; it reports a first tool call a moment later.</summary>
    public string AddAgent(MascotRole role)
    {
        var (_, type, desc) = Roles[(int)role];
        string id = $"agent-{_nextAgent++}";
        Send("PreToolUse", "Agent", $"{{\"description\":{Q(desc)},\"subagent_type\":{Q(type)}}}");
        Send("SubagentStart", extra: new() { ["agent_id"] = id, ["agent_type"] = type });
        lock (_running) _running.Add((id, type));
        return id;
    }

    /// <summary>The oldest running subagent finishes.</summary>
    public void FinishOne()
    {
        (string Id, string Type) a;
        lock (_running) { if (_running.Count == 0) return; a = _running[0]; _running.RemoveAt(0); }
        Send("SubagentStop", agent: null, extra: new() { ["agent_id"] = a.Id, ["agent_type"] = a.Type });
    }

    /// <summary>Every running subagent finishes in the same instant (the panel staggers them 260 ms apart).</summary>
    public void FinishAll()
    {
        List<(string Id, string Type)> all;
        lock (_running) { all = _running.ToList(); _running.Clear(); }
        foreach (var a in all) Send("SubagentStop", extra: new() { ["agent_id"] = a.Id, ["agent_type"] = a.Type });
    }

    /// <summary>One subagent tool call (its tag and row show the action).</summary>
    public void AgentAction(string id, string type)
    {
        int k = _rng.Next(3);
        if (k == 0) Send("PreToolUse", "Read", $"{{\"file_path\":{Q(@"C:\p\" + Files[_rng.Next(Files.Length)])}}}", agent: id, agentType: type);
        else if (k == 1) Send("PreToolUse", "Grep", "{\"pattern\":\"Stop\"}", agent: id, agentType: type);
        else Send("PreToolUse", "Bash", $"{{\"description\":{Q(Commands[_rng.Next(Commands.Length)])}}}", agent: id, agentType: type);
    }

    /// <summary>Running subagents keep reporting tool calls every 1–3 s until <see cref="StopChatter"/>.</summary>
    public void StartChatter()
    {
        StopChatter();
        var cts = _chatter = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try { await Task.Delay(1000 + _rng.Next(2000), cts.Token); } catch { return; }
                (string Id, string Type)[] now;
                lock (_running) now = _running.ToArray();
                if (now.Length > 0) { var a = now[_rng.Next(now.Length)]; AgentAction(a.Id, a.Type); }
            }
        });
    }

    public void StopChatter() { _chatter?.Cancel(); _chatter = null; }

    public void End() { StopChatter(); Send("SessionEnd"); }

    /// <summary>
    /// The scripted tour: every main state, a subagent of every role, one finishing, three at once, the last one
    /// (alone mode), a new one (the panel opens again first), then Done → Idle → Sleeping.
    /// </summary>
    public async Task TourAsync(CancellationToken ct = default)
    {
        Start();
        await Task.Delay(2500, ct);
        foreach (var s in new[] { MascotState.Coding, MascotState.Searching, MascotState.Thinking, MascotState.NeedsYou })
        {
            SetState(s);
            await Task.Delay(2500, ct);
            if (s == MascotState.NeedsYou) Send("PostToolUse", "Bash");
        }
        SetState(MascotState.Error);
        await Task.Delay(2500, ct);
        StartChatter();
        foreach (var (role, _, _) in Roles)
        {
            string id = AddAgent(role);
            await Task.Delay(400, ct);
            AgentAction(id, Roles[(int)role].Type);
            await Task.Delay(1100, ct);
        }
        await Task.Delay(5000, ct);
        FinishOne();
        await Task.Delay(2500, ct);
        // Three at once.
        List<(string Id, string Type)> three;
        lock (_running) { three = _running.Take(3).ToList(); _running.RemoveRange(0, Math.Min(3, _running.Count)); }
        foreach (var a in three) Send("SubagentStop", extra: new() { ["agent_id"] = a.Id, ["agent_type"] = a.Type });
        await Task.Delay(3500, ct);
        FinishAll();
        await Task.Delay(3500, ct);
        string again = AddAgent(MascotRole.Coder);
        await Task.Delay(400, ct);
        AgentAction(again, "code-fixer");
        await Task.Delay(5000, ct);
        FinishAll();
        StopChatter();
        await Task.Delay(2500, ct);
        SetState(MascotState.Done);
        await Task.Delay(12000, ct); // Done (3 s) → Idle → Sleeping (the demo's short sleep timeout)
    }

    /// <summary>
    /// Rapid events: tool spam faster than the 600 ms state dwell, an agent starting while another leaves, finish-all
    /// with a new agent right after, the mode flipping back mid-transition, tag text changing every 100 ms, permission
    /// flips, and a new prompt interrupting Done.
    /// </summary>
    public async Task StressAsync(CancellationToken ct = default)
    {
        Start();
        await Task.Delay(1200, ct);
        string[] tools = { "Read", "Edit", "Grep", "Write", "Glob" };
        for (int i = 0; i < 30; i++)
        {
            string tool = tools[i % tools.Length];
            Send("PreToolUse", tool, $"{{\"file_path\":{Q(@"C:\p\" + Files[i % Files.Length])}}}");
            await Task.Delay(50 + _rng.Next(50), ct);
            Send("PostToolUse", tool);
        }
        string a = AddAgent(MascotRole.Explorer), b = AddAgent(MascotRole.Tester);
        await Task.Delay(1500, ct);
        FinishOne();
        await Task.Delay(300, ct);
        string c = AddAgent(MascotRole.Reviewer); // spawns while the first is still spiralling in
        await Task.Delay(1500, ct);
        for (int i = 0; i < 20; i++) { AgentAction(c, "code-reviewer"); await Task.Delay(100, ct); }
        FinishAll();
        await Task.Delay(500, ct); // inside the 0.9 s before alone mode
        AddAgent(MascotRole.Planner);
        await Task.Delay(1800, ct);
        FinishAll();
        await Task.Delay(1300, ct); // alone mode has just started (0.9 s + a little)
        AddAgent(MascotRole.General); // flips back mid-transition
        await Task.Delay(2500, ct);
        for (int i = 0; i < 4; i++)
        {
            SetState(MascotState.NeedsYou);
            await Task.Delay(180, ct);
            Send("PostToolUse", "Bash");
            await Task.Delay(150, ct);
        }
        FinishAll();
        await Task.Delay(400, ct);
        SetState(MascotState.Done);
        await Task.Delay(450, ct);
        Send("UserPromptSubmit");
        SetState(MascotState.Coding);
        await Task.Delay(1500, ct);
        SetState(MascotState.Done);
        await Task.Delay(6000, ct);
        _ = (a, b);
    }
}
