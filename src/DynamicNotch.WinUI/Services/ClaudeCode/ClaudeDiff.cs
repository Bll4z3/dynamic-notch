using System.IO;
using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

public enum DiffKind { Same, Added, Removed, Gap }

/// <summary>One row of a diff preview. <see cref="DiffKind.Gap"/> rows stand for unchanged or trimmed lines (their text says how many).</summary>
public sealed record DiffLine(DiffKind Kind, int? OldNo, int? NewNo, string Text);

/// <summary>A diff preview for the prompt card: the rows, and how many lines were added and removed.</summary>
public sealed record ClaudeDiffPreview(string? FilePath, IReadOnlyList<DiffLine> Lines, int Added, int Removed, bool NewFile);

/// <summary>
/// Line diffs for Edit, MultiEdit and Write requests. Edit diffs its old and new strings (numbered from where the old text
/// sits in the file, when it can be found); Write diffs against the file on disk, or shows every line added for a new
/// file. Long unchanged runs fold to a gap row, and very long previews are cut with a "… n more lines" row.
/// </summary>
public static class ClaudeDiff
{
    private const long MaxFileBytes = 256 * 1024;
    private const int MaxRows = 400;
    private const int Context = 3;
    /// <summary>Above this many line pairs the LCS table is too big: show the old lines removed and the new ones added.</summary>
    private const long MaxCells = 4_000_000;

