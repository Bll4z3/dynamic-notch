using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// One Claude Code hook event as the notch received it: the common fields Claude Code sends with every hook (see the
/// hooks reference, "Common input fields"), the tool fields where there are any, and the whole JSON in <see cref="Raw"/>
/// for the event-specific ones. <see cref="StartedAt"/> is when the hook started on Claude Code's side (the relay's
/// clock), so events that raced each other through separate relays can still be put in order.
/// </summary>
public sealed record ClaudeHookEvent(
    string Name,
    string SessionId,
    string? Cwd,
    string? TranscriptPath,
    string? PermissionMode,
    string? AgentId,
    string? AgentType,
    string? ToolName,
    string? ToolUseId,
    DateTime StartedAt,
    JsonObject Raw)
{
    /// <summary>True for an event raised inside a subagent (or a teammate): it carries agent_id.</summary>
    public bool IsFromAgent => !string.IsNullOrEmpty(AgentId);

    public string? Str(string key) => Raw[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    public bool Bool(string key) => Raw[key] is JsonValue v && v.TryGetValue(out bool b) && b;
    public JsonObject? Obj(string key) => Raw[key] as JsonObject;

    /// <summary>Parses a hook's stdin JSON; null when it isn't a hook event (no hook_event_name or session_id).</summary>
    public static ClaudeHookEvent? Parse(JsonNode? node, DateTime startedAt)
    {
        if (node is not JsonObject o) return null;
        string? S(string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrEmpty(s) ? s : null;
        if (S("hook_event_name") is not { } name || S("session_id") is not { } session) return null;
        return new ClaudeHookEvent(name, session, S("cwd"), S("transcript_path"), S("permission_mode"),
            S("agent_id"), S("agent_type"), S("tool_name"), S("tool_use_id"), startedAt, o);
    }
}
