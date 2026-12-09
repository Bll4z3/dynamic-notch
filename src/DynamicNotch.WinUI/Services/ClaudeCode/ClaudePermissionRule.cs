using System.IO;
using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>One permission rule: a tool and, for most tools, what it applies to ("Bash" + "npm test" = <c>Bash(npm test)</c>).</summary>
public sealed record ClaudeRuleItem(string ToolName, string? RuleContent)
{
    public string Text => string.IsNullOrEmpty(RuleContent) ? ToolName : $"{ToolName}({RuleContent})";
}

/// <summary>
/// The rule(s) the prompt's "Always allow" adds, and where. The notch hands them to Claude Code in the hook answer
/// (<c>updatedPermissions</c>, an <c>addRules</c> entry) and Claude Code writes them to the settings file, exactly as its
/// own "don't ask again" does. A compound command may need one rule per part, as Claude Code's own suggestions give.
/// </summary>
public sealed record ClaudePermissionRule(IReadOnlyList<ClaudeRuleItem> Rules, string Destination, string? Cwd)
{
    public string Text => string.Join(", ", Rules.Select(r => r.Text));

    /// <summary>Claude Code's name for the destination: localSettings, projectSettings or userSettings.</summary>
    public string DestinationName => Destination switch { "project" => "projectSettings", "user" => "userSettings", _ => "localSettings" };

    /// <summary>The file the rule lands in, for the confirm line.</summary>
    public string SettingsFile => Destination switch
    {
        "user" => ClaudeHookInstaller.DefaultSettingsPath(),
        "project" => Path.Combine(Cwd ?? ".", ".claude", "settings.json"),
        _ => Path.Combine(Cwd ?? ".", ".claude", "settings.local.json"),
    };

    /// <summary>The <c>updatedPermissions</c> entry for the hook answer.</summary>
    public JsonObject ToUpdate()
    {
        var rules = new JsonArray();
        foreach (var r in Rules)
        {
            var o = new JsonObject { ["toolName"] = r.ToolName };
            if (!string.IsNullOrEmpty(r.RuleContent)) o["ruleContent"] = r.RuleContent;
            rules.Add(o);
        }
        return new JsonObject { ["type"] = "addRules", ["rules"] = rules, ["behavior"] = "allow", ["destination"] = DestinationName };
    }

    private const int MaxCommandRule = 200;

    /// <summary>
    /// The rule for a request: Claude Code's own allow suggestion when it sent one (its rules, our destination), else one
    /// built from the tool and its input. Null when there's no rule worth offering (a long or multi-line command).
    /// </summary>
    public static ClaudePermissionRule? For(string? toolName, JsonObject? input, string? cwd, JsonArray? suggestions, string destination)
    {
        if (string.IsNullOrEmpty(toolName)) return null;
        if (FromSuggestions(suggestions) is { Count: > 0 } suggested) return new(suggested, destination, cwd);
        if (Built(toolName, input, cwd) is { } item) return new(new[] { item }, destination, cwd);
        return null;
    }

    private static List<ClaudeRuleItem>? FromSuggestions(JsonArray? suggestions)
    {
        if (suggestions == null) return null;
        foreach (var s in suggestions.OfType<JsonObject>())
        {
            if (s["type"]?.ToString() != "addRules" || s["behavior"]?.ToString() is { } b && b != "allow") continue;
            if (s["rules"] is not JsonArray rules) continue;
            var items = rules.OfType<JsonObject>()
                .Select(r => (Tool: r["toolName"]?.ToString(), Content: r["ruleContent"]?.ToString()))
                .Where(r => !string.IsNullOrEmpty(r.Tool))
                .Select(r => new ClaudeRuleItem(r.Tool!, string.IsNullOrEmpty(r.Content) ? null : r.Content))
                .ToList();
            if (items.Count > 0) return items;
        }
        return null;
    }

    private static ClaudeRuleItem? Built(string tool, JsonObject? input, string? cwd)
    {
        string? Str(string key) => input?[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        switch (tool)
        {
            case "Bash" or "PowerShell":
                string? cmd = Str("command")?.Trim();
                if (string.IsNullOrEmpty(cmd) || cmd.Length > MaxCommandRule || cmd.Contains('\n')) return null;
                return new ClaudeRuleItem(tool, cmd);
            case "Edit" or "Write" or "MultiEdit" or "NotebookEdit":
                // Edit rules cover every file-editing tool; allow the file's folder (relative to the project) and below.
                string? file = Str("file_path") ?? Str("notebook_path");
                if (string.IsNullOrEmpty(file) || string.IsNullOrEmpty(cwd)) return new ClaudeRuleItem("Edit", null);
                try
                {
                    string dir = Path.GetDirectoryName(Path.GetFullPath(file, cwd)) ?? cwd;
                    string rel = Path.GetRelativePath(cwd, dir).Replace('\\', '/');
                    return new ClaudeRuleItem("Edit", rel is "." or "" ? "**" : $"{rel}/**");
                }
                catch { return new ClaudeRuleItem("Edit", null); }
            case "WebFetch":
                return Uri.TryCreate(Str("url"), UriKind.Absolute, out var url) ? new ClaudeRuleItem("WebFetch", $"domain:{url.Host}") : null;
            default:
                return new ClaudeRuleItem(tool, null); // MCP tools and the rest: the tool itself
        }
    }
}
