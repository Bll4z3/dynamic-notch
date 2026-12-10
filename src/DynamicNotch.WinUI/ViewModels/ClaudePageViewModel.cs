using DynamicNotch.ClaudeCode;
using DynamicNotch.Services;

namespace DynamicNotch.ViewModels;

/// <summary>
/// The Claude page's state: which sessions there are (one tab each), which one the page shows, and the Stop button.
/// The page shows the session the closed notch follows (<see cref="FollowId"/>, set by the window) until the person picks
/// a tab; picking one also makes the closed notch follow it (<see cref="Picked"/>). The window points <see cref="Source"/>
/// at the real sessions or, under --claude-demo, at the demo's.
/// </summary>
public sealed class ClaudePageViewModel
{
    private readonly SettingsService _settings;
    private readonly ClaudeCodeService? _service;
    private ClaudeSessions? _source;
    private string? _pickedId, _followId;
    private bool _visible;

    public ClaudePageViewModel(SettingsService settings, ClaudeCodeService? service)
    {
        _settings = settings;
        _service = service;
        settings.Changed += Raise;
    }

    /// <summary>Raised on the UI thread when anything the page shows may have changed.</summary>
    public event Action? Changed;

    /// <summary>The person picked a tab: the closed notch follows that session too.</summary>
    public event Action<string>? Picked;

    public ClaudeSessions? Source
    {
        get => _source;
        set
        {
            if (ReferenceEquals(_source, value)) return;
            if (_source != null) _source.Changed -= Raise;
            _source = value;
            if (_source != null) _source.Changed += Raise;
            _pickedId = null;
            Raise();
        }
    }

    /// <summary>True while the sessions come from --claude-demo (nothing can be stopped for real).</summary>
    public bool IsDemo { get; set; }

    /// <summary>The session the closed notch follows (the page's default).</summary>
    public string? FollowId
    {
        get => _followId;
        set { if (_followId == value) return; _followId = value; Raise(); }
    }

    /// <summary>The page is on screen (timers run only then).</summary>
    public bool IsVisible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            // While the page is on screen it keeps showing the same session (it doesn't jump each time the closed
            // notch would follow another); it picks again the next time it opens.
            _heldId = value ? Selected?.Id : null;
            _visible = value;
            Raise();
        }
    }

    private string? _heldId;

    public bool IsOff => _source == null;

    /// <summary>Open sessions the person hasn't hidden, oldest first so the tabs don't reshuffle as sessions take turns.</summary>
    public IReadOnlyList<ClaudeSessionInfo> Sessions =>
        _source?.All.Where(s => s.IsOpen && !IsHidden(s)).OrderBy(s => s.StartedAt).ToList() ?? (IReadOnlyList<ClaudeSessionInfo>)Array.Empty<ClaudeSessionInfo>();

    /// <summary>Sessions taken off the page (the × on a tab), with when. Nothing happens to the chat itself.</summary>
    private readonly Dictionary<string, DateTime> _hidden = new();

    /// <summary>
    /// Hidden until it's used again: a new prompt, or it needs the person (a permission prompt or a question). Then it
    /// comes back on its own.
    /// </summary>
    private bool IsHidden(ClaudeSessionInfo s)
    {
        if (!_hidden.TryGetValue(s.Id, out var at)) return false;
        bool usedAgain = s.WorkStartedAt > at
            || s.State is ClaudeSessionState.NeedsPermission or ClaudeSessionState.NeedsInput && s.StateChangedAt > at;
        if (usedAgain) _hidden.Remove(s.Id);
        return !usedAgain;
    }

    /// <summary>Takes a session off the page (the × on its tab). Doesn't end or delete the chat.</summary>
    public void Hide(string id)
    {
        _hidden[id] = DateTime.UtcNow;
        if (_pickedId == id) _pickedId = null;
        if (_heldId == id) _heldId = null;
        Raise();
    }

    /// <summary>The session the page shows: the picked tab, else the one the closed notch follows, else the most recent.</summary>
    public ClaudeSessionInfo? Selected
    {
        get
        {
            var all = Sessions;
            if (all.Count == 0) return null;
            var pick = all.FirstOrDefault(s => s.Id == _pickedId)
                ?? (_visible ? all.FirstOrDefault(s => s.Id == _heldId) : null)
                ?? all.FirstOrDefault(s => s.Id == _followId)
                ?? all.OrderByDescending(s => s.LastEventAt).First();
            if (_visible && _heldId == null) _heldId = pick.Id; // the first session to show up while the page is open
            return pick;
        }
    }

    public void Pick(string id)
    {
        _pickedId = id;
        Picked?.Invoke(id);
        Raise();
    }

    /// <summary>Stop is offered for a working session when it's switched on and the hooks carry the PostToolBatch answer.</summary>
    public bool CanStop(ClaudeSessionInfo? s) =>
        s is { State: ClaudeSessionState.Working or ClaudeSessionState.Compacting, StopRequested: false }
        && _settings.Current.ClaudeStopEnabled && (IsDemo || HooksCurrent);

    /// <summary>The page sits in the header pop-up (too short for the orbit panel: it keeps the plain agent list).</summary>
    public bool InPopup
    {
        get => _inPopup;
        set { if (_inPopup == value) return; _inPopup = value; Raise(); }
    }
    private bool _inPopup;

    /// <summary>The Agents panel shows mascots (Settings ▸ Claude Code ▸ Show mascots), except in the header pop-up.</summary>
    public bool MascotsOn => _settings.Current.ClaudeMascotsEnabled && !_inPopup;

    public TimeSpan MascotSleepAfter => DemoSleepAfter ?? TimeSpan.FromMinutes(Math.Clamp(_settings.Current.ClaudeMascotSleepMinutes, 1, 60));

    /// <summary>Dev (the mascot demos): a short sleep timeout so Sleeping shows within the run.</summary>
    public TimeSpan? DemoSleepAfter { get; set; }

    public IReadOnlyDictionary<string, string> MascotRoles => _settings.Current.ClaudeMascotRoles;

    private bool? _hooksCurrent;
    private DateTime _hooksCheckedAt;

    /// <summary>Whether the installed hooks are this version's (read at most every 30 s: it opens Claude Code's settings).</summary>
    public bool HooksCurrent
    {
        get
        {
            if (_service == null) return false;
            if (_hooksCurrent is null || DateTime.UtcNow - _hooksCheckedAt > TimeSpan.FromSeconds(30))
            {
                _hooksCheckedAt = DateTime.UtcNow;
                try { _hooksCurrent = _service.Installer.Status().State == HookInstallState.Installed; }
                catch { _hooksCurrent = false; }
            }
            return _hooksCurrent == true;
        }
    }

    public void RequestStop(ClaudeSessionInfo s)
    {
        if (!CanStop(s)) return;
        _source?.RequestStop(s.Id);
    }

    private void Raise() => Changed?.Invoke();
}
