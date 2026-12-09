using System.Text.Json.Nodes;

namespace DynamicNotch.ClaudeCode;

/// <summary>
/// Dev tools that run without the notch window (Program.Main, before the single-instance check):
/// <list type="bullet">
/// <item><c>--claude-hooks-server [--pipe name] [--seconds N]</c>: receives hook events like the notch does and logs each
/// one with the session's state after it (claude-code.log, and the console when redirected). With <c>--pipe</c> it runs
/// beside the real notch; point a test hook at it with <c>DynamicNotch.exe --claude-hook --pipe name</c>.</item>
/// <item><c>--claude-hooks-install|--claude-hooks-uninstall|--claude-hooks-status [--claude-settings path]</c>: the
/// Settings buttons from the command line, on Claude Code's settings or on a scratch copy. The uninstaller runs
/// <c>--claude-hooks-uninstall</c> so no hook is left pointing at a deleted exe.</item>
/// </list>
/// </summary>
public static class ClaudeCodeDevHost
{
    public static void Run(string[] args)
    {
        ClaudeCodeLog.Echo = true;
        string? settingsPath = ArgAfter(args, "--claude-settings");
        if (Has(args, "--claude-hooks-install") || Has(args, "--claude-hooks-uninstall") || Has(args, "--claude-hooks-status"))
        {
            var installer = new ClaudeHookInstaller(settingsPath);
            string? error = Has(args, "--claude-hooks-install") ? installer.Install()
                          : Has(args, "--claude-hooks-uninstall") ? installer.Uninstall() : null;
            var status = installer.Status();
            ClaudeCodeLog.Info(error ?? $"{installer.SettingsPath}: {status.State} ({status.Detail})");
            Environment.ExitCode = error == null ? 0 : 1;
            return;
        }

        string pipe = ArgAfter(args, "--pipe") ?? ClaudeHookPipe.DefaultName;
        int seconds = int.TryParse(ArgAfter(args, "--seconds"), out int s) ? s : 600;
        var sessions = new ClaudeSessions(a => a());
        using var server = new ClaudeHookServer(pipe)
        {
            Handler = (e, _) =>
            {
                var after = sessions.Apply(e);
                ClaudeCodeLog.Info($"{e.Name}{(e.ToolName is { } t ? $" {t}" : "")}{(e.IsFromAgent ? $" (agent {e.AgentType})" : "")} · " +
                                   $"{ClaudeCodeLog.Short(e.SessionId)} {after.ProjectName} → {after.State}" +
                                   $"{(after.RunningAgents > 0 ? $", {after.RunningAgents} agents" : "")}");
                return Task.FromResult<JsonObject?>(null);
            },
        };
        if (server.Start() is { } startError) { ClaudeCodeLog.Error(startError); Environment.ExitCode = 1; return; }
        ClaudeCodeLog.Info($"dev server on pipe {pipe} for {seconds} s");
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        sessions.Dispose();
    }

    private static bool Has(string[] args, string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static string? ArgAfter(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
