using System.IO;
using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// Turns a tool call into the short stage line the notch shows ("Editing NotchWindow.xaml", "Running tests"). Only file
/// names and the descriptions Claude writes for its own commands are used, never file contents or full commands, and the
/// result is kept in memory for the UI only (claude-code.log keeps tool names).
/// </summary>
public static class ClaudeStageText
{
    /// <summary>The stage for a PreToolUse event, or null when the tool shouldn't change it (task-list tools).</summary>
    public static string? For(string? tool, JsonObject? input)
    {
        if (string.IsNullOrEmpty(tool) || ClaudeTaskTracker.IsTaskTool(tool)) return null;
        string? file = FileName(Str(input, "file_path") ?? Str(input, "notebook_path") ?? Str(input, "path"));
        switch (tool)
        {
            case "Edit" or "MultiEdit": return file is null ? "Editing a file" : $"Editing {file}";
            case "Write": return file is null ? "Writing a file" : $"Writing {file}";
            case "NotebookEdit": return file is null ? "Editing a notebook" : $"Editing {file}";
            case "Read": return file is null ? "Reading a file" : $"Reading {file}";
            case "Bash" or "PowerShell":
                return Str(input, "description") is { } d ? Sentence(d) : "Running a command";
            case "BashOutput" or "Monitor": return "Watching a command";
            case "KillShell" or "KillBash" or "TaskStop": return "Stopping a command";
            case "Grep" or "Glob" or "LS": return "Searching the code";
            case "WebFetch": return "Reading the web";
            case "WebSearch": return "Searching the web";
            case "Task" or "Agent":
                return Str(input, "description") is { } a ? $"Agent: {Sentence(a)}" : "Running an agent";
            case "AskUserQuestion": return "Asking you a question";
            case "ExitPlanMode": return "Plan ready for review";
            case "Skill": return Str(input, "skill") is { } sk ? $"Using {Words(sk.Split(':')[^1])}" : "Using a skill";
            case "ToolSearch": return "Loading tools";
        }
        if (tool.StartsWith("mcp__", StringComparison.Ordinal))
        {
            string name = tool.Split("__")[^1];
            return $"Using {Words(name)}";
        }
        return $"Using {Words(tool)}";
    }

    private static string? Str(JsonObject? o, string key) =>
        o?[key] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static string? FileName(string? path)
    {
        if (path is null) return null;
        string name = Path.GetFileName(path.TrimEnd('\\', '/'));
        return name.Length == 0 ? null : name;
    }

    /// <summary>"run the unit tests" → "Run the unit tests", one line, no trailing full stop.</summary>
    private static string Sentence(string s)
    {
        s = s.ReplaceLineEndings(" ").Trim().TrimEnd('.');
        return s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>"get_current_page" / "getCurrentPage" → "get current page".</summary>
    private static string Words(string name)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c is '_' or '-') { sb.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && char.IsLower(name[i - 1])) sb.Append(' ');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Trim();
    }
}
