using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

public enum ClaudePermissionChoice
{
    /// <summary>No decision: Claude Code shows its own dialog (the countdown ran out, or the prompt went away).</summary>
    None,
    Allow,
    Deny,
    /// <summary>Allow, and add <see cref="ClaudePermissionAnswer.Rule"/> to Claude Code's settings (Claude Code writes it).</summary>
    AlwaysAllow,
}

/// <param name="Answers">For AskUserQuestion: each question's text → the answer (a label, labels joined with ", ", or own text).</param>
public sealed record ClaudePermissionAnswer(ClaudePermissionChoice Choice, ClaudePermissionRule? Rule = null,
    IReadOnlyDictionary<string, string>? Answers = null)
{
    public static readonly ClaudePermissionAnswer None = new(ClaudePermissionChoice.None);
}

/// <summary>
/// One permission request waiting in the notch. Immutable apart from its completion; the queue hands the same object to
/// the UI for as long as it waits.
/// </summary>
public sealed class PendingPermission
{
    internal PendingPermission(long id, ClaudeHookEvent e, ClaudeSessionInfo? session, ClaudePermissionRisk risk,
        ClaudePermissionRule? rule, DateTime arrivedAt, DateTime deadline)
    {
        Id = id;
        SessionId = e.SessionId;
        Cwd = e.Cwd ?? session?.Cwd;
        ProjectName = ClaudeSessions.ProjectOf(Cwd);
        SessionTitle = session?.Title;
        AgentType = e.IsFromAgent ? e.AgentType ?? "agent" : null;
        ToolName = e.ToolName ?? "Tool";
        Input = e.Obj("tool_input")?.DeepClone() as JsonObject ?? new JsonObject();
        McpServer = e.Str("mcp_server");
        Risk = risk;
        Rule = rule;
        Questions = ToolName == "AskUserQuestion" ? ClaudeQuestion.Parse(Input) : null;
        ArrivedAt = arrivedAt;
        Deadline = deadline;
    }

    public long Id { get; }
    public string SessionId { get; }
    public string? Cwd { get; }
    public string ProjectName { get; }
    public string? SessionTitle { get; }
    /// <summary>The subagent's type when a subagent asked, else null.</summary>
    public string? AgentType { get; }
    public string ToolName { get; }
    public JsonObject Input { get; }
    public string? McpServer { get; }
    public ClaudePermissionRisk Risk { get; }
    /// <summary>The rule "Always allow" would add; null when there is no sensible one (dangerous, or too broad to say).</summary>
    public ClaudePermissionRule? Rule { get; }
    /// <summary>AskUserQuestion: the questions to answer (the card shows options instead of Allow / Deny); null for a permission.</summary>
    public IReadOnlyList<ClaudeQuestion>? Questions { get; }
    public bool IsQuestion => Questions is { Count: > 0 };
    /// <summary>ExitPlanMode: Claude asks to leave plan mode with this plan.</summary>
    public bool IsPlan => ToolName == "ExitPlanMode";
    public DateTime ArrivedAt { get; }
    public DateTime Deadline { get; }
    public TimeSpan Total => Deadline - ArrivedAt;

    internal readonly TaskCompletionSource<ClaudePermissionAnswer> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public string? Str(string key) => Input[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}

/// <summary>
/// The permission requests waiting for the person, oldest first. <see cref="Ask"/> is awaited by the hook handler (on a
/// pool thread) and completes on the person's choice (<see cref="Answer"/>), at the deadline (no decision, so Claude
/// Code's own dialog takes over), or when the hook went away (Claude Code ended it: answered in the terminal, the turn
/// was interrupted, the session closed). Thread-safe; <see cref="Changed"/> goes through the post callback.
/// </summary>
public sealed class ClaudePermissions
{
    private readonly object _gate = new();
    private readonly List<PendingPermission> _pending = new();
    private readonly Action<Action> _post;
    private long _nextId;

    public ClaudePermissions(Action<Action> post) => _post = post;

    /// <summary>Raised (through the post callback) when a prompt arrives or leaves.</summary>
    public event Action? Changed;

    /// <summary>Raised (through the post callback) when a prompt left with a decision, for the log and the UI's feedback.</summary>
    public event Action<PendingPermission, ClaudePermissionAnswer>? Answered;

    public IReadOnlyList<PendingPermission> Pending { get { lock (_gate) return _pending.ToList(); } }
    public int Count { get { lock (_gate) return _pending.Count; } }

