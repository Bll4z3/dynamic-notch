using System.Text.RegularExpressions;
using DynamicNotch.Mascots;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// Which state the main ghost shows for a session, from what the hooks told us (pure, so the self-test can check it):
/// <list type="bullet">
/// <item>Coding: Edit, Write, MultiEdit, NotebookEdit, Bash or PowerShell running. Searching: Read, Grep, Glob, LS,
/// WebSearch or WebFetch running.</item>
/// <item>Thinking: working with no tool running, another tool (Agent, MCP, Skill, task lists), or compacting.</item>
/// <item>Needs you: a permission prompt, question, plan or notification waiting.</item>
/// <item>Done for 3 s after the turn finishes, then Idle; Error for 2 s after a failed tool, or after a failed turn.</item>
/// <item>Sleeping: no session, or no event for the sleep timeout while not working.</item>
/// </list>
/// </summary>
public static class MascotStates
{
    public static readonly TimeSpan DoneFor = TimeSpan.FromMilliseconds(MascotMotion.DoneHoldMs);
    public static readonly TimeSpan ErrorFor = TimeSpan.FromMilliseconds(MascotMotion.ErrorHoldMs);

    public static bool IsCodingTool(string? tool) => tool is "Edit" or "Write" or "MultiEdit" or "NotebookEdit" or "Bash" or "PowerShell";
    public static bool IsSearchTool(string? tool) => tool is "Read" or "Grep" or "Glob" or "LS" or "WebSearch" or "WebFetch";

    /// <summary>The state now, and when it may change by itself (null = only on the next event).</summary>
    public static (MascotState State, DateTime? RecheckAt) Resolve(ClaudeSessionInfo? s, DateTime now, TimeSpan sleepAfter)
    {
        if (s == null || s.State == ClaudeSessionState.Ended) return (MascotState.Sleeping, null);
        DateTime sleepAt = s.LastEventAt + sleepAfter;
        bool waiting = s.State is ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput;
        if (!waiting && s.ToolFailedAt is { } failed && now - failed < ErrorFor && s.State == ClaudeSessionState.Working)
            return (MascotState.Error, failed + ErrorFor);
        switch (s.State)
        {
            case ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput:
                return (MascotState.NeedsYou, null);
            case ClaudeSessionState.Compacting:
                return (MascotState.Thinking, null);
            case ClaudeSessionState.Working:
                return (IsCodingTool(s.CurrentTool) ? MascotState.Coding : IsSearchTool(s.CurrentTool) ? MascotState.Searching : MascotState.Thinking, null);
            case ClaudeSessionState.Finished when now - s.StateChangedAt < DoneFor:
                return (MascotState.Done, s.StateChangedAt + DoneFor);
        }
        if (now >= sleepAt) return (MascotState.Sleeping, null);
        return (s.State == ClaudeSessionState.Failed ? MascotState.Error : MascotState.Idle, sleepAt);
    }
}

/// <summary>
/// A subagent's mascot role: a settings override for its name (the subagent type), then Claude Code's built-in agents
/// (Explore, Plan, general-purpose), then keywords in its name (the last one wins: "code-reviewer" reviews) or else its
/// description (the first one wins: "Fix the failing test" codes), else General.
/// </summary>
public static class MascotRoles
{
    private static readonly (MascotRole Role, Regex Pattern)[] Keywords =
    {
        (MascotRole.Researcher, new Regex(@"\b(research\w*|investigat\w*)", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (MascotRole.Coder, new Regex(@"\b(code|coder|coding|implement\w*|build\w*|fix\w*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (MascotRole.Tester, new Regex(@"\b(test\w*|qa|verif\w*)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
        (MascotRole.Reviewer, new Regex(@"\b(review\w*|audit\w*|check\w*)", RegexOptions.IgnoreCase | RegexOptions.Compiled)),
    };

    public static MascotRole For(string? type, string? description, IReadOnlyDictionary<string, string>? overrides = null)
    {
        if (!string.IsNullOrWhiteSpace(type) && overrides != null)
            foreach (var (name, role) in overrides)
                if (string.Equals(name.Trim(), type.Trim(), StringComparison.OrdinalIgnoreCase) && Parse(role) is { } r) return r;
        switch (type)
        {
            case "Explore": return MascotRole.Explorer;
            case "Plan": return MascotRole.Planner;
            case "general-purpose": return MascotRole.General;
        }
        return Match(type, last: true) ?? Match(description, last: false) ?? MascotRole.General;
    }

    private static MascotRole? Match(string? text, bool last)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Replace('_', ' ');
        MascotRole? best = null;
        int bestAt = last ? -1 : int.MaxValue;
        foreach (var (role, pattern) in Keywords)
            foreach (Match m in pattern.Matches(text))
                if (last ? m.Index > bestAt : m.Index < bestAt) { best = role; bestAt = m.Index; }
        return best;
    }

    /// <summary>A role from its name ("Coder", "coder"); null if it isn't one.</summary>
    public static MascotRole? Parse(string? name) =>
        Enum.TryParse<MascotRole>(name?.Trim(), ignoreCase: true, out var r) && Enum.IsDefined(r) ? r : null;
}
