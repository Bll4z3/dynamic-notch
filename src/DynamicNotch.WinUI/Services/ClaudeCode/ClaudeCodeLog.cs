using System.IO;
using System.Text;
using DynamicNotch.Services;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// The Claude Code integration's log: debug output plus %LocalAppData%\DynamicNotch\logs\claude-code.log, rolled at
/// 1 MB with one old file kept. Only event names, short session ids, tool names and states go in: never prompts,
/// messages, commands or file contents.
/// </summary>
public static class ClaudeCodeLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();

    public static string Folder { get; } = Path.Combine(SettingsService.DataFolder, "logs");
    public static string FilePath { get; } = Path.Combine(Folder, "claude-code.log");

    /// <summary>Also echo every line to the console (the headless dev server).</summary>
    public static bool Echo { get; set; }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    /// <summary>The first 8 characters of a session id, enough to tell sessions apart in the log.</summary>
    public static string Short(string? id) => string.IsNullOrEmpty(id) ? "-" : id.Length <= 8 ? id : id[..8];

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {message}";
        System.Diagnostics.Debug.WriteLine("[ClaudeCode] " + line);
        if (Echo) Console.WriteLine(line);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes) File.Move(FilePath, Path.Combine(Folder, "claude-code.1.log"), overwrite: true);
                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { /* logging must never break the integration */ }
        }
    }
}
