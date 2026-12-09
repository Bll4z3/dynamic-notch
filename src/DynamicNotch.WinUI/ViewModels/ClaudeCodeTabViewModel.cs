using System.Diagnostics;
using DynamicNotch.ClaudeCode;
using DynamicNotch.Services;

namespace DynamicNotch.ViewModels;

/// <summary>
/// "Claude Code" settings tab: the on/off switch with the receiver's status, the hooks in Claude Code's settings
/// (install, update, remove) and the sessions the notch knows about right now.
/// </summary>
public sealed class ClaudeCodeTabViewModel : ObservableObject
{
    private readonly SettingsService _settings;
    private readonly ClaudeCodeService _claude;
    private HookInstallStatus _hooks = new(HookInstallState.NotInstalled, "");
    private bool _busy;

    public ClaudeCodeTabViewModel(SettingsService settings, ClaudeCodeService claude)
    {
        _settings = settings;
        _claude = claude;
        claude.Changed += () => { foreach (var n in new[] { nameof(Enabled), nameof(StatusText), nameof(StatusKind), nameof(CanRetry) }) OnPropertyChanged(n); };
        claude.Sessions.Changed += () => { OnPropertyChanged(nameof(Sessions)); OnPropertyChanged(nameof(StatusText)); };
        RefreshHooks();
    }

    public bool Enabled
    {
        get => _settings.Current.ClaudeCodeEnabled;
        set
        {
            if (value == Enabled) return;
            _settings.Update(s => s.ClaudeCodeEnabled = value);
            OnPropertyChanged();
        }
    }

    public string StatusText => _claude.State switch
    {
        ClaudeCodeState.Off => "Off",
        ClaudeCodeState.Failed => _claude.Error ?? "Couldn't start",
        _ => _claude.Sessions.OpenCount switch
        {
            0 => "Listening · no Claude Code session yet",
            1 => "Listening · 1 session",
            int n => $"Listening · {n} sessions",
        },
    };

    /// <summary>1 running, 0 off, -1 failed.</summary>
    public int StatusKind => _claude.State switch { ClaudeCodeState.Running => 1, ClaudeCodeState.Failed => -1, _ => 0 };
    public bool CanRetry => _claude.State == ClaudeCodeState.Failed;
    public void Retry() => _claude.Retry();

    // ---- Hooks ----
    public string SettingsPath => _claude.Installer.SettingsPath;
    public HookInstallState HookState => _hooks.State;
    public string HookText => _hooks.State switch
    {
        HookInstallState.Installed => "Hooks installed",
        HookInstallState.NotInstalled => "Hooks not installed",
        HookInstallState.NeedsUpdate => _hooks.Detail,
        _ => _hooks.Detail,
    };
    /// <summary>1 installed, 0 not installed, -1 needs attention.</summary>
    public int HookKind => _hooks.State switch { HookInstallState.Installed => 1, HookInstallState.NotInstalled => 0, _ => -1 };
    public bool CanInstall => !_busy && _hooks.State is HookInstallState.NotInstalled or HookInstallState.NeedsUpdate;
    public string InstallLabel => _hooks.State == HookInstallState.NeedsUpdate ? "Update hooks" : "Install hooks";
    public bool CanRemove => !_busy && _hooks.State is HookInstallState.Installed or HookInstallState.NeedsUpdate;

    private string _message = "";
    /// <summary>The outcome of the last Install / Remove ("" when there is nothing to say).</summary>
    public string Message { get => _message; private set => Set(ref _message, value); }
    private int _messageKind;
    public int MessageKind { get => _messageKind; private set => Set(ref _messageKind, value); }

    public void RefreshHooks()
    {
        _hooks = _claude.Installer.Status();
        foreach (var n in new[] { nameof(HookState), nameof(HookText), nameof(HookKind), nameof(CanInstall), nameof(InstallLabel), nameof(CanRemove) }) OnPropertyChanged(n);
    }

    public Task InstallAsync() => ChangeAsync(() => _claude.Installer.Install(),
        "Done. Claude Code sessions started from now on report to the notch; open sessions pick it up on their next prompt.");

    public Task RemoveAsync() => ChangeAsync(() => _claude.Installer.Uninstall(), "Removed. Claude Code no longer runs the notch's hooks.");

    private async Task ChangeAsync(Func<string?> change, string done)
    {
        if (_busy) return;
        _busy = true;
        RefreshHooks();
        string? error = await Task.Run(change);
        _busy = false;
        Message = error ?? done;
        MessageKind = error == null ? 1 : -1;
        RefreshHooks();
    }

    public void OpenBackups()
    {
        try
        {
            System.IO.Directory.CreateDirectory(ClaudeHookInstaller.BackupFolder);
            Process.Start(new ProcessStartInfo(ClaudeHookInstaller.BackupFolder) { UseShellExecute = true });
        }
        catch { /* no Explorer */ }
    }

    public void OpenLogFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(ClaudeCodeLog.Folder);
            Process.Start(new ProcessStartInfo(ClaudeCodeLog.Folder) { UseShellExecute = true });
        }
        catch { /* no Explorer */ }
    }

    // ---- Sessions ----
    public IReadOnlyList<ClaudeSessionInfo> Sessions => _claude.Sessions.All;

    public static string StateText(ClaudeSessionInfo s) => s.State switch
    {
        ClaudeSessionState.Idle => "Waiting for a prompt",
        ClaudeSessionState.Working => s.CurrentTool is { } t ? $"Working · {ToolWord(t)}" : "Working",
        ClaudeSessionState.NeedsPermission => "Needs your permission",
        ClaudeSessionState.NeedsInput => "Waiting for your answer",
        ClaudeSessionState.Compacting => "Compacting the conversation",
        ClaudeSessionState.Finished => "Finished",
        ClaudeSessionState.Failed => "Stopped on an error",
        _ => "Closed",
    } + (s.RunningAgents switch { 0 => "", 1 => " · 1 agent", int n => $" · {n} agents" });

    /// <summary>1 good (finished), -1 needs the person or failed, 0 otherwise.</summary>
    public static int StateKind(ClaudeSessionInfo s) => s.State switch
    {
        ClaudeSessionState.Finished => 1,
        ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput or ClaudeSessionState.Failed => -1,
        _ => 0,
    };

    /// <summary>"plan_progress" for "mcp__plan-progress__plan_progress"; other tool names as they are.</summary>
    public static string ToolWord(string tool)
    {
        int i = tool.StartsWith("mcp__", StringComparison.Ordinal) ? tool.LastIndexOf("__", StringComparison.Ordinal) : -1;
        return i > 4 ? tool[(i + 2)..] : tool;
    }

    public static string Ago(DateTime utc)
    {
        var d = DateTime.UtcNow - utc;
        if (d.TotalSeconds < 45) return "just now";
        if (d.TotalMinutes < 60) return $"{(int)Math.Max(1, Math.Round(d.TotalMinutes))} min ago";
        return d.TotalHours < 24 ? $"{(int)d.TotalHours} h ago" : utc.ToLocalTime().ToString("g");
    }
}
