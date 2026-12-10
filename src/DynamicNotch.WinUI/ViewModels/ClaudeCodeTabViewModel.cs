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

    // ---- In the closed notch ----
    public bool ProgressEnabled
    {
        get => _settings.Current.ClaudeProgressEnabled;
        set
        {
            if (value == ProgressEnabled) return;
            _settings.Update(s => s.ClaudeProgressEnabled = value);
            OnPropertyChanged();
        }
    }

    /// <summary>"claude", "balanced" or "content".</summary>
    public string Priority
    {
        get => _settings.Current.ClaudeClosedPriority;
        set
        {
            if (value == Priority) return;
            _settings.Update(s => s.ClaudeClosedPriority = value);
            OnPropertyChanged();
        }
    }

    /// <summary>Animation intensity: "subtle", "standard" or "expressive".</summary>
    public string Intensity
    {
        get => _settings.Current.ClaudeAnimationIntensity;
        set
        {
            if (value == Intensity) return;
            _settings.Update(s => s.ClaudeAnimationIntensity = value);
            OnPropertyChanged();
        }
    }

    public static string IntensityText(string id) => id switch
    {
        "subtle" => "Smooth and quiet: the same motion without overshoot, glows, particles or hover lift.",
        "expressive" => "A little more bounce and glow, and a bigger burst when a task finishes.",
        _ => "Springy, layered motion with soft glows and a small celebration when a task finishes.",
    };

    public bool ShimmerEnabled
    {
        get => _settings.Current.ClaudeShimmerEnabled;
        set
        {
            if (value == ShimmerEnabled) return;
            _settings.Update(s => s.ClaudeShimmerEnabled = value);
            OnPropertyChanged();
        }
    }

    public bool CompletionMoment
    {
        get => _settings.Current.ClaudeCompletionMoment;
        set
        {
            if (value == CompletionMoment) return;
            _settings.Update(s => s.ClaudeCompletionMoment = value);
            OnPropertyChanged();
        }
    }

    public bool StopEnabled
    {
        get => _settings.Current.ClaudeStopEnabled;
        set
        {
            if (value == StopEnabled) return;
            _settings.Update(s => s.ClaudeStopEnabled = value);
            OnPropertyChanged();
        }
    }

    // ---- Mascots (the Claude page's Agents panel) ----
    public bool MascotsEnabled
    {
        get => _settings.Current.ClaudeMascotsEnabled;
        set { if (value == MascotsEnabled) return; _settings.Update(s => s.ClaudeMascotsEnabled = value); OnPropertyChanged(); }
    }

    /// <summary>"small", "normal" or "large".</summary>
    public string MascotSize
    {
        get => _settings.Current.ClaudeMascotSize;
        set { if (value == MascotSize) return; _settings.Update(s => s.ClaudeMascotSize = value); OnPropertyChanged(); }
    }

    /// <summary>"slow", "normal" or "fast".</summary>
    public string OrbitSpeed
    {
        get => _settings.Current.ClaudeOrbitSpeed;
        set { if (value == OrbitSpeed) return; _settings.Update(s => s.ClaudeOrbitSpeed = value); OnPropertyChanged(); }
    }

    public bool OrbitMotion
    {
        get => _settings.Current.ClaudeOrbitMotion;
        set { if (value == OrbitMotion) return; _settings.Update(s => s.ClaudeOrbitMotion = value); OnPropertyChanged(); }
    }

    public bool ScrollingTags
    {
        get => _settings.Current.ClaudeScrollingTags;
        set { if (value == ScrollingTags) return; _settings.Update(s => s.ClaudeScrollingTags = value); OnPropertyChanged(); }
    }

    public int SleepMinutes
    {
        get => _settings.Current.ClaudeMascotSleepMinutes;
        set { value = Math.Clamp(value, 1, 60); if (value == SleepMinutes) return; _settings.Update(s => s.ClaudeMascotSleepMinutes = value); OnPropertyChanged(); }
    }

    /// <summary>Role overrides (agent name → role), in the order they were added.</summary>
    public IReadOnlyList<(string Name, string Role)> RoleOverrides =>
        _settings.Current.ClaudeMascotRoles.Select(p => (p.Key, p.Value)).ToList();

    /// <summary>Replaces the role overrides (empty names are dropped; a later duplicate wins).</summary>
    public void SetRoleOverrides(IEnumerable<(string Name, string Role)> rows)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, role) in rows)
            if (!string.IsNullOrWhiteSpace(name) && MascotRoles.Parse(role) is { } r) map[name.Trim()] = r.ToString();
        var current = _settings.Current.ClaudeMascotRoles;
        if (current.Count == map.Count && current.All(p => map.TryGetValue(p.Key, out var v) && v == p.Value)) return;
        _settings.Update(s => s.ClaudeMascotRoles = new Dictionary<string, string>(map));
    }

    // ---- Permission prompts ----
    public bool PromptsEnabled
    {
        get => _settings.Current.ClaudePromptsEnabled;
        set
        {
            if (value == PromptsEnabled) return;
            _settings.Update(s => s.ClaudePromptsEnabled = value);
            OnPropertyChanged();
        }
    }

    public bool QuestionsEnabled
    {
        get => _settings.Current.ClaudeQuestionsEnabled;
        set
        {
            if (value == QuestionsEnabled) return;
            _settings.Update(s => s.ClaudeQuestionsEnabled = value);
            OnPropertyChanged();
        }
    }

    public int PromptTimeout
    {
        get => _settings.Current.ClaudePromptTimeoutSeconds;
        set
        {
            value = Math.Clamp(value, 15, 120);
            if (value == PromptTimeout) return;
            _settings.Update(s => s.ClaudePromptTimeoutSeconds = value);
            OnPropertyChanged();
        }
    }

    public double ArmDelay
    {
        get => _settings.Current.ClaudePromptArmDelay;
        set
        {
            value = Math.Clamp(Math.Round(value, 1), 0, 2);
            if (value == ArmDelay) return;
            _settings.Update(s => s.ClaudePromptArmDelay = value);
            OnPropertyChanged();
        }
    }

    /// <summary>"local", "project" or "user".</summary>
    public string RuleDestination
    {
        get => _settings.Current.ClaudeRuleDestination;
        set
        {
            if (value == RuleDestination) return;
            _settings.Update(s => s.ClaudeRuleDestination = value);
            OnPropertyChanged();
        }
    }

    public static string DestinationText(string id) => id switch
    {
        "project" => "Added to the project's .claude\\settings.json, which is usually shared with your team through git.",
        "user" => "Added to your own Claude Code settings, so the rule applies in every project.",
        _ => "Added to the project's .claude\\settings.local.json, just for you (like Claude Code's own \"don't ask again\").",
    };

    public bool AlwaysAllowConfirmed
    {
        get => _settings.Current.ClaudeAlwaysAllowConfirmed;
        set
        {
            if (value == AlwaysAllowConfirmed) return;
            _settings.Update(s => s.ClaudeAlwaysAllowConfirmed = value);
            OnPropertyChanged();
        }
    }

    public bool PromptKeysEnabled
    {
        get => _settings.Current.ClaudePromptKeysEnabled;
        set
        {
            if (value == PromptKeysEnabled) return;
            _settings.Update(s => s.ClaudePromptKeysEnabled = value);
            OnPropertyChanged();
        }
    }

    public (uint Mods, uint Key) AllowKey => (_settings.Current.ClaudeAllowKeyModifiers, _settings.Current.ClaudeAllowKey);
    public (uint Mods, uint Key) DenyKey => (_settings.Current.ClaudeDenyKeyModifiers, _settings.Current.ClaudeDenyKey);

    /// <summary>Sets the Allow or Deny shortcut. Returns why not when it clashes with the other one.</summary>
    public string? SetPromptKey(bool allow, uint mods, uint key)
    {
        var other = allow ? DenyKey : AllowKey;
        if (other.Mods == mods && other.Key == key) return "That's already the other shortcut.";
        _settings.Update(s =>
        {
            if (allow) { s.ClaudeAllowKeyModifiers = mods; s.ClaudeAllowKey = key; }
            else { s.ClaudeDenyKeyModifiers = mods; s.ClaudeDenyKey = key; }
        });
        OnPropertyChanged(allow ? nameof(AllowKey) : nameof(DenyKey));
        return null;
    }

    public static string PriorityText(string id) => id switch
    {
        "claude" => "While Claude works, its progress takes the closed notch over the clock, music and timers.",
        "content" => "The closed notch stays as it is; Claude shows as a small indicator beside it. Permission prompts, questions, errors and finished tasks still show in full.",
        _ => "Claude's progress takes the closed notch, but a running focus or quick timer keeps it (Claude then shows small beside the timer).",
    };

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
        "Done. New Claude Code sessions report to the notch. Restart any session that's already open to include it.");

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
