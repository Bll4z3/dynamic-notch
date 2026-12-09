using System.Text.Json.Nodes;
using DynamicNotch.Services;

namespace DynamicNotch.ClaudeCode;

public enum ClaudeCodeState { Off, Running, Failed }

/// <summary>
/// The notch's Claude Code integration: receives hook events while it is switched on (Settings ▸ Claude Code), keeps the
/// sessions they describe (<see cref="Sessions"/>) and raises <see cref="EventReceived"/> for the features built on
/// them. Most events are answered with "no opinion", so Claude Code behaves exactly as without the notch; the exceptions
/// are PostToolBatch (the Stop button, <see cref="AnswerFor"/>) and PermissionRequest, which waits in
/// <see cref="Permissions"/> for Allow / Deny from the notch's prompt card (no decision when its countdown runs out, and
/// Claude Code's own prompt carries on). The hooks themselves live in Claude Code's settings and are added or removed
/// from Settings (<see cref="Installer"/>).
/// </summary>
public sealed class ClaudeCodeService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly ClaudeHookServer _server;

    public ClaudeCodeService(SettingsService settings, string? pipe = null)
    {
        _settings = settings;
        _server = new ClaudeHookServer(pipe) { Handler = HandleAsync };
        Sessions = new ClaudeSessions(a => Ui.Post(a));
        Permissions = new ClaudePermissions(a => Ui.Post(a));
        Installer = new ClaudeHookInstaller();
        settings.Changed += Sync;
        Sync();
    }

    public ClaudeSessions Sessions { get; }
    /// <summary>Permission requests waiting in the notch (Phase 4).</summary>
    public ClaudePermissions Permissions { get; }
    public ClaudeHookInstaller Installer { get; }

    public ClaudeCodeState State { get; private set; }
    public string? Error { get; private set; }

    /// <summary>Raised on the UI thread when the state changes (on, off, failed).</summary>
    public event Action? Changed;

    /// <summary>Every hook event, raised on the UI thread after the sessions took it in.</summary>
    public event Action<ClaudeHookEvent>? EventReceived;

    public void Retry()
    {
        _server.Stop();
        State = ClaudeCodeState.Off;
        Sync();
    }

    private void Sync()
    {
        bool want = _settings.Current.ClaudeCodeEnabled;
        if (want && State != ClaudeCodeState.Running)
        {
            if (State == ClaudeCodeState.Failed) return; // Retry starts it again
            Error = _server.Start();
            State = Error == null ? ClaudeCodeState.Running : ClaudeCodeState.Failed;
            if (Error != null) ClaudeCodeLog.Warn(Error);
            Changed?.Invoke();
        }
        else if (!want && State != ClaudeCodeState.Off)
        {
            _server.Stop();
            State = ClaudeCodeState.Off;
            Error = null;
            Changed?.Invoke();
        }
    }

    private async Task<JsonObject?> HandleAsync(ClaudeHookEvent e, CancellationToken ct)
    {
        var s = Sessions.Apply(e);
        if (e.Name == "SessionEnd") Permissions.DropSession(e.SessionId);
        var answer = AnswerFor(Sessions, e, _settings.Current.ClaudeStopEnabled);
        ClaudeCodeLog.Info($"{e.Name}{(e.ToolName is { } t ? $" {t}" : "")}{(e.IsFromAgent ? " (agent)" : "")} · {ClaudeCodeLog.Short(e.SessionId)} {s.ProjectName} → {s.State}{(answer is null ? "" : " · stop sent")}");
        Ui.Post(() => EventReceived?.Invoke(e));
        // A question (AskUserQuestion fires PermissionRequest too) waits for the hook's whole window: reading and typing take longer.
        bool question = e.ToolName == "AskUserQuestion";
        if (e.Name == "PermissionRequest" && (question ? _settings.Current.ClaudeQuestionsEnabled : _settings.Current.ClaudePromptsEnabled))
        {
            var c = _settings.Current;
            var timeout = TimeSpan.FromSeconds(question ? QuestionSeconds : c.ClaudePromptTimeoutSeconds);
            var choice = await Permissions.Ask(e, s, timeout, c.ClaudeRuleDestination, ct).ConfigureAwait(false);
            // The tool and the decision only: never the command or the file.
            ClaudeCodeLog.Info($"permission {e.ToolName} · {ClaudeCodeLog.Short(e.SessionId)} → {(ct.IsCancellationRequested ? "gone (answered elsewhere)" : choice.Choice.ToString())}");
            if (choice.Choice != ClaudePermissionChoice.None && !e.IsFromAgent) Sessions.PermissionAnswered(e.SessionId);
            return ClaudePermissions.AnswerJson(choice, e.ToolName, e.Obj("tool_input"));
        }
        return answer;
    }

    /// <summary>How long a question waits in the notch: the hook's whole window, less a margin.</summary>
    public const int QuestionSeconds = ClaudeHookInstaller.PermissionTimeout - 10;

    /// <summary>
    /// What the notch says back to a hook. Only PostToolBatch (the one synchronous hook besides SessionEnd) gets an
    /// answer, and only when the Stop button asked for this session: <c>continue: false</c> ends the turn before
    /// Claude's next model call. Everything else is "no opinion".
    /// </summary>
    public static JsonObject? AnswerFor(ClaudeSessions sessions, ClaudeHookEvent e, bool stopEnabled = true)
    {
        if (e.Name != "PostToolBatch" || e.IsFromAgent || !stopEnabled || !sessions.TakeStop(e.SessionId, e.StartedAt)) return null;
        return new JsonObject { ["continue"] = false, ["stopReason"] = "Stopped from Dynamic Notch" };
    }

    public void Dispose()
    {
        _settings.Changed -= Sync;
        _server.Dispose();
        Sessions.Dispose();
    }
}
