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
    DateTime StateChangedAt = default,
    string? TranscriptPath = null,
    IReadOnlyList<ClaudeAgentInfo>? Agents = null,
    ClaudeActivity? Activity = null,
    ClaudeContextInfo? Context = null,
    bool StopRequested = false,
    DateTime? ToolFailedAt = null)
{
    public bool IsOpen => State != ClaudeSessionState.Ended;

    /// <summary>The chat's name (as renamed in Claude Code or the desktop app), else the project folder's name.</summary>
    public string DisplayName => string.IsNullOrWhiteSpace(Title) ? ProjectName : Title!;
}

/// <summary>A subagent the session started this turn: running until <see cref="FinishedAt"/> is set.</summary>
/// <remarks><see cref="Action"/> is what the agent is doing now ("Reading NotchPages.cs", from its own tool calls; null
/// before its first one).</remarks>
public sealed record ClaudeAgentInfo(string Id, string? Type, string? Description, DateTime StartedAt, DateTime? FinishedAt = null,
    string? Action = null, DateTime? ActionAt = null)
{
    public bool Running => FinishedAt is null;
}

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
            if (e.TranscriptPath is { Length: > 0 } transcript && !e.IsFromAgent) s.TranscriptPath = transcript;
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
        if (ReadsContext(e)) RefreshContext(e.SessionId);
        return after;
    }

    /// <summary>
    /// Asks the session to stop at its next round of tool calls (the PostToolBatch hook answers <c>continue: false</c>).
    /// False when the session isn't there or isn't working.
    /// </summary>
    public bool RequestStop(string id)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var s) || s.State is not (ClaudeSessionState.Working or ClaudeSessionState.Compacting)) return false;
            s.StopRequested = true;
        }
        _post(() => Changed?.Invoke());
        return true;
    }

    /// <summary>
    /// Takes a pending stop request for the session (true once per request). The caller answers the hook with
    /// <c>continue: false</c>, after which Claude Code ends the turn without a Stop event, so the session is marked
    /// finished here; if Claude carries on anyway, its next tool call makes it Working again.
    /// </summary>
    public bool TakeStop(string id, DateTime at)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var s) || !s.StopRequested) return false;
            s.EndTurn();
            if (at >= s.StateAt && s.State != ClaudeSessionState.Ended)
            {
                s.State = ClaudeSessionState.Finished;
                s.StateAt = at;
                s.StateChangedAt = DateTime.UtcNow;
            }
        }
        _post(() => Changed?.Invoke());
        return true;
    }

    /// <summary>
    /// The notch answered a permission prompt (Allow or Deny): the session works on, so it leaves "needs permission"
    /// at once instead of waiting for its next event.
    /// </summary>
    public void PermissionAnswered(string id)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var s) || s.State is not (ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput)) return;
            s.State = ClaudeSessionState.Working;
            s.StateAt = DateTime.UtcNow > s.StateAt ? DateTime.UtcNow : s.StateAt;
            s.StateChangedAt = DateTime.UtcNow;
        }
        _post(() => Changed?.Invoke());
    }

    /// <summary>Sets a session's context use directly (the demo, which has no transcript).</summary>
    public void SetContext(string id, ClaudeContextInfo? context)
    {
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var s)) return;
            s.Context = context;
        }
        _post(() => Changed?.Invoke());
    }

    // Context use changes with every reply: re-read it after tool results, at the end of a turn and after compaction,
    // at most every couple of seconds per session, off the hook thread.
    private static readonly TimeSpan ContextEvery = TimeSpan.FromSeconds(2);

    private static bool ReadsContext(ClaudeHookEvent e) => !e.IsFromAgent && e.Name is "PostToolUse" or "PostToolUseFailure"
        or "Stop" or "PostCompact" or "UserPromptSubmit" or "SessionStart";

    private void RefreshContext(string id)
    {
        string? path;
        string? model;
        lock (_gate)
        {
            if (!_sessions.TryGetValue(id, out var s) || s.TranscriptPath is null || s.ContextReading) return;
            if (DateTime.UtcNow - s.ContextReadAt < ContextEvery) { s.ContextAgain = true; return; }
            s.ContextReading = true;
            s.ContextReadAt = DateTime.UtcNow;
            path = s.TranscriptPath;
            model = s.Model;
        }
        _ = Task.Run(async () =>
        {
            var tail = ClaudeContextReader.ReadTail(path);
            long? tokens = tail?.Tokens;
            string? title = tail?.Title;
            bool scanned;
            lock (_gate) scanned = _sessions.TryGetValue(id, out var s0) && s0.TitleScanned;
            // The tail usually holds the chat's name (Claude Code repeats it as the chat goes on); the first time it
            // doesn't, look through the whole file once.
            if (title is null && !scanned && tail is not null) title = ClaudeContextReader.ReadTitle(path);
            bool again, changed = false;
            lock (_gate)
            {
                if (!_sessions.TryGetValue(id, out var s)) return;
                s.ContextReading = false;
                if (tail is { } read) { s.TranscriptLength = read.Length; s.TitleScanned = true; }
                again = s.ContextAgain;
                s.ContextAgain = false;
                if (tokens is { } t && s.Context?.Tokens != t)
                {
                    s.Context = new ClaudeContextInfo(t, ClaudeContextReader.WindowFor(model, t), DateTime.UtcNow);
                    changed = true;
                }
                if (title is not null && title != s.ChatTitle)
                {
                    s.ChatTitle = title;
                    changed = true;
                }
            }
            if (changed) _post(() => Changed?.Invoke());
            if (again)
            {
                await Task.Delay(ContextEvery);
                RefreshContext(id);
            }
        });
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
                if (e.Str("source") is "startup" or "clear") s.ClearAgents(all: true);
                if (e.Str("source") == "compact") Set(s.BeforeCompact ?? ClaudeSessionState.Working);
                else Set(ClaudeSessionState.Idle);
                break;
            case "UserPromptSubmit":
                if (main)
                {
                    s.CurrentTool = null;
                    s.Stage = null;
                    s.Activity = null;
                    s.StopRequested = false;
                    s.ClearAgents(all: false);
                    if (fresh) s.WorkStartedAt = e.StartedAt;
                    Set(ClaudeSessionState.Working);
                }
                break;
            case "PreToolUse":
                // A subagent's own tool call: its live action (the main session's stage stays as it is).
                if (!main && e.AgentId is { } actor && ClaudeStageText.For(e.ToolName, e.Obj("tool_input")) is { } action)
                    s.SetAgentAction(actor, action, e.StartedAt);
                if (main && e.ToolName is "Task" or "Agent")
                    s.AgentCalls.Enqueue((e.Obj("tool_input")?["subagent_type"]?.ToString(), e.Obj("tool_input")?["description"]?.ToString()));
                if (main && s.State != ClaudeSessionState.Compacting)
                {
                    s.CurrentTool = e.ToolName;
                    if (ClaudeStageText.For(e.ToolName, e.Obj("tool_input")) is { } stage) s.Stage = stage;
                    s.Activity = ClaudeStageText.NextActivity(s.Activity, e.ToolName, e.Obj("tool_input"), e.StartedAt);
                    // A question or a plan to approve waits on the person, like a permission prompt.
                    Set(e.ToolName is "AskUserQuestion" or "ExitPlanMode" ? ClaudeSessionState.NeedsInput : ClaudeSessionState.Working);
                }
                break;
            case "PostToolUse":
            case "PostToolUseFailure":
                if (main && e.Name == "PostToolUseFailure" && fresh) s.ToolFailedAt = e.StartedAt;
                if (main) { s.CurrentTool = null; if (s.State is not ClaudeSessionState.Compacting) Set(ClaudeSessionState.Working); }
                else if (s.State == ClaudeSessionState.NeedsPermission) Set(ClaudeSessionState.Working);
                break;
            case "PermissionRequest":
                if (main && e.ToolName is { } asked) s.CurrentTool = asked;
                // A question or a plan to approve also comes as a permission request: it waits for an answer, not an Allow.
                Set(e.ToolName is "AskUserQuestion" or "ExitPlanMode" ? ClaudeSessionState.NeedsInput : ClaudeSessionState.NeedsPermission);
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
                if (main) { s.EndTurn(); Set(ClaudeSessionState.Finished); }
                break;
            case "StopFailure":
                if (main) { s.EndTurn(); Set(ClaudeSessionState.Failed); }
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
                if (e.AgentId is { } started) s.StartAgent(started, e.AgentType, e.StartedAt);
                break;
            case "SubagentStop":
                if (e.AgentId is { } stopped) s.FinishAgent(stopped, e.StartedAt);
                break;
            case "SessionEnd":
                s.ClearAgents(all: true);
                s.EndTurn();
                s.State = ClaudeSessionState.Ended; // whatever raced it, the session is over
                s.StateAt = DateTime.MaxValue;
                s.EndedAt = DateTime.UtcNow;
                break;
        }
    }

    private void Prune()
    {
        bool changed = false;
        var grown = new List<(string Id, string Path, long Length)>();
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            foreach (var s in _sessions.Values.ToList())
            {
                bool gone = s.EndedAt is { } ended ? now - ended > EndedLinger : now - s.LastEventAt > StaleAfter;
                if (gone) { _sessions.Remove(s.Id); changed = true; continue; }
                if (s.TranscriptPath is { } path && s.State != ClaudeSessionState.Ended) grown.Add((s.Id, path, s.TranscriptLength));
            }
        }
        if (changed) _post(() => Changed?.Invoke());
        // A rename while the session is idle fires no hook, but it adds a line to the transcript: re-read any that grew.
        foreach (var (id, path, length) in grown)
        {
            long now;
            try { now = new FileInfo(path).Length; }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            if (now != length) RefreshContext(id);
        }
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
        public string? TranscriptPath;
        public ClaudeActivity? Activity;
        public ClaudeContextInfo? Context;
        public bool StopRequested;
        public DateTime? ToolFailedAt;
        public bool ContextReading, ContextAgain;
        public DateTime ContextReadAt = DateTime.MinValue;
        /// <summary>The chat's name from its transcript (renames included); <see cref="TitleScanned"/> once the whole file was looked through.</summary>
        public string? ChatTitle;
        public bool TitleScanned;
        public long TranscriptLength = -1;

        // Subagents in the order they started; the list handed out is rebuilt only when it changes, so snapshots of an
        // unchanged session stay equal.
        private readonly List<ClaudeAgentInfo> _agents = new();
        private IReadOnlyList<ClaudeAgentInfo> _agentsOut = Array.Empty<ClaudeAgentInfo>();
        /// <summary>Task/Agent tool calls waiting for their SubagentStart: (subagent type, description).</summary>
        public readonly Queue<(string? Type, string? Description)> AgentCalls = new();

        public void StartAgent(string id, string? type, DateTime at)
        {
            if (_agents.Any(a => a.Id == id)) return;
            string? description = null;
            if (AgentCalls.Count > 0)
            {
                // The oldest call of the same type, else the oldest call.
                var calls = AgentCalls.ToList();
                int i = calls.FindIndex(c => c.Type is not null && c.Type == type);
                if (i < 0) i = 0;
                description = calls[i].Description;
                calls.RemoveAt(i);
                AgentCalls.Clear();
                foreach (var c in calls) AgentCalls.Enqueue(c);
            }
            _agents.Add(new ClaudeAgentInfo(id, type, description, at));
            _agentsOut = _agents.ToList();
        }

        public void SetAgentAction(string id, string action, DateTime at)
        {
            int i = _agents.FindIndex(a => a.Id == id);
            if (i < 0 || !_agents[i].Running || _agents[i].Action == action) return;
            if (_agents[i].ActionAt is { } last && at < last) return; // an older call overtaken by a newer one
            _agents[i] = _agents[i] with { Action = action, ActionAt = at };
            _agentsOut = _agents.ToList();
        }

        public void FinishAgent(string id, DateTime at)
        {
            int i = _agents.FindIndex(a => a.Id == id);
            if (i < 0 || !_agents[i].Running) return;
            _agents[i] = _agents[i] with { FinishedAt = at };
            _agentsOut = _agents.ToList();
        }

        /// <summary>Drops finished agents (a new prompt), or every agent (session start, clear, end).</summary>
        public void ClearAgents(bool all)
        {
            int removed = _agents.RemoveAll(a => all || !a.Running);
            if (all) AgentCalls.Clear();
            if (removed > 0) _agentsOut = _agents.ToList();
        }

        public void EndTurn()
        {
            CurrentTool = null;
            Stage = null;
            Activity = null;
            StopRequested = false;
            AgentCalls.Clear();
        }

        public ClaudeSessionInfo Snapshot() => new(Id, Cwd, ProjectOf(Cwd), ChatTitle ?? Title, State, Model, PermissionMode, CurrentTool,
            _agents.Count(a => a.Running), StartedAt, LastEventAt, Tasks.Current, Stage, WorkStartedAt, StateChangedAt,
            TranscriptPath, _agentsOut, Activity, Context, StopRequested, ToolFailedAt);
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
