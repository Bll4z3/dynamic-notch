using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// Whether a permission request looks dangerous, and why, in short lines for the prompt card ("Deletes files",
/// "Touches files outside Dynamic Island Project"). A best-effort reading of the command, not a sandbox: it catches the
/// usual destructive commands (in Bash and PowerShell spelling) and paths outside the project folder, so the card can
/// slow the person down. Claude Code's own rules still decide what may run.
/// </summary>
public sealed record ClaudePermissionRisk(bool Dangerous, IReadOnlyList<string> Reasons)
{
    public static readonly ClaudePermissionRisk Safe = new(false, Array.Empty<string>());

    private static readonly string[] FileTools = { "Edit", "Write", "MultiEdit", "NotebookEdit" };
    private static readonly string[] ReadTools = { "Read", "Glob", "Grep", "LS" };

    public static ClaudePermissionRisk Assess(string? toolName, JsonObject? input, string? cwd)
    {
        var reasons = new List<string>();
        void Add(string r) { if (!reasons.Contains(r)) reasons.Add(r); }
        string project = ClaudeSessions.ProjectOf(cwd);
        string? Str(string key) => input?[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

        if (toolName is "Bash" or "PowerShell" && Str("command") is { Length: > 0 } command)
        {
            foreach (var r in CommandReasons(command)) Add(r);
            if (OutsidePaths(command, cwd)) Add($"Touches files outside {project}");
        }
        else if (FileTools.Contains(toolName) && (Str("file_path") ?? Str("notebook_path")) is { Length: > 0 } file)
        {
            if (cwd != null && !IsInside(file, cwd)) Add($"Writes outside {project}");
        }
        else if (ReadTools.Contains(toolName) && (Str("file_path") ?? Str("path")) is { Length: > 0 } path)
        {
            if (cwd != null && !IsInside(path, cwd)) Add($"Reads outside {project}");
        }
        return reasons.Count == 0 ? Safe : new ClaudePermissionRisk(true, reasons);
    }

    // ---- commands ----

    /// <summary>The reasons a shell command is destructive, from each of its simple commands.</summary>
    public static IEnumerable<string> CommandReasons(string command)
    {
        var segments = Segments(command);
        bool downloads = false;
        foreach (var (words, piped) in segments)
        {
            if (words.Count == 0) continue;
            string cmd = Program(words[0]);
            var args = words.Skip(1).ToList();
            var lower = args.Select(a => a.ToLowerInvariant()).ToList();
            bool Flag(params string[] f) => lower.Any(a => f.Contains(a));
            // Short flags may be bundled: -rf, -fdx.
            bool Short(char c) => lower.Any(a => a.Length > 1 && a[0] == '-' && a[1] != '-' && a.Contains(c));

            switch (cmd)
            {
                case "rm" or "rmdir" or "del" or "erase" or "rd" or "remove-item" or "ri" or "unlink" or "shred" or "srm":
                    yield return "Deletes files"; break;
                case "format" or "format-volume" or "clear-disk" or "diskpart" or "initialize-disk" or "fdisk" or "wipefs":
                    yield return "Formats or wipes a disk"; break;
                case "dd" when lower.Any(a => a.StartsWith("of=")):
                    yield return "Writes raw data to a device"; break;
                case "reg" when lower.FirstOrDefault() is "delete" or "add" or "import":
                case "remove-itemproperty" or "set-itemproperty" or "new-itemproperty":
                    yield return "Changes the registry"; break;
                case "shutdown" or "restart-computer" or "stop-computer" or "reboot" or "poweroff" or "halt":
                    yield return "Shuts down or restarts the PC"; break;
                case "set-executionpolicy":
                    yield return "Changes the PowerShell script policy"; break;
                case "takeown" or "icacls" or "cacls":
                    yield return "Changes file permissions"; break;
                case "chmod" or "chown" when Short('r') || Flag("--recursive"):
                    yield return "Changes permissions recursively"; break;
                case "git":
                    foreach (var r in GitReasons(lower)) yield return r;
                    break;
                case "sh" or "bash" or "zsh" or "pwsh" or "powershell" or "iex" or "invoke-expression" or "cmd" when piped && downloads:
                    yield return "Runs a script straight from the internet"; break;
            }
            if (cmd is "curl" or "wget" or "iwr" or "irm" or "invoke-webrequest" or "invoke-restmethod") downloads = true;
            if (cmd is "mkfs" || cmd.StartsWith("mkfs.")) yield return "Formats or wipes a disk";
        }
    }

    private static IEnumerable<string> GitReasons(List<string> a)
    {
        // Skip global options (-C dir, -c k=v, --no-pager) to find the subcommand.
        int i = 0;
        while (i < a.Count && a[i].StartsWith('-')) i += a[i] is "-c" or "-C" ? 2 : 1;
        if (i >= a.Count) yield break;
        string sub = a[i];
        var rest = a.Skip(i + 1).ToList();
        bool Has(params string[] f) => rest.Any(x => f.Contains(x));
        bool Short(char c) => rest.Any(x => x.Length > 1 && x[0] == '-' && x[1] != '-' && x.Contains(c));
        switch (sub)
        {
            case "push" when Has("--force", "-f", "--force-with-lease", "--mirror", "--delete", "-d") || rest.Any(x => x.StartsWith("+") || x.StartsWith("--force-with-lease=") || x.StartsWith(":")):
                yield return "Rewrites or deletes history on the remote"; break;
            case "reset" when Has("--hard", "--merge", "--keep"):
                yield return "Throws away uncommitted changes"; break;
            case "clean" when Short('f') || Has("--force"):
                yield return "Deletes untracked files"; break;
            case "checkout" when rest.Contains("--") || Has(".", "-f", "--force"):
            case "restore" when !Has("--staged") || Has("--worktree", "-w"):
                yield return "Throws away uncommitted changes"; break;
            case "branch" when Has("-D") || (Has("-d", "--delete") && Has("-f", "--force")):
                yield return "Deletes a branch"; break;
            case "stash" when rest.FirstOrDefault() is "drop" or "clear":
                yield return "Deletes stashed changes"; break;
            case "rebase" or "filter-branch" or "filter-repo":
                yield return "Rewrites history"; break;
        }
    }

    /// <summary>The command's name without its folder, extension or case ("C:\x\Remove-Item.exe" → "remove-item").</summary>
    private static string Program(string word)
    {
        string w = word.Trim('&', '(', ')', '{', '}').Replace('\\', '/');
        int slash = w.LastIndexOf('/');
        if (slash >= 0) w = w[(slash + 1)..];
        w = w.ToLowerInvariant();
        foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".com" })
            if (w.EndsWith(ext)) w = w[..^ext.Length];
        return w;
    }

    private static readonly HashSet<string> Wrappers = new(StringComparer.OrdinalIgnoreCase)
        { "sudo", "doas", "env", "command", "builtin", "exec", "nohup", "time", "xargs", "call", "start", "runas", "&" };

    /// <summary>
    /// Splits a command line into simple commands (on ; &amp;&amp; || | and new lines, outside quotes) and each into words,
    /// with wrappers (sudo, env X=1, cmd /c) taken off the front. Piped = the segment reads the one before through |.
    /// </summary>
    public static List<(List<string> Words, bool Piped)> Segments(string command)
    {
        var result = new List<(List<string>, bool)>();
        var words = new List<string>();
        var word = new StringBuilder();
        bool inWord = false, piped = false;
        char quote = '\0';
        void EndWord() { if (inWord) words.Add(word.ToString()); word.Clear(); inWord = false; }
        void EndSegment(bool nextPiped)
        {
            EndWord();
            result.Add((Unwrap(words), piped));
            words = new List<string>();
            piped = nextPiped;
        }
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            if (quote != '\0')
            {
                if (c == quote) quote = '\0'; else word.Append(c);
                continue;
            }
            switch (c)
            {
                case '"' or '\'': quote = c; inWord = true; break;
                case ' ' or '\t': EndWord(); break;
                case '\n' or '\r' or ';': EndSegment(false); break;
                case '&' when i + 1 < command.Length && command[i + 1] == '&': EndSegment(false); i++; break;
                case '|' when i + 1 < command.Length && command[i + 1] == '|': EndSegment(false); i++; break;
                case '|': EndSegment(true); break;
                case '`' or '(' or ')' when !inWord: break; // $(…) and subshells: their words still count
                default: word.Append(c); inWord = true; break;
            }
        }
        EndSegment(false);
        return result;
    }

    private static List<string> Unwrap(List<string> words)
    {
        int i = 0;
        while (i < words.Count)
        {
            string w = words[i];
            if (Wrappers.Contains(w) || Regex.IsMatch(w, @"^[A-Za-z_][A-Za-z0-9_]*=")) { i++; continue; }
            // cmd /c …, powershell -Command …: the rest is the real command.
            string p = Program(w);
            if (p is "cmd" && i + 1 < words.Count && words[i + 1].Equals("/c", StringComparison.OrdinalIgnoreCase)) { i += 2; continue; }
            if (p is "powershell" or "pwsh" && i + 1 < words.Count && words[i + 1].StartsWith("-c", StringComparison.OrdinalIgnoreCase)) { i += 2; continue; }
            break;
        }
        if (i == 0) return words;
        // A wrapped command given as one quoted string ("cmd /c "rd /s x""): split it again.
        var rest = words.Skip(i).ToList();
        return rest.Count == 1 && rest[0].Contains(' ') ? Segments(rest[0]).FirstOrDefault().Words ?? rest : rest;
    }

    // ---- paths ----

    /// <summary>True when an argument of the command is a path outside the project (the temp folder doesn't count).</summary>
    public static bool OutsidePaths(string command, string? cwd)
    {
        if (string.IsNullOrEmpty(cwd)) return false;
        foreach (var (words, _) in Segments(command))
        {
            foreach (var raw in words.Skip(1))
            {
                // --out=C:\x, -oC:\x is too clever: take the part after '=' only.
                string arg = raw.Contains('=') && !raw.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? raw[(raw.IndexOf('=') + 1)..] : raw;
                if (PathOf(arg, cwd) is { } full && !IsInside(full, cwd) && !IsHarmless(full)) return true;
            }
        }
        return false;
    }

    /// <summary>The full path an argument names, when it clearly names one (absolute, ~, Git Bash /c/…, or ..), else null.</summary>
    private static string? PathOf(string arg, string cwd)
    {
        if (arg.Length == 0 || arg.Contains("://")) return null;
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string a = arg;
        if (a.StartsWith("~")) a = home + a[1..];
        else if (a.StartsWith("$HOME", StringComparison.Ordinal)) a = home + a[5..];
        else if (a.StartsWith("$env:USERPROFILE", StringComparison.OrdinalIgnoreCase)) a = home + a[16..];
        else if (a.StartsWith("%USERPROFILE%", StringComparison.OrdinalIgnoreCase)) a = home + a[13..];
        else if (Regex.IsMatch(a, @"^/[a-zA-Z]/")) a = $"{char.ToUpperInvariant(a[1])}:\\{a[3..]}"; // Git Bash /c/Users
        // A Unix path needs a second slash (/etc/hosts): a bare /s or /quiet is a Windows switch (rd /s /q).
        bool absolute = Regex.IsMatch(a, @"^[A-Za-z]:[\\/]") || a.StartsWith(@"\\") || (a.StartsWith('/') && a.IndexOf('/', 1) > 1);
        bool climbs = a == ".." || a.StartsWith("../") || a.StartsWith(@"..\") || a.Contains("/../") || a.Contains(@"\..\");
        if (!absolute && !climbs && a == arg) return null;
        try { return Path.GetFullPath(a, cwd); }
        catch { return null; }
    }

    private static bool IsHarmless(string full)
    {
        string f = full.Replace('/', '\\').TrimEnd('\\');
        if (f.EndsWith(@"\dev\null", StringComparison.OrdinalIgnoreCase) || f.EndsWith(@"\NUL", StringComparison.OrdinalIgnoreCase)) return true;
        string temp = Path.GetTempPath().TrimEnd('\\');
        if (f.StartsWith(temp, StringComparison.OrdinalIgnoreCase)) return true;
        return f.Equals(@"\tmp", StringComparison.OrdinalIgnoreCase) || f.Contains(@":\tmp\", StringComparison.OrdinalIgnoreCase)
            || f.StartsWith(@"\tmp\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when <paramref name="path"/> (absolute, or relative to the folder) is the folder or inside it.</summary>
    public static bool IsInside(string path, string folder)
    {
        try
        {
            string root = Path.GetFullPath(folder).TrimEnd('\\', '/');
            string p = path;
            if (Regex.IsMatch(p, @"^/[a-zA-Z]/")) p = $"{char.ToUpperInvariant(p[1])}:\\{p[3..]}";
            string full = Path.GetFullPath(p, root).TrimEnd('\\', '/');
            return full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + '/', StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }
}
