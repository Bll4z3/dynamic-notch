using System.IO;

namespace DynamicNotch.ClaudeCode;

/// <summary>What a Claude Code session is doing, as far as its hooks have told us.</summary>
public enum ClaudeSessionState
{
    /// <summary>Open, waiting for a prompt (just started, or idle for a while after a turn).</summary>
    Idle,
    /// <summary>Working on a prompt.</summary>
    Working,
    /// <summary>A permission dialog is waiting for the person.</summary>
    NeedsPermission,
    /// <summary>Waiting for the person's answer (a question, an MCP elicitation, an agent asking).</summary>
    NeedsInput,
    /// <summary>Compacting the conversation.</summary>
    Compacting,
    /// <summary>Finished its turn.</summary>
    Finished,
    /// <summary>The turn ended on an API error.</summary>
    Failed,
    /// <summary>The session closed.</summary>
    Ended,
}

/// <summary>A snapshot of one session for the UI (immutable; the tracker hands out fresh ones on every change).</summary>
public sealed record ClaudeSessionInfo(
    string Id,
    string? Cwd,
    string ProjectName,
    string? Title,
    ClaudeSessionState State,
    string? Model,
    string? PermissionMode,
    string? CurrentTool,
    int RunningAgents,
    DateTime StartedAt,
    DateTime LastEventAt,
    ClaudeProgress? Progress = null,
    string? Stage = null,
    DateTime? WorkStartedAt = null,
    DateTime StateChangedAt = default);

/// <summary>
/// Keeps one entry per Claude Code session from its hook events. A session the notch first hears of mid-way (the notch
/// started after Claude Code) is picked up from whatever event comes first. Closed sessions stay a few seconds so the UI
/// can show them ending, and a session silent for <see cref="StaleAfter"/> is dropped (Claude Code killed without a
/// SessionEnd). Thread-safe: events arrive on pool threads; <see cref="Changed"/> is raised through the post callback
/// given to the constructor (the UI thread in the app).
/// </summary>
public sealed class ClaudeSessions : IDisposable
{
    private static readonly TimeSpan EndedLinger = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StaleAfter = TimeSpan.FromHours(6);

    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new();
    private readonly Action<Action> _post;
    private readonly Timer _prune;

