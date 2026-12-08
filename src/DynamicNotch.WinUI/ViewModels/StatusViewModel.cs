using DynamicNotch.Services;

namespace DynamicNotch.ViewModels;

/// <summary>Clock + PC battery shown on the collapsed notch and in the expanded header.</summary>
public sealed class StatusViewModel : ObservableObject
{
    public StatusViewModel(ClockService clock, BatteryService battery)
    {
        clock.Tick += Format;
        battery.Changed += s =>
        {
            _real = s;
            if (_devBattery) return;
            HasBattery = s.HasBattery;
            BatteryPercent = s.HasBattery ? s.Percent : -1;
            IsCharging = s.IsCharging;
            IsPluggedIn = s.IsPluggedIn;
            UpdateShowsCharging();
        };
    }

    /// <summary>Show the short date next to the time on the collapsed notch (Settings ▸ Customisation).</summary>
    public static bool ShowDateCollapsed { get; set; }

    private void Format(DateTime t)
    {
        DateText = ClockService.FormatDate(t);
        TimeText = ClockService.FormatTime(t);
        CollapsedText = ShowDateCollapsed ? $"{ClockService.FormatShortDate(t)}  {TimeText}" : TimeText;
    }

    /// <summary>Re-formats now (clock format or date switch changed).</summary>
    public void Refresh() => Format(DateTime.Now);

    private string _date = "";
    public string DateText { get => _date; private set => Set(ref _date, value); }

    private string _time = "";
    public string TimeText { get => _time; private set => Set(ref _time, value); }

    private string _collapsed = "";
    /// <summary>What the collapsed notch's centre shows: the time, or the short date and the time.</summary>
    public string CollapsedText { get => _collapsed; private set => Set(ref _collapsed, value); }

    private bool _hasBattery;
    public bool HasBattery { get => _hasBattery; private set => Set(ref _hasBattery, value); }

    private double _percent = -1;
    public double BatteryPercent { get => _percent; private set => Set(ref _percent, value); }

    private bool _charging;
    public bool IsCharging { get => _charging; private set => Set(ref _charging, value); }

    /// <summary>Dev (`--charge-demo`): fake the charger state on the notch's own battery (nothing is read or changed on the PC).</summary>
    public void DevSetCharging(bool charging) { IsCharging = charging; IsPluggedIn = charging; UpdateShowsCharging(); }

    private bool _plugged;
    public bool IsPluggedIn { get => _plugged; private set => Set(ref _plugged, value); }

    private bool _showsCharging;
    /// <summary>What the battery indicators show as "charging": charging, or full and still plugged in (the bolt becomes a check).</summary>
    public bool ShowsCharging { get => _showsCharging; private set => Set(ref _showsCharging, value); }

    private void UpdateShowsCharging() => ShowsCharging = IsCharging || IsPluggedIn && BatteryPercent >= 100;

    private bool _devBattery;
    private BatteryState _real;

    /// <summary>Dev (the progress debug panel): show this battery instead of the real one (percent &lt; 0: back to the
    /// real battery). Nothing is read from or changed on the PC.</summary>
    public void DevSetBattery(double percent, bool charging)
    {
        _devBattery = percent >= 0;
        var s = _devBattery ? new BatteryState(true, percent, charging, charging) : _real;
        HasBattery = s.HasBattery;
        BatteryPercent = s.HasBattery ? s.Percent : -1;
        IsCharging = s.IsCharging;
        IsPluggedIn = s.IsPluggedIn;
        UpdateShowsCharging();
    }

    /// <summary>True while the debug panel overrides the battery (time estimates are then faked too).</summary>
    public bool IsDevBattery => _devBattery;
}
