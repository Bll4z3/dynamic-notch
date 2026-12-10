using System.IO;
using System.Text;
using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>How full a session's context window is, from the last reply's token usage.</summary>
public sealed record ClaudeContextInfo(long Tokens, long WindowSize, DateTime At)
{
    /// <summary>0..1.</summary>
    public double Fraction => WindowSize <= 0 ? 0 : Math.Clamp((double)Tokens / WindowSize, 0, 1);

    /// <summary>Close enough to the limit that Claude Code will compact soon.</summary>
    public bool CompactSoon => Fraction >= ClaudeContextReader.CompactSoonAt;
}

/// <summary>
/// Reads a session's context use from its transcript (the JSONL file hook events name in <c>transcript_path</c>): the
/// last main-conversation assistant line's <c>message.usage</c>, where input + cache reads + cache writes is what the
/// context holds. Only the file's tail is read, and only token counts are kept: never any text from it.
/// </summary>
public static class ClaudeContextReader
{
    /// <summary>The share of the window at which the meter warns that compaction is near.</summary>
    public const double CompactSoonAt = 0.8;
    private const int TailBytes = 256 * 1024;

    /// <summary>The window for a model: 1M for the "[1m]" variants, else 200k, grown to 1M if use already went past it.</summary>
    public static long WindowFor(string? model, long tokens)
    {
        long size = model is not null && model.Contains("[1m]", StringComparison.OrdinalIgnoreCase) ? 1_000_000 : 200_000;
        return tokens > size ? 1_000_000 : size;
    }

    /// <summary>What one read of a transcript's tail gives: context tokens, the chat's name (if the tail holds it), the file's length.</summary>
    public readonly record struct TailInfo(long? Tokens, string? Title, long Length);

    /// <summary>The context tokens from the transcript's last assistant reply, or null if none can be read.</summary>
    public static long? ReadTokens(string path) => ReadTail(path)?.Tokens;

    /// <summary>Reads the transcript's tail: tokens and the latest chat name. Null if the file can't be read.</summary>
    public static TailInfo? ReadTail(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = fs.Length;
            long start = Math.Max(0, length - TailBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[length - start];
            int read = 0;
            while (read < buffer.Length)
            {
                int n = fs.Read(buffer, read, buffer.Length - read);
                if (n == 0) break;
                read += n;
            }
            string text = Encoding.UTF8.GetString(buffer, 0, read);
            return new TailInfo(TokensFromTail(text), TitleFromText(text), length);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The chat's name from the whole transcript (its last <c>custom-title</c> line), for when the tail doesn't hold one.
    /// Streams the file line by line and parses only the title lines.
    /// </summary>
    public static string? ReadTitle(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            string? title = null;
            while (reader.ReadLine() is { } line)
                if (line.Contains(TitleMark, StringComparison.Ordinal) && TitleOf(line) is { } t) title = t;
            return title;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // Claude Code writes the chat's name (set by /rename, the desktop app's rename, or its own auto name) as
    // {"type":"custom-title","customTitle":"…","sessionId":"…"}, again on every rename and now and then as the chat goes
    // on; the last one is the current name.
    private const string TitleMark = "\"custom-title\"";

    /// <summary>The last chat name in JSONL text, or null.</summary>
    public static string? TitleFromText(string text)
    {
        int at = text.LastIndexOf(TitleMark, StringComparison.Ordinal);
        while (at >= 0)
        {
            int start = text.LastIndexOf('\n', at) + 1;
            int end = text.IndexOf('\n', at);
            if (TitleOf(text[start..(end < 0 ? text.Length : end)]) is { } t) return t;
            at = start > 1 ? text.LastIndexOf(TitleMark, start - 1, StringComparison.Ordinal) : -1;
        }
        return null;
    }

    private static string? TitleOf(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o || o["type"]?.GetValue<string>() != "custom-title") return null;
            return o["customTitle"] is JsonValue v && v.TryGetValue(out string? t) && !string.IsNullOrWhiteSpace(t) ? t.Trim() : null;
        }
        catch (System.Text.Json.JsonException) { return null; } // a line cut at the start of the tail
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>Scans JSONL text from the end for the last main-conversation assistant line with usage.</summary>
    public static long? TokensFromTail(string text)
    {
        var lines = text.Split('\n');
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            string line = lines[i];
            if (!line.Contains("\"assistant\"", StringComparison.Ordinal) || !line.Contains("\"usage\"", StringComparison.Ordinal)) continue;
            JsonObject? o;
            try { o = JsonNode.Parse(line) as JsonObject; }
            catch (System.Text.Json.JsonException) { continue; } // the first line of the tail is usually cut
            if (o is null || o["type"]?.GetValue<string>() != "assistant") continue;
            if (o["isSidechain"] is JsonValue side && side.TryGetValue(out bool isSide) && isSide) continue;
            if (o["message"]?["usage"] is not JsonObject u) continue;
            long Num(string key) => u[key] is JsonValue v && v.TryGetValue(out long n) ? n : 0;
            long total = Num("input_tokens") + Num("cache_read_input_tokens") + Num("cache_creation_input_tokens");
            if (total > 0) return total;
        }
        return null;
    }
}
