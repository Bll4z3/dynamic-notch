using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using DynamicNotch.Services;

namespace DynamicNotch.NotchLink;

/// <summary>
/// Notch Link's log: debug output plus a rolling file, %LocalAppData%\DynamicNotch\logs\notch-link.log. The file rolls
/// at 1 MB and three old ones are kept (notch-link.1.log is the newest old one). Secrets (tokens, pairing codes) are
/// replaced with "***" before anything is written; see <see cref="Redact"/>.
/// </summary>
public static class NotchLinkLog
{
    private const long MaxBytes = 1024 * 1024;
    private const int KeepOld = 3;
    private static readonly object Gate = new();

    public static string Folder { get; } = Path.Combine(SettingsService.DataFolder, "logs");
    public static string FilePath { get; } = Path.Combine(Folder, "notch-link.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERROR", ex == null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level,-5} {message}";
        System.Diagnostics.Debug.WriteLine("[NotchLink] " + line);
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes) Roll();
                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch { /* logging must never break the server */ }
        }
    }

    private static void Roll()
    {
        string Old(int n) => Path.Combine(Folder, $"notch-link.{n}.log");
        if (File.Exists(Old(KeepOld))) File.Delete(Old(KeepOld));
        for (int n = KeepOld - 1; n >= 1; n--)
            if (File.Exists(Old(n))) File.Move(Old(n), Old(n + 1));
        File.Move(FilePath, Old(1));
    }

    // Accents and emoji stay readable in the log (it is never shown in a web page).
    private static readonly System.Text.Json.JsonSerializerOptions Readable =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly HashSet<string> SecretKeys = new(StringComparer.OrdinalIgnoreCase) { "token", "code", "authorization" };
    /// <summary>Bulky fields shown as their length only (a file_offer's base64 preview).</summary>
    private static readonly HashSet<string> BulkyKeys = new(StringComparer.OrdinalIgnoreCase) { "thumb" };

    /// <summary>The frame as one line, with secret fields masked. Falls back to a short note if it isn't JSON.</summary>
    public static string Redact(string json)
    {
        try
        {
            var node = JsonNode.Parse(json);
            if (node == null) return "(empty)";
            Mask(node);
            var text = node.ToJsonString(Readable);
            return text.Length > 2000 ? text[..2000] + "… (truncated)" : text;
        }
        catch { return $"(not JSON, {json.Length} chars)"; }
    }

    private static void Mask(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(p => p.Key).ToList())
            {
                if (SecretKeys.Contains(key) && obj[key] is JsonValue) obj[key] = "***";
                else if (BulkyKeys.Contains(key) && obj[key] is JsonValue v) obj[key] = $"({v.ToString().Length} chars)";
                else if (obj[key] is { } child) Mask(child);
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var child in arr) if (child != null) Mask(child);
        }
    }
}
