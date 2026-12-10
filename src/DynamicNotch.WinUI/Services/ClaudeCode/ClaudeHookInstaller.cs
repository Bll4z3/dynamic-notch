using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DynamicNotch.Services;

namespace DynamicNotch.ClaudeCode;

public enum HookInstallState { NotInstalled, Installed, NeedsUpdate, Unreadable }

/// <summary>Where the notch's hooks stand in Claude Code's settings, with a line saying why when they need attention.</summary>
public sealed record HookInstallStatus(HookInstallState State, string Detail);

/// <summary>
/// Adds, updates and removes the notch's hooks in Claude Code's user settings (<c>~/.claude/settings.json</c>, or the
/// folder in CLAUDE_CONFIG_DIR). Each hook runs this exe with <c>--claude-hook</c> (see <see cref="ClaudeHookRelay"/>),
/// in exec form (no shell), so it works the same whether Claude Code runs hooks in Git Bash or PowerShell.
///
/// Only entries that are ours are touched (a command hook whose args hold <c>--claude-hook</c>); everything else in the
/// file is kept as it was, in its order. Before every write the file is copied to the data folder's
/// claude-settings-backups (the newest <see cref="KeepBackups"/> are kept), and the new file is written beside it and
/// swapped in, so Claude Code never reads half a file.
/// </summary>
public sealed class ClaudeHookInstaller
{
    /// <summary>Bump when <see cref="Spec"/> changes, so Settings offers "Update hooks" to people on the old set.</summary>
    public const int HooksVersion = 4;
    public const string RelayArg = "--claude-hook";
    private const string VersionArg = "--hooks-version";
    private const int KeepBackups = 10;
    /// <summary>PermissionRequest's timeout: longer than the longest countdown (120 s), so the notch's "no decision" comes first.</summary>
    public const int PermissionTimeout = 130;

    /// <summary>
    /// The hooks the notch installs: event, matcher (null = all) and whether Claude Code waits for it. Events the notch
    /// only watches are async, so Claude Code never waits on the relay for them; SessionEnd can't be (the session is
    /// closing), and it is quick anyway. PostToolBatch is the one the notch answers: Claude Code waits for it (once per
    /// round of tool calls) so the notch's Stop button can end the turn there with <c>continue: false</c>.
    /// PermissionRequest is waited for too (v4): the notch shows the prompt and answers Allow / Deny, or nothing when its
    /// countdown runs out, and Claude Code then shows its own dialog. The relay returns at once when the notch isn't running.
    /// </summary>
    private static readonly (string Event, string? Matcher, bool Async)[] Spec =
    {
        ("SessionStart", null, true),
        ("SessionEnd", null, false),
        ("UserPromptSubmit", null, true),
        ("Stop", null, true),
        ("StopFailure", null, true),
        ("Notification", null, true),
        ("PermissionRequest", "*", false),
        ("PermissionDenied", "*", true),
        ("PreToolUse", "*", true),
        ("PostToolUse", "*", true),
        ("PostToolUseFailure", "*", true),
        ("PostToolBatch", null, false),
        ("SubagentStart", null, true),
        ("SubagentStop", null, true),
        ("PreCompact", null, true),
        ("PostCompact", null, true),
        ("TaskCreated", null, true),
        ("TaskCompleted", null, true),
    };

    private static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _exe;

