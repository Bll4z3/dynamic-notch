using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>One option of an AskUserQuestion question: its label, what it means, and an optional preview.</summary>
public sealed record ClaudeQuestionOption(string Label, string? Description, string? Preview);

/// <summary>
/// One question Claude asks with AskUserQuestion: the text, the short header chip, its options and whether several may be
/// picked. Claude Code adds "type your own answer" itself; the notch does the same.
/// </summary>
public sealed record ClaudeQuestion(string Text, string? Header, IReadOnlyList<ClaudeQuestionOption> Options, bool MultiSelect)
{
    /// <summary>The questions of an AskUserQuestion call (empty when the input has none it can read).</summary>
    public static IReadOnlyList<ClaudeQuestion> Parse(JsonObject? input)
    {
        var list = new List<ClaudeQuestion>();
        if (input?["questions"] is not JsonArray questions) return list;
        foreach (var q in questions.OfType<JsonObject>())
        {
            string? text = Str(q, "question");
            if (string.IsNullOrWhiteSpace(text)) continue;
            var options = (q["options"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(o => new ClaudeQuestionOption(Str(o, "label") ?? "", Str(o, "description"), Str(o, "preview")))
                .Where(o => o.Label.Length > 0)
                .ToList();
            list.Add(new ClaudeQuestion(text, Str(q, "header"), options, q["multiSelect"] is JsonValue v && v.TryGetValue(out bool m) && m));
        }
        return list;
    }

    /// <summary>
    /// The answer to one question as Claude Code takes it: the chosen label, several labels joined with ", ", or the
    /// person's own text (after any ticked labels in a multi-select). Null when nothing was picked or typed.
    /// </summary>
    public string? AnswerText(IEnumerable<string> picked, string? ownText)
    {
        var labels = Options.Select(o => o.Label).Where(picked.Contains).ToList(); // in the options' order
        string own = (ownText ?? "").Trim();
        if (!MultiSelect) return own.Length > 0 ? own : labels.FirstOrDefault();
        if (own.Length > 0) labels.Add(own);
        return labels.Count > 0 ? string.Join(", ", labels) : null;
    }

    /// <summary>
    /// The <c>updatedInput</c> that answers an AskUserQuestion call: the original input (its <c>questions</c> passed
    /// through untouched, as Claude Code requires) with <c>answers</c> mapping each question's text to its answer.
    /// </summary>
    public static JsonObject UpdatedInput(JsonObject originalInput, IReadOnlyDictionary<string, string> answers)
    {
        var input = (JsonObject)originalInput.DeepClone();
        var map = new JsonObject();
        foreach (var (question, answer) in answers) map[question] = answer;
        input["answers"] = map;
        return input;
    }

    private static string? Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
}
