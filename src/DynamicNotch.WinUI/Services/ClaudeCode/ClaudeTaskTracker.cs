using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DynamicNotch.ClaudeCode;

public enum ClaudeTaskStatus { Pending, Active, Done }

/// <summary>
/// One task of a session's list. <see cref="Key"/> stays the same while the task lives (its id for TaskCreate tasks, its
/// label plus how many same-named tasks come before it for whole-list sources), so the page can animate a task in, its
/// tick, and its removal.
/// </summary>
public sealed record ClaudeTaskItem(string Key, string Label, string? ActiveLabel, ClaudeTaskStatus Status);

/// <summary>
/// How far a session is through its task list: done of total, the label of the task under way, and the list itself.
/// <see cref="Items"/> is a fresh list only when something in it changed, so snapshots compare equal when nothing did.
/// </summary>
public sealed record ClaudeProgress(int Done, int Total, string? TaskLabel)
{
    /// <summary>0..1.</summary>
    public double Fraction => Total <= 0 ? 0 : Math.Clamp((double)Done / Total, 0, 1);

    public IReadOnlyList<ClaudeTaskItem> Items { get; init; } = Array.Empty<ClaudeTaskItem>();
}

/// <summary>
/// Follows one session's task list from its tool calls, whichever way Claude keeps it:
/// <list type="bullet">
/// <item><c>TodoWrite</c>: every call sends the whole list (<c>todos[]</c> with content, status, activeForm).</item>
/// <item><c>TaskCreate</c> / <c>TaskUpdate</c> and the <c>TaskCreated</c> / <c>TaskCompleted</c> hook events: one task at
/// a time, by id.</item>
/// <item>The Claude desktop app's plan list (<c>mcp__ccd_turn__update_plan</c>: items, advance, done, start) and the
/// plan-progress bars (<c>mcp__plan-progress__plan_progress</c>), best effort.</item>
/// </list>
/// The source used last wins. Not thread-safe: <see cref="ClaudeSessions"/> calls it under its lock.
/// </summary>
public sealed class ClaudeTaskTracker
{
    private enum Status { Pending, Active, Done }

    private sealed class Item(string label, string? active, Status status)
    {
        public string Label = label;
        public string? ActiveLabel = active;
        public Status Status = status;
    }

    private List<Item> _todos = new();                       // TodoWrite / update_plan / plan_progress: an ordered list
    private readonly Dictionary<string, Item> _tasks = new(); // TaskCreate / TaskUpdate: by id
    private readonly List<string> _taskOrder = new();
    private bool _tasksLast;                                  // which kind of list was touched last
    private string? _pendingSubject;                          // TaskCreate PreToolUse, waiting for its id

    private ClaudeProgress? _last;

    /// <summary>The current progress, or null when the session keeps no task list.</summary>
    public ClaudeProgress? Current
    {
        get
        {
            var items = new List<ClaudeTaskItem>();
            if (_tasksLast)
            {
                foreach (var id in _taskOrder) items.Add(ToItem("id:" + id, _tasks[id]));
            }
            else
            {
                var seen = new Dictionary<string, int>();
                foreach (var i in _todos)
                {
                    int n = seen.GetValueOrDefault(i.Label);
                    seen[i.Label] = n + 1;
                    items.Add(ToItem($"t:{i.Label}#{n}", i));
                }
            }
            if (items.Count == 0) return _last = null;
            if (_last is { } last && last.Items.SequenceEqual(items)) return last;
            int done = items.Count(i => i.Status == ClaudeTaskStatus.Done);
            var active = items.FirstOrDefault(i => i.Status == ClaudeTaskStatus.Active);
            string? label = active is null ? null : active.ActiveLabel ?? active.Label;
            return _last = new ClaudeProgress(done, items.Count, label) { Items = items };
        }
    }

    private static ClaudeTaskItem ToItem(string key, Item i) => new(key, i.Label, i.ActiveLabel, i.Status switch
    {
        Status.Done => ClaudeTaskStatus.Done,
        Status.Active => ClaudeTaskStatus.Active,
        _ => ClaudeTaskStatus.Pending,
    });

    /// <summary>True when the event is one this tracker reads (its tool call shouldn't become the stage text).</summary>
    public static bool IsTaskTool(string? tool) => tool is "TodoWrite" or "TaskCreate" or "TaskUpdate" or "TaskList" or "TaskGet"
        or "mcp__ccd_turn__update_plan" or "mcp__plan-progress__plan_progress";