    /// <summary>
    /// Puts a request in the queue and waits for its answer. <paramref name="timeout"/> is how long the notch holds it;
    /// <paramref name="destination"/> is the setting saying where an "Always allow" rule goes.
    /// </summary>
    public async Task<ClaudePermissionAnswer> Ask(ClaudeHookEvent e, ClaudeSessionInfo? session, TimeSpan timeout,
        string destination, CancellationToken ct)
    {
        var input = e.Obj("tool_input");
        string? cwd = e.Cwd ?? session?.Cwd;
        // Questions and plans aren't actions: no danger check, and no rule to remember.
        bool asking = e.ToolName is "AskUserQuestion" or "ExitPlanMode";
        var risk = asking ? ClaudePermissionRisk.Safe : ClaudePermissionRisk.Assess(e.ToolName, input, cwd);
        var rule = asking || risk.Dangerous ? null : ClaudePermissionRule.For(e.ToolName, input, cwd, e.Raw["permission_suggestions"] as JsonArray, destination);
        var now = DateTime.UtcNow;
        PendingPermission p;
        lock (_gate)
        {
            p = new PendingPermission(++_nextId, e, session, risk, rule, now, now + timeout);
            _pending.Add(p);
        }
        _post(() => Changed?.Invoke());

        using var reg = ct.Register(() => Finish(p, ClaudePermissionAnswer.None, quiet: true));
        using var timer = new CancellationTokenSource();
        _ = Task.Delay(timeout, timer.Token).ContinueWith(t => { if (!t.IsCanceled) Finish(p, ClaudePermissionAnswer.None); }, TaskScheduler.Default);
        try { return await p.Done.Task.ConfigureAwait(false); }
        finally { timer.Cancel(); }
    }

    /// <summary>The person's choice for one prompt. False when it isn't waiting any more.</summary>
    public bool Answer(long id, ClaudePermissionAnswer answer)
    {
        PendingPermission? p;
        lock (_gate) p = _pending.FirstOrDefault(x => x.Id == id);
        return p != null && Finish(p, answer);
    }

    /// <summary>Drops every prompt of a session that ended (their hooks are gone with it).</summary>
    public void DropSession(string sessionId)
    {
        List<PendingPermission> gone;
        lock (_gate) gone = _pending.Where(p => p.SessionId == sessionId).ToList();
        foreach (var p in gone) Finish(p, ClaudePermissionAnswer.None, quiet: true);
    }

    private bool Finish(PendingPermission p, ClaudePermissionAnswer answer, bool quiet = false)
    {
        lock (_gate)
        {
            if (!_pending.Remove(p)) return false;
        }
        p.Done.TrySetResult(answer);
        _post(() =>
        {
            if (!quiet) Answered?.Invoke(p, answer);
            Changed?.Invoke();
        });
        return true;
    }

    /// <summary>
    /// The hook output for an answer (Claude Code's PermissionRequest decision), or null for no decision. An
    /// "Always allow" carries its rule in <c>updatedPermissions</c>, and Claude Code writes it to the settings file itself.
    /// AskUserQuestion and ExitPlanMode need <c>updatedInput</c> with an allow (a bare allow isn't enough for them): the
    /// question's input with <c>answers</c> added, or the plan's input as it was.
    /// </summary>
    public static JsonObject? AnswerJson(ClaudePermissionAnswer answer, string? toolName = null, JsonObject? input = null)
    {
        JsonObject decision;
        switch (answer.Choice)
        {
            case ClaudePermissionChoice.Allow when toolName == "AskUserQuestion":
                if (input == null || answer.Answers is not { Count: > 0 } answers) return null; // nothing to say: the terminal asks
                decision = new JsonObject { ["behavior"] = "allow", ["updatedInput"] = ClaudeQuestion.UpdatedInput(input, answers) };
                break;
            case ClaudePermissionChoice.Allow when toolName == "ExitPlanMode" && input != null:
                decision = new JsonObject { ["behavior"] = "allow", ["updatedInput"] = input.DeepClone() };
                break;
            case ClaudePermissionChoice.Allow:
                decision = new JsonObject { ["behavior"] = "allow" };
                break;
            case ClaudePermissionChoice.AlwaysAllow when answer.Rule is { } rule:
                decision = new JsonObject
                {
                    ["behavior"] = "allow",
                    ["updatedPermissions"] = new JsonArray(rule.ToUpdate()),
                };
                break;
            case ClaudePermissionChoice.AlwaysAllow:
                decision = new JsonObject { ["behavior"] = "allow" };
                break;
            case ClaudePermissionChoice.Deny:
                decision = new JsonObject { ["behavior"] = "deny", ["message"] = "Denied from Dynamic Notch", ["interrupt"] = false };
                break;
            default:
                return null;
        }
        return new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PermissionRequest", ["decision"] = decision },
        };
    }
}
