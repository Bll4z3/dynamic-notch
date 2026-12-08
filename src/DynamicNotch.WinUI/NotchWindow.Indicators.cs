using System.ComponentModel;
using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using DynamicNotch.Views;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace DynamicNotch;

/// <summary>
/// The notch's battery indicators (closed notch and open header) and what every notch indicator shares:
/// <list type="bullet">
/// <item>Show battery (Settings ▸ Customisation ▸ Closed notch): always, below 50%, below 20%, or while charging or low.
/// A hidden battery pops out and the items beside it slide over (2-point hysteresis, so it doesn't blink at 49 ↔ 50).</item>
/// <item>The Pill style's hover detail ("2h 10m left", "full in 38m", "Full"), the screen reader name, and the click
/// (Battery saver settings).</item>
/// <item>The closed notch's indicators aren't hit-testable (the closed notch's own hover / click must keep working), so
/// the notch forwards hover and press to them from its own pointer events; while one is widened the closed notch widens
/// too (symmetrically: the clock stays centred), so the detail never covers anything.</item>
/// </list>
/// </summary>
public sealed partial class NotchWindow
{
    private bool _batteryWanted = true;
    private ProgressIndicator? _closedHover, _closedPress;

    /// <summary>Dev (the progress debug panel): overrides Settings ▸ Show battery (null: the setting).</summary>
    internal string? DevBatteryShow { get => _devBatteryShow; set { _devBatteryShow = value; ApplyBatteryShown(animate: true); } }
    private string? _devBatteryShow;

    private bool BatteryShown => Vm.Status.HasBattery && _batteryWanted;