    /// <summary>Takes in one event. Returns true when the progress may have changed.</summary>
    public bool Apply(ClaudeHookEvent e)
    {
        switch (e.Name)
        {
            case "UserPromptSubmit":
                // A finished list is over; an unfinished one carries on into the next prompt.
                if (Current is { } p && p.Done >= p.Total) { Clear(); return true; }
                return false;
            case "TaskCreated":
                if (Str(e.Raw, "task_id") is { } createdId) { Upsert(createdId, Str(e.Raw, "task_subject"), null, Status.Pending); return true; }
                return false;
            case "TaskCompleted":
                if (Str(e.Raw, "task_id") is { } doneId) { Upsert(doneId, Str(e.Raw, "task_subject"), null, Status.Done); return true; }
                return false;
            case "PreToolUse":
            case "PostToolUse":
                break;
            default:
                return false;
        }
        if (e.IsFromAgent) return false; // a subagent's own list isn't the session's progress
        var input = e.Obj("tool_input");
        bool pre = e.Name == "PreToolUse";
        switch (e.ToolName)
        {
            case "TodoWrite" when pre && input is not null && input["todos"] is JsonArray todos:
                _todos = todos.OfType<JsonObject>()
                    .Select(t => new Item(Str(t, "content") ?? "", Str(t, "activeForm"), ParseStatus(Str(t, "status"))))
                    .Where(i => i.Label.Length > 0).ToList();
                _tasksLast = false;
                return true;
            case "TaskCreate" when input is not null:
                if (pre) { _pendingSubject = Str(input, "activeForm") ?? Str(input, "subject"); return false; }
                if (TaskIdFrom(e.Raw["tool_response"]) is { } newId)
                {
                    Upsert(newId, Str(input, "subject"), Str(input, "activeForm"), Status.Pending);
                    _pendingSubject = null;
                    return true;
                }
                return false;
            case "TaskUpdate" when pre && input is not null && Str(input, "taskId") is { } id:
                if (Str(input, "status") == "deleted")
                {
                    if (_tasks.Remove(id)) _taskOrder.Remove(id);
                    _tasksLast = true;
                    return true;
                }
                Upsert(id, Str(input, "subject"), Str(input, "activeForm"),
                    Str(input, "status") is { } st ? ParseStatus(st) : null);
                return true;
            case "mcp__ccd_turn__update_plan" when pre && input is not null:
                return ApplyPlan(input);
            case "mcp__plan-progress__plan_progress" when pre && input is not null:
                return ApplyBars(input);
        }
        return false;
    }

    private void Clear()
    {
        _todos.Clear();
        _tasks.Clear();
        _taskOrder.Clear();
        _tasksLast = false;
    }

    private void Upsert(string id, string? subject, string? active, Status? status)
    {
        if (!_tasks.TryGetValue(id, out var item))
        {
            item = new Item(subject ?? _pendingSubject ?? $"Task {id}", active, Status.Pending);
            _tasks[id] = item;
            _taskOrder.Add(id);
        }
        if (!string.IsNullOrEmpty(subject)) item.Label = subject;
        if (!string.IsNullOrEmpty(active)) item.ActiveLabel = active;
        if (status is { } s) item.Status = s;
        _tasksLast = true;
    }

    // update_plan: {items:[{content,status}]} replaces the list; {advance:true} completes the active step and starts the
    // next pending one; {done:[1-based], start:n} moves out of order.
    private bool ApplyPlan(JsonObject input)
    {
        bool changed = false;
        if (input["items"] is JsonArray items)
        {
            _todos = items.OfType<JsonObject>()
                .Select(t => new Item(Str(t, "content") ?? "", null, ParseStatus(Str(t, "status"))))
                .Where(i => i.Label.Length > 0).ToList();
            changed = true;
        }
        if (input["advance"] is JsonValue adv && adv.TryGetValue(out bool advance) && advance)
        {
            int at = _todos.FindIndex(i => i.Status == Status.Active);
            if (at >= 0) _todos[at].Status = Status.Done;
            int next = _todos.FindIndex(i => i.Status == Status.Pending);
            if (next >= 0) _todos[next].Status = Status.Active;
            changed = true;
        }
        if (input["done"] is JsonArray done)
        {
            foreach (var n in done.OfType<JsonValue>())
                if (n.TryGetValue(out int k) && k >= 1 && k <= _todos.Count) _todos[k - 1].Status = Status.Done;
            changed = true;
        }
        if (input["start"] is JsonValue sv && sv.TryGetValue(out int start) && start >= 1 && start <= _todos.Count)
        {
            foreach (var i in _todos) if (i.Status == Status.Active) i.Status = Status.Pending;
            _todos[start - 1].Status = Status.Active;
            changed = true;
        }
        if (changed) _tasksLast = false;
        return changed;
    }