    public ClaudeSessions(Action<Action> post)
    {
        _post = post;
        _prune = new Timer(_ => Prune(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    /// <summary>Raised (through the post callback) after any session changed, appeared or went away.</summary>
    public event Action? Changed;

    /// <summary>Every known session, most recently active first.</summary>
    public IReadOnlyList<ClaudeSessionInfo> All
    {
        get { lock (_gate) return _sessions.Values.OrderByDescending(s => s.LastEventAt).Select(s => s.Snapshot()).ToList(); }
    }

    /// <summary>Sessions that are still open.</summary>
    public int OpenCount { get { lock (_gate) return _sessions.Values.Count(s => s.State != ClaudeSessionState.Ended); } }

    public ClaudeSessionInfo? Get(string id) { lock (_gate) return _sessions.TryGetValue(id, out var s) ? s.Snapshot() : null; }

    /// <summary>Applies one hook event. Returns the session's snapshot after it.</summary>
    public ClaudeSessionInfo Apply(ClaudeHookEvent e)
    {
        ClaudeSessionInfo after;
        bool changed;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(e.SessionId, out var s))
            {
                s = new Session(e.SessionId, e.StartedAt);
                _sessions[e.SessionId] = s;
            }
            var before = s.Snapshot();
            var stateBefore = s.State;
            if (e.Cwd is { } cwd) s.Cwd = cwd;
            if (e.PermissionMode is { } mode) s.PermissionMode = mode;
            if (e.Str("session_title") is { Length: > 0 } title) s.Title = title;
            if (e.StartedAt > s.LastEventAt) s.LastEventAt = e.StartedAt;
            Transition(s, e);
            s.Tasks.Apply(e);
            if (s.State != stateBefore)
            {
                s.StateChangedAt = DateTime.UtcNow;
                if (s.State == ClaudeSessionState.Working) s.WorkStartedAt ??= e.StartedAt; // picked up mid-turn
            }
            after = s.Snapshot();
            changed = after != before;
        }
        if (changed) _post(() => Changed?.Invoke());
        return after;
    }

    private static void Transition(Session s, ClaudeHookEvent e)
    {
        // Events reach us through separate relay processes and can overtake each other: a state change older than the
        // last one applied is stale (a PostToolUse arriving after the Stop that followed it).
        bool fresh = e.StartedAt >= s.StateAt;
        void Set(ClaudeSessionState state)
        {
            if (!fresh) return;
            s.State = state;
            s.StateAt = e.StartedAt;
        }
        bool main = !e.IsFromAgent;
        switch (e.Name)
        {
            case "SessionStart":
                if (e.Str("model") is { Length: > 0 } model) s.Model = model;
                if (e.Str("source") is "startup" or "clear") s.Agents.Clear();
                if (e.Str("source") == "compact") Set(s.BeforeCompact ?? ClaudeSessionState.Working);
                else Set(ClaudeSessionState.Idle);
                break;
            case "UserPromptSubmit":
                if (main)
                {
                    s.CurrentTool = null;
                    s.Stage = null;
                    if (fresh) s.WorkStartedAt = e.StartedAt;
                    Set(ClaudeSessionState.Working);
                }
                break;
            case "PreToolUse":
                if (main && s.State != ClaudeSessionState.Compacting)
                {
                    s.CurrentTool = e.ToolName;
                    if (ClaudeStageText.For(e.ToolName, e.Obj("tool_input")) is { } stage) s.Stage = stage;
                    // A question or a plan to approve waits on the person, like a permission prompt.
                    Set(e.ToolName is "AskUserQuestion" or "ExitPlanMode" ? ClaudeSessionState.NeedsInput : ClaudeSessionState.Working);
                }
                break;
            case "PostToolUse":
            case "PostToolUseFailure":
                if (main) { s.CurrentTool = null; if (s.State is not ClaudeSessionState.Compacting) Set(ClaudeSessionState.Working); }
                else if (s.State == ClaudeSessionState.NeedsPermission) Set(ClaudeSessionState.Working);
                break;
            case "PermissionRequest":
                if (main && e.ToolName is { } asked) s.CurrentTool = asked;
                Set(ClaudeSessionState.NeedsPermission);
                break;
            case "PermissionDenied":
                if (s.State == ClaudeSessionState.NeedsPermission) Set(ClaudeSessionState.Working);
                break;
            case "Notification":
                switch (e.Str("notification_type"))
                {
                    case "permission_prompt": Set(ClaudeSessionState.NeedsPermission); break;
                    case "elicitation_dialog" or "elicitation_url_dialog" or "agent_needs_input": Set(ClaudeSessionState.NeedsInput); break;
                    case "idle_prompt": if (s.State is ClaudeSessionState.Working) Set(ClaudeSessionState.Idle); break;
                }
                break;
            case "Stop":
                if (main) { s.CurrentTool = null; s.Stage = null; Set(ClaudeSessionState.Finished); }
                break;
            case "StopFailure":
                if (main) { s.CurrentTool = null; s.Stage = null; Set(ClaudeSessionState.Failed); }
                break;
            case "PreCompact":
                if (s.State != ClaudeSessionState.Compacting) s.BeforeCompact = s.State;
                Set(ClaudeSessionState.Compacting);
                break;
            case "PostCompact":
                if (s.State == ClaudeSessionState.Compacting) Set(s.BeforeCompact ?? ClaudeSessionState.Idle);
                s.BeforeCompact = null;
                break;
            case "SubagentStart":
                if (e.AgentId is { } started) s.Agents.Add(started);
                break;
            case "SubagentStop":
                if (e.AgentId is { } stopped) s.Agents.Remove(stopped);
                break;
            case "SessionEnd":
                s.Agents.Clear();
                s.CurrentTool = null;
                s.State = ClaudeSessionState.Ended; // whatever raced it, the session is over
                s.StateAt = DateTime.MaxValue;
                s.EndedAt = DateTime.UtcNow;
                break;
        }
    }

    private void Prune()
    {
        bool changed = false;
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            foreach (var s in _sessions.Values.ToList())
            {
                bool gone = s.EndedAt is { } ended ? now - ended > EndedLinger : now - s.LastEventAt > StaleAfter;
                if (!gone) continue;
                _sessions.Remove(s.Id);
                changed = true;
            }
        }
        if (changed) _post(() => Changed?.Invoke());
    }

    public void Dispose() => _prune.Dispose();

    private sealed class Session(string id, DateTime startedAt)
    {
        public string Id { get; } = id;
        public DateTime StartedAt { get; } = startedAt;
        public string? Cwd, Title, Model, PermissionMode, CurrentTool, Stage;
        public DateTime? WorkStartedAt;
        public DateTime StateChangedAt = DateTime.UtcNow;
        public readonly ClaudeTaskTracker Tasks = new();
        public ClaudeSessionState State = ClaudeSessionState.Idle;
        public ClaudeSessionState? BeforeCompact;
        public DateTime StateAt = DateTime.MinValue, LastEventAt = startedAt;
        public DateTime? EndedAt;
        public readonly HashSet<string> Agents = new();

        public ClaudeSessionInfo Snapshot() => new(Id, Cwd, ProjectOf(Cwd), Title, State, Model, PermissionMode, CurrentTool,
            Agents.Count, StartedAt, LastEventAt, Tasks.Current, Stage, WorkStartedAt, StateChangedAt);
    }

    /// <summary>The project's folder name ("Dynamic Island Project"), or "Claude Code" when there's no folder.</summary>
    public static string ProjectOf(string? cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return "Claude Code";
        string trimmed = cwd.TrimEnd('\\', '/');
        string name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }
}