    /// <param name="settingsPath">Claude Code's settings file (default: the user's); tests pass a scratch copy.</param>
    /// <param name="exePath">The exe the hooks run (default: this one).</param>
    public ClaudeHookInstaller(string? settingsPath = null, string? exePath = null)
    {
        SettingsPath = settingsPath ?? DefaultSettingsPath();
        _exe = exePath ?? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "DynamicNotch.exe");
    }

    public string SettingsPath { get; }
    public static string BackupFolder { get; } = Path.Combine(SettingsService.DataFolder, "claude-settings-backups");

    public static string DefaultSettingsPath()
    {
        string? dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        return Path.Combine(dir, "settings.json");
    }

    /// <summary>Reads the file and says whether the notch's hooks are there and current.</summary>
    public HookInstallStatus Status()
    {
        JsonObject root;
        try { root = Read(); }
        catch (Exception ex) { return new(HookInstallState.Unreadable, $"Couldn't read {SettingsPath}: {ex.Message}"); }

        var ours = Ours(root).ToList();
        if (ours.Count == 0) return new(HookInstallState.NotInstalled, "Not installed");
        var otherExe = ours.Select(o => o.Handler["command"]?.GetValue<string>()).FirstOrDefault(c => !SamePath(c, _exe));
        if (otherExe != null) return new(HookInstallState.NeedsUpdate, $"The hooks run another copy of Dynamic Notch ({otherExe})");
        if (ours.Any(o => VersionOf(o.Handler) != HooksVersion)) return new(HookInstallState.NeedsUpdate, "Installed by an older version of Dynamic Notch");
        foreach (var (ev, matcher, isAsync) in Spec)
        {
            bool present = ours.Any(o => o.Event == ev && o.Matcher == matcher && IsAsync(o.Handler) == isAsync);
            if (!present) return new(HookInstallState.NeedsUpdate, $"The {ev} hook is missing");
        }
        if (ours.Count != Spec.Length) return new(HookInstallState.NeedsUpdate, "Some hooks are doubled up");
        return new(HookInstallState.Installed, "Installed");
    }

    /// <summary>Adds the notch's hooks (replacing any older ones of ours). Returns null on success, else why not.</summary>
    public string? Install() => Change(root =>
    {
        RemoveOurs(root);
        var hooks = root["hooks"] as JsonObject ?? new JsonObject();
        root["hooks"] = hooks;
        foreach (var (ev, matcher, isAsync) in Spec)
        {
            var groups = hooks[ev] as JsonArray ?? new JsonArray();
            hooks[ev] = groups;
            var group = new JsonObject();
            if (matcher != null) group["matcher"] = matcher;
            group["hooks"] = new JsonArray(Handler(isAsync, ev));
            groups.Add(group);
        }
    });

    /// <summary>Removes the notch's hooks, leaving everything else. Returns null on success, else why not.</summary>
    public string? Uninstall() => Change(RemoveOurs);

    private JsonObject Handler(bool isAsync, string ev)
    {
        var h = new JsonObject
        {
            ["type"] = "command",
            ["command"] = _exe,
            ["args"] = new JsonArray(RelayArg, VersionArg, HooksVersion.ToString()),
            // Async ones end on their own in a moment; SessionEnd shares Claude Code's short exit budget, and
            // PostToolBatch holds up the turn, so neither may hang. PermissionRequest waits for the person.
            ["timeout"] = ev switch { "SessionEnd" => 2, "PostToolBatch" => 5, "PermissionRequest" => PermissionTimeout, _ => 10 },
        };
        if (isAsync) h["async"] = true;
        return h;
    }

    private string? Change(Action<JsonObject> edit)
    {
        try
        {
            var root = Read();
            edit(root);
            Backup();
            string? dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // Keep the file's own line endings (Claude Code writes \n; the indented writer would use \r\n). JSON strings
            // can't hold a raw line break, so this only touches the layout.
            bool crlf = File.Exists(SettingsPath) && File.ReadAllText(SettingsPath).Contains("\r\n");
            string json = root.ToJsonString(WriteOptions).Replace("\r\n", "\n");
            if (crlf) json = json.Replace("\n", "\r\n");
            string temp = SettingsPath + ".dynamic-notch.tmp";
            File.WriteAllText(temp, json + (crlf ? "\r\n" : "\n"), new UTF8Encoding(false));
            if (File.Exists(SettingsPath)) File.Replace(temp, SettingsPath, null);
            else File.Move(temp, SettingsPath);
            ClaudeCodeLog.Info($"hooks written to {SettingsPath}");
            return null;
        }
        catch (Exception ex)
        {
            ClaudeCodeLog.Error("couldn't change Claude Code's settings", ex);
            return ex is JsonException ? $"{SettingsPath} isn't valid JSON, so it was left alone." : ex.Message;
        }
    }

    private JsonObject Read()
    {
        if (!File.Exists(SettingsPath)) return new JsonObject();
        string text = File.ReadAllText(SettingsPath);
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        return JsonNode.Parse(text, null, ReadOptions) as JsonObject ?? throw new JsonException("The settings file isn't a JSON object.");
    }

    private void Backup()
    {
        if (!File.Exists(SettingsPath)) return;
        Directory.CreateDirectory(BackupFolder);
        File.Copy(SettingsPath, Path.Combine(BackupFolder, $"settings-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), overwrite: true);
        foreach (var old in new DirectoryInfo(BackupFolder).GetFiles("settings-*.json").OrderByDescending(f => f.Name).Skip(KeepBackups))
            try { old.Delete(); } catch { /* in use: next time */ }
    }

    /// <summary>Takes every handler of ours out; groups and events left empty go too (and "hooks" itself when it empties).</summary>
    private static void RemoveOurs(JsonObject root)
    {
        if (root["hooks"] is not JsonObject hooks) return;
        foreach (var (ev, node) in hooks.ToList())
        {
            if (node is not JsonArray groups) continue;
            foreach (var group in groups.OfType<JsonObject>().ToList())
            {
                if (group["hooks"] is not JsonArray handlers) continue;
                bool hadOurs = false;
                foreach (var h in handlers.OfType<JsonObject>().Where(IsOurs).ToList()) { handlers.Remove(h); hadOurs = true; }
                if (hadOurs && handlers.Count == 0) groups.Remove(group);
            }
            if (groups.Count == 0) hooks.Remove(ev);
        }
        if (hooks.Count == 0) root.Remove("hooks");
    }

    private static IEnumerable<(string Event, string? Matcher, JsonObject Handler)> Ours(JsonObject root)
    {
        if (root["hooks"] is not JsonObject hooks) yield break;
        foreach (var (ev, node) in hooks)
        {
            if (node is not JsonArray groups) continue;
            foreach (var group in groups.OfType<JsonObject>())
            {
                if (group["hooks"] is not JsonArray handlers) continue;
                string? matcher = group["matcher"] is JsonValue m && m.TryGetValue(out string? ms) && ms.Length > 0 ? ms : null;
                foreach (var h in handlers.OfType<JsonObject>().Where(IsOurs)) yield return (ev, matcher, h);
            }
        }
    }

    private static bool IsOurs(JsonObject h) =>
        h["args"] is JsonArray args && args.Any(a => a is JsonValue v && v.TryGetValue(out string? s) && s == RelayArg);

    private static int VersionOf(JsonObject h)
    {
        if (h["args"] is not JsonArray args) return 0;
        var list = args.Select(a => a is JsonValue v && v.TryGetValue(out string? s) ? s : "").ToList();
        int i = list.IndexOf(VersionArg);
        return i >= 0 && i + 1 < list.Count && int.TryParse(list[i + 1], out int n) ? n : 0;
    }

    private static bool IsAsync(JsonObject h) => h["async"] is JsonValue v && v.TryGetValue(out bool b) && b;

    private static bool SamePath(string? a, string b)
    {
        if (a == null) return false;
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }
}