    // plan_progress: {stages:[{title, steps:[{title,status?}]}]} (or kind "todo" with a flat steps list) creates the bar;
    // {next:true} finishes the active step; {done:[titles], active:"title"} moves it.
    private bool ApplyBars(JsonObject input)
    {
        bool changed = false;
        JsonArray? steps = null;
        if (input["stages"] is JsonArray stages)
        {
            steps = new JsonArray();
            foreach (var stage in stages.OfType<JsonObject>())
            {
                if (stage["steps"] is JsonArray inner) foreach (var st in inner) steps.Add(st?.DeepClone());
                else steps.Add(stage.DeepClone()); // a stage given as a step
            }
        }
        else if (input["steps"] is JsonArray flat) steps = flat;
        if (steps is not null)
        {
            var old = _todos.ToDictionary(i => i.Label, i => i.Status);
            _todos = steps.Select(s => s switch
            {
                JsonObject o => new Item(Str(o, "title") ?? "", null,
                    Str(o, "status") is { } st ? ParseStatus(st) : old.GetValueOrDefault(Str(o, "title") ?? "", Status.Pending)),
                JsonValue v when v.TryGetValue(out string? t) => new Item(t ?? "", null, old.GetValueOrDefault(t ?? "", Status.Pending)),
                _ => new Item("", null, Status.Pending),
            }).Where(i => i.Label.Length > 0).ToList();
            if (_todos.Count > 0 && !_todos.Any(i => i.Status == Status.Active))
            {
                int first = _todos.FindIndex(i => i.Status == Status.Pending);
                if (first >= 0) _todos[first].Status = Status.Active; // "the first open step becomes active"
            }
            changed = true;
        }
        if (input["next"] is JsonValue nv && nv.TryGetValue(out bool next) && next)
        {
            int at = _todos.FindIndex(i => i.Status == Status.Active);
            if (at >= 0) _todos[at].Status = Status.Done;
            int open = _todos.FindIndex(i => i.Status == Status.Pending);
            if (open >= 0) _todos[open].Status = Status.Active;
            changed = true;
        }
        if (input["done"] is JsonArray done)
        {
            foreach (var t in done.OfType<JsonValue>())
                if (t.TryGetValue(out string? title)) foreach (var i in _todos.Where(i => i.Label == title)) i.Status = Status.Done;
            changed = true;
        }
        if (Str(input, "active") is { } active)
        {
            foreach (var i in _todos) if (i.Status == Status.Active) i.Status = Status.Pending;
            foreach (var i in _todos.Where(i => i.Label == active)) i.Status = Status.Active;
            changed = true;
        }
        if (changed) _tasksLast = false;
        return changed;
    }

    private static Status ParseStatus(string? s) => s?.ToLowerInvariant() switch
    {
        "completed" or "complete" or "done" => Status.Done,
        "in_progress" or "in-progress" or "active" or "running" => Status.Active,
        _ => Status.Pending,
    };

    private static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s) ? s.Trim()
        : o[key] is JsonValue n && n.TryGetValue(out long l) ? l.ToString() : null;

    // TaskCreate's response names the new task's id: {"task":{"id":"3",...}}, {"id":3}, or text like "Task #3 created".
    private static string? TaskIdFrom(JsonNode? response)
    {
        switch (response)
        {
            case JsonObject o:
                if (Str(o, "taskId") is { } a) return a;
                if (Str(o, "id") is { } b) return b;
                if (o["task"] is JsonObject task && Str(task, "id") is { } c) return c;
                foreach (var (_, v) in o) if (TaskIdFrom(v) is { } d) return d;
                return null;
            case JsonArray arr:
                foreach (var v in arr) if (TaskIdFrom(v) is { } d) return d;
                return null;
            case JsonValue v when v.TryGetValue(out string? text) && text is not null:
                var m = Regex.Match(text, @"#(\d+)");
                return m.Success ? m.Groups[1].Value : null;
            default:
                return null;
        }
    }
}