    private void BuildBatteryIndicators()
    {
        foreach (var ring in new[] { NotchRing, _frame.HeaderRing })
        {
            ring.CanBeCritical = true;
            ring.SetDetailProvider(BatteryDetail);
            ring.SetAccessibleName(BatterySpoken);
            ring.Invoked += () => _ = Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:batterysaver"));
        }
        WatchClosedHover(NotchRing);
        NotchRing.RestWidthChanged += () => OnClosedRestWidth();
        WatchHeaderHover();
        NotchRing.SizeChanged += (_, _) => PlaceClosedUsage(); // the usage indicator follows the battery's (hover) width
        Vm.Status.PropertyChanged += OnBatteryStatus;
        NotchRoot.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(Notch_PointerReleased), handledEventsToo: true);
        ApplyBatteryShown(animate: false);
    }

    private void OnBatteryStatus(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "" or null or nameof(StatusViewModel.HasBattery) or nameof(StatusViewModel.BatteryPercent)
            or nameof(StatusViewModel.IsCharging) or nameof(StatusViewModel.ShowsCharging))
            ApplyBatteryShown(animate: true);
    }

    /// <summary>Shows or hides both battery indicators for Settings ▸ Show battery; the items beside them slide over.</summary>
    private void ApplyBatteryShown(bool animate)
    {
        string mode = _devBatteryShow ?? UsageSettings?.BatteryShow ?? "always";
        double p = Vm.Status.BatteryPercent;
        bool charging = Vm.Status.ShowsCharging;
        double h = ProgressPalette.Hysteresis;
        bool Below(double t) => p >= 0 && (_batteryWanted ? p < t + h : p < t); // once shown it stays until 2 points past
        bool want = mode switch
        {
            "below50" => Below(50),
            "below20" => Below(20),
            "charginglow" => charging || Below(20),
            _ => true,
        };
        bool changed = want != _batteryWanted;
        _batteryWanted = want;
        bool show = BatteryShown;
        animate &= _usageApplied && Anim.Enabled;
        if (changed && animate)
        {
            Motions.SlideIntoPlace(_closedUsage, ProgressPalette.Pill.HideSlideMs);
            _frame.SlideHeaderOnce();
        }
        if (NotchRing.IsShown != show || NotchRing.Visibility != (show ? Visibility.Visible : Visibility.Collapsed)) NotchRing.SetShown(show, animate);
        if (_frame.HeaderRing.IsShown != show || _frame.HeaderRing.Visibility != (show ? Visibility.Visible : Visibility.Collapsed)) _frame.HeaderRing.SetShown(show, animate);
        PlaceClosedUsage();
        if (changed) { ApplyTargets(); RemeasureMatchedSoon(); }
    }

    // ---- Battery detail and name ---------------------------------------------------------------------------------
    private bool BatteryFull => Vm.Status.BatteryPercent >= 100 && (Vm.Status.IsPluggedIn || Vm.Status.IsCharging);

    /// <summary>"2h 10m left" / "full in 38m" / "Full" / "calculating…" (the estimate is a rolling average).</summary>
    private string? BatteryDetail()
    {
        if (Vm.Status.BatteryPercent < 0) return null;
        if (BatteryFull) return "Full";
        bool charging = Vm.Status.IsCharging;
        if (Vm.Status.IsDevBattery) return charging ? "full in 38m" : Vm.Status.BatteryPercent < 10 ? "18m left" : "2h 10m left";
        BatteryEstimator.Sample(charging);
        return BatteryEstimator.StableMinutes(charging) is { } m
            ? charging ? $"full in {BatteryEstimator.Short(m)}" : $"{BatteryEstimator.Short(m)} left"
            : "calculating…";
    }

    /// <summary>"Battery 44 percent, 2 hours 10 minutes left".</summary>
    private string? BatterySpoken()
    {
        double p = Vm.Status.BatteryPercent;
        if (p < 0) return "Battery, no data";
        string head = $"Battery {Math.Round(p)} percent";
        if (BatteryFull) return $"{head}, fully charged";
        bool charging = Vm.Status.IsCharging;
        if (Vm.Status.IsDevBattery) return charging ? $"{head}, charging, full in 38 minutes" : $"{head}, 2 hours 10 minutes left";
        return BatteryEstimator.StableMinutes(charging) is { } m
            ? charging ? $"{head}, charging, full in {BatteryEstimator.Spoken(m)}" : $"{head}, {BatteryEstimator.Spoken(m)} left"
            : charging ? $"{head}, charging" : head;
    }

    // ---- The closed notch's indicators: hover / press forwarded from the notch ------------------------------------
    private void WatchClosedHover(ProgressIndicator p) => p.HoverChanged += _ => ApplyTargets();

    /// <summary>The closed notch widens by the widened indicator's extra width on each side (0 when none is widened).</summary>
    private double ClosedHoverExtra => _closedHover is { IsHovered: true } h ? h.ExpandedExtra : 0;

    private IEnumerable<ProgressIndicator> ClosedIndicators()
    {
        foreach (var p in new[] { NotchRing, _closedFiveHour, _closedWeekly })
            if (p != null && p.IsShown && p.Visibility == Visibility.Visible) yield return p;
    }

    /// <summary>The closed indicator under the pointer (where it's drawn, flight transforms included), if the closed
    /// notch is showing.</summary>
    private ProgressIndicator? ClosedIndicatorAt(PointerRoutedEventArgs e)
    {
        if (_state != NotchState.Collapsed || Vm.MinimalNotch || CollapsedLayer.XamlRoot == null) return null;
        var pt = e.GetCurrentPoint(Root).Position;
        foreach (var p in ClosedIndicators())
        {
            try
            {
                var r = p.TransformToVisual(Root).TransformBounds(new Rect(0, 0, p.ActualWidth, p.ActualHeight));
                if (pt.X >= r.Left - 2 && pt.X <= r.Right + 2 && pt.Y >= r.Top - 4 && pt.Y <= r.Bottom + 4) return p;
            }
            catch { }
        }
        return null;
    }

    private void UpdateClosedHover(PointerRoutedEventArgs e)
    {
        var hit = e.Pointer.PointerDeviceType == PointerDeviceType.Touch ? null : ClosedIndicatorAt(e);
        SetClosedHover(hit);
    }

    private void SetClosedHover(ProgressIndicator? hit)
    {
        if (hit == _closedHover) return;
        var was = _closedHover;
        _closedHover = hit;
        was?.SetHovered(false);
        hit?.SetHovered(true);
    }

    /// <summary>A press on a closed indicator with an action: squeeze it, and don't treat it as a click on the notch.</summary>
    private bool ClosedPressStart(PointerRoutedEventArgs e)
    {
        var hit = ClosedIndicatorAt(e);
        if (hit is not { HasAction: true }) return false;
        _closedPress = hit;
        hit.SetPressed(true);
        return true;
    }

    private void Notch_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_closedPress is not { } p) return;
        _closedPress = null;
        if (ClosedIndicatorAt(e) == p) p.Invoke(); else p.SetPressed(false);
    }

    // ---- The open header: the time and date step aside while a pill is widened ---------------------------------------
    /// <summary>A widened header pill pushes the time and date right, into the header icons, so while any header pill is
    /// widened they fade out (quickly); they fade back once it has narrowed again.</summary>
    private void WatchHeaderHover()
    {
        foreach (var p in new[] { _frame.HeaderRing, _frame.HeaderFiveHour, _frame.HeaderWeekly })
            p.HoverChanged += _ => UpdateHeaderTextHidden();
    }

    private bool _headerTextHidden;

    private void UpdateHeaderTextHidden()
    {
        bool hidden = new[] { _frame.HeaderRing, _frame.HeaderFiveHour, _frame.HeaderWeekly }.Any(p => p.IsHovered && p.ExpandedExtra > 0);
        if (hidden == _headerTextHidden) return;
        _headerTextHidden = hidden;
        // Back in only once the pill has (mostly) narrowed, so the time never slides back under it.
        double back = ProgressPalette.Pill.HeaderTextBackMs / 1000.0;
        _clockHide.SetTarget(hidden ? 1 : 0, hidden ? Motion.FadeOut : Motion.FadeIn, hidden ? 0 : back);
        _frame.SetDateHidden(hidden, back);
    }

    /// <summary>The notch left the open state: no header pill stays widened.</summary>
    private void ClearHeaderHover()
    {
        foreach (var p in new[] { _frame.HeaderRing, _frame.HeaderFiveHour, _frame.HeaderWeekly }) p.SetHovered(false);
    }

    // ---- Dev (the progress debug panel) ------------------------------------------------------------------------------
    /// <summary>Widen (or narrow back) an indicator as if hovered: the closed notch's shown one, or the header's.</summary>
    internal void DevHover(bool closed, string which, bool on)
    {
        ProgressIndicator? p = (closed, which) switch
        {
            (true, "battery") => NotchRing,
            (true, _) => _closedFiveHour.IsShown ? _closedFiveHour : _closedWeekly,
            (false, "battery") => _frame.HeaderRing,
            (false, "fivehour") => _frame.HeaderFiveHour,
            (false, _) => _frame.HeaderWeekly,
        };
        if (closed) SetClosedHover(on ? p : null); else p.SetHovered(on);
    }

    /// <summary>The notch's motion state and every shared-element pair, for the panel's "Dump state" (to progress-debug.log).</summary>
    internal string DevDescribe()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"state={_state} H={_height.Model.Value:0.0}/{_height.Target:0.0} W={_width.Model.Value:0.0} Full={_morphFullHeight:0.0} collapsedSpring={_collapsedContent.Model.Value:0.00}->{_collapsedContent.Target} plain={!Anim.Enabled} lowPower={Motion.LowPower}");
        foreach (var p in _matched) sb.AppendLine("  " + p.Describe());
        return sb.ToString();
    }

    /// <summary>Opens or closes the notch (pinned open while the panel drives it).</summary>
    internal void DevSetOpen(bool open)
    {
        if (open) { if (!_pinned) PinOpen(Vm.PageIndex); }
        else if (_pinned) DevToggle();
    }

    /// <summary>The notch left the closed state or the pointer left: nothing stays widened or squeezed.</summary>
    private void ClearClosedPointer()
    {
        SetClosedHover(null);
        _closedPress?.SetPressed(false);
        _closedPress = null;
    }
}