    /// <summary>The preview for a request, or null when the tool doesn't edit a file.</summary>
    public static ClaudeDiffPreview? For(string toolName, JsonObject input, string? cwd)
    {
        string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
        string? path = Str(input, "file_path");
        string? full = path == null ? null : TryFull(path, cwd);
        switch (toolName)
        {
            case "Edit":
            {
                string oldText = Str(input, "old_string") ?? "", newText = Str(input, "new_string") ?? "";
                int start = StartLine(full, oldText);
                return Build(path, Diff(Split(oldText), Split(newText), start, start), newFile: false, fold: false);
            }
            case "MultiEdit":
            {
                var rows = new List<DiffLine>();
                string? existing = ReadSmall(full);
                foreach (var edit in (input["edits"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                {
                    string oldText = Str(edit, "old_string") ?? "", newText = Str(edit, "new_string") ?? "";
                    int start = existing == null ? 1 : LineOf(existing, oldText);
                    if (rows.Count > 0) rows.Add(new DiffLine(DiffKind.Gap, null, null, "⋯"));
                    rows.AddRange(Diff(Split(oldText), Split(newText), start, start));
                }
                return Build(path, rows, newFile: false, fold: false);
            }
            case "Write":
            {
                string content = Str(input, "content") ?? "";
                string? existing = ReadSmall(full);
                bool isNew = full == null || !File.Exists(full);
                var rows = existing == null
                    ? Split(content).Select((l, i) => new DiffLine(DiffKind.Added, null, i + 1, l)).ToList()
                    : Diff(Split(existing), Split(content), 1, 1);
                return Build(path, rows, newFile: isNew, fold: existing != null);
            }
            default:
                return null;
        }
    }

    private static ClaudeDiffPreview Build(string? path, List<DiffLine> rows, bool newFile, bool fold)
    {
        int added = rows.Count(r => r.Kind == DiffKind.Added), removed = rows.Count(r => r.Kind == DiffKind.Removed);
        if (fold) rows = Fold(rows);
        if (rows.Count > MaxRows)
        {
            int more = rows.Count - MaxRows;
            rows = rows.Take(MaxRows).ToList();
            rows.Add(new DiffLine(DiffKind.Gap, null, null, $"… {more} more lines"));
        }
        return new ClaudeDiffPreview(path, rows, added, removed, newFile);
    }

    /// <summary>A line diff (LCS) of two texts, numbering old lines from <paramref name="oldStart"/> and new from <paramref name="newStart"/>.</summary>
    public static List<DiffLine> Diff(IReadOnlyList<string> a, IReadOnlyList<string> b, int oldStart = 1, int newStart = 1)
    {
        // Common head and tail first: an edit usually changes a few lines in the middle.
        int head = 0;
        while (head < a.Count && head < b.Count && a[head] == b[head]) head++;
        int tail = 0;
        while (tail < a.Count - head && tail < b.Count - head && a[a.Count - 1 - tail] == b[b.Count - 1 - tail]) tail++;
        var rows = new List<DiffLine>();
        for (int i = 0; i < head; i++) rows.Add(new DiffLine(DiffKind.Same, oldStart + i, newStart + i, a[i]));

        int n = a.Count - head - tail, m = b.Count - head - tail;
        if ((long)n * m > MaxCells)
        {
            for (int i = 0; i < n; i++) rows.Add(new DiffLine(DiffKind.Removed, oldStart + head + i, null, a[head + i]));
            for (int j = 0; j < m; j++) rows.Add(new DiffLine(DiffKind.Added, null, newStart + head + j, b[head + j]));
        }
        else
        {
            var lcs = new int[n + 1, m + 1];
            for (int i = n - 1; i >= 0; i--)
                for (int j = m - 1; j >= 0; j--)
                    lcs[i, j] = a[head + i] == b[head + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            int x = 0, y = 0;
            while (x < n || y < m)
            {
                if (x < n && y < m && a[head + x] == b[head + y])
                {
                    rows.Add(new DiffLine(DiffKind.Same, oldStart + head + x, newStart + head + y, a[head + x])); x++; y++;
                }
                else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y]))
                {
                    rows.Add(new DiffLine(DiffKind.Added, null, newStart + head + y, b[head + y])); y++;
                }
                else
                {
                    rows.Add(new DiffLine(DiffKind.Removed, oldStart + head + x, null, a[head + x])); x++;
                }
            }
        }
        for (int i = 0; i < tail; i++)
        {
            int ai = a.Count - tail + i, bi = b.Count - tail + i;
            rows.Add(new DiffLine(DiffKind.Same, oldStart + ai, newStart + bi, a[ai]));
        }
        // Removed lines read better before the added lines that replace them.
        for (int i = 1; i < rows.Count; i++)
            if (rows[i].Kind == DiffKind.Removed && rows[i - 1].Kind == DiffKind.Added)
            {
                int k = i;
                while (k > 0 && rows[k - 1].Kind == DiffKind.Added) { (rows[k - 1], rows[k]) = (rows[k], rows[k - 1]); k--; }
            }
        return rows;
    }

    /// <summary>Folds unchanged runs longer than twice the context into a gap row.</summary>
    private static List<DiffLine> Fold(List<DiffLine> rows)
    {
        var result = new List<DiffLine>();
        int i = 0;
        while (i < rows.Count)
        {
            if (rows[i].Kind != DiffKind.Same) { result.Add(rows[i++]); continue; }
            int j = i;
            while (j < rows.Count && rows[j].Kind == DiffKind.Same) j++;
            int keepHead = i == 0 ? 0 : Context, keepTail = j == rows.Count ? 0 : Context;
            if (j - i > keepHead + keepTail + 1)
            {
                result.AddRange(rows.Skip(i).Take(keepHead));
                int hidden = j - i - keepHead - keepTail;
                result.Add(new DiffLine(DiffKind.Gap, null, null, $"⋯ {hidden} unchanged line{(hidden == 1 ? "" : "s")}"));
                result.AddRange(rows.Skip(j - keepTail).Take(keepTail));
            }
            else result.AddRange(rows.Skip(i).Take(j - i));
            i = j;
        }
        return result;
    }

    public static List<string> Split(string text)
    {
        if (text.Length == 0) return new List<string>();
        var lines = text.Replace("\r\n", "\n").Split('\n').ToList();
        if (lines.Count > 1 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1); // the final new line
        return lines;
    }

    private static int StartLine(string? full, string oldText)
    {
        string? existing = ReadSmall(full);
        return existing == null ? 1 : LineOf(existing, oldText);
    }

    private static int LineOf(string text, string part)
    {
        if (part.Length == 0) return 1;
        int at = text.IndexOf(part, StringComparison.Ordinal);
        if (at < 0) at = text.Replace("\r\n", "\n").IndexOf(part.Replace("\r\n", "\n"), StringComparison.Ordinal);
        if (at < 0) return 1;
        int line = 1;
        for (int i = 0; i < at && i < text.Length; i++) if (text[i] == '\n') line++;
        return line;
    }

    private static string? ReadSmall(string? full)
    {
        try
        {
            if (full == null || !File.Exists(full) || new FileInfo(full).Length > MaxFileBytes) return null;
            return File.ReadAllText(full);
        }
        catch { return null; }
    }

    private static string? TryFull(string path, string? cwd)
    {
        try { return cwd == null ? Path.GetFullPath(path) : Path.GetFullPath(path, cwd); }
        catch { return null; }
    }
}
