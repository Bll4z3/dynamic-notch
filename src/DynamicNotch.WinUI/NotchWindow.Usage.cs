using DynamicNotch.Animation;
using DynamicNotch.Design;
using DynamicNotch.Services;
using DynamicNotch.ViewModels;
using DynamicNotch.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Kind = DynamicNotch.Views.UsageIndicator.Kind;

namespace DynamicNotch;

/// <summary>
/// Claude usage indicators next to the battery (Settings ▸ Customisation ▸ Claude usage): the open notch's header shows
/// both limits; the closed notch shows one, chosen by "Closed notch shows" (5-hour, Weekly, or Auto: whichever is closer to
/// running out, switching with a quick cross-fade in place). They read the Claude Usage page's view model (same request,
/// polling and back-off; it keeps polling while an indicator is on screen). On the closed notch the indicator hugs the left
/// edge after the battery and the notch widens symmetrically to make room (the clock stays centred); it flies between the
/// closed and open spots with the morph, like the battery and the clock.
/// <para>
/// Reset moment: when a window's reset time passes (a timer at the known time, or fresh numbers showing a new window), its
/// indicators roll down to 0%, flash green, and an activity pill says "5-hour usage reset". Clicking any usage indicator
/// opens the Claude Usage page.
/// </para>
/// </summary>
public sealed partial class NotchWindow
{
    private ProgressIndicator _closedFiveHour = null!, _closedWeekly = null!;
    // The two closed indicators share ONE slot (overlapping), so Auto's switch is a cross-fade in place.
    // The two closed indicators share ONE slot (overlapping), so Auto's switch is a cross-fade in place. The slot sits on a
    // Canvas: the closed layer is a fixed-width grid, which would clip it once a widened battery pushes it past that width.
    private readonly Grid _closedUsage = new();
    private readonly Canvas _closedUsageHost = new() { IsHitTestVisible = false };
    private bool _usageApplied;
    private Kind _autoKind = Kind.FiveHour;
    private readonly Dictionary<Kind, UsageWindow?> _lastWindow = new();
    private readonly Dictionary<Kind, DateTimeOffset> _resetHandled = new();
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _resetTimer;

    private void BuildUsageRings()
    {
        _closedFiveHour = UsageIndicator.Create(Kind.FiveHour, Theme.NotchRingSize, Theme.NotchRingThickness);
        _closedWeekly = UsageIndicator.Create(Kind.Weekly, Theme.NotchRingSize, Theme.NotchRingThickness);
        _closedFiveHour.Visibility = _closedWeekly.Visibility = Visibility.Collapsed;
        _closedFiveHour.SetShown(false, animate: false);
        _closedWeekly.SetShown(false, animate: false);
        _closedUsage.Children.Add(_closedFiveHour);
        _closedUsage.Children.Add(_closedWeekly);
        _closedUsageHost.Children.Add(_closedUsage);
        CollapsedLayer.Children.Add(_closedUsageHost);
        _closedUsage.SizeChanged += (_, e) => Canvas.SetTop(_closedUsage, (Theme.CollapsedHeight - e.NewSize.Height) / 2); // vertically centred
        PlaceClosedUsage();

        // Each indicator flies between its closed and open spot when it's shown in both (same motion as the battery and clock).
        // The closed notch shows only one of the two: the other header pill flies out of that one (borrowing its spot),
        // so both slide into place together. Not while the Claude strip covers the closed notch (they just fade in).
        var pairs = new (ProgressIndicator closed, ProgressIndicator open, ProgressIndicator other)[]
            { (_closedFiveHour, _frame.HeaderFiveHour, _closedWeekly), (_closedWeekly, _frame.HeaderWeekly, _closedFiveHour) };
        foreach (var (closed, open, other) in pairs)
            AddMatched(closed, open, edge: +1, parentShifted: false, want: 0, page: () => -1,
                allowed: () => Vm.Overlay == NotchOverlay.None && !Vm.MinimalNotch && !ClaudeHoldsClosed
                    && (closed.IsShown || other.IsShown) && open.Visibility == Visibility.Visible,
                borrow: () => !closed.IsShown && other.IsShown ? other : null);
        foreach (var p in new[] { _closedFiveHour, _closedWeekly, _frame.HeaderFiveHour, _frame.HeaderWeekly })
            p.Invoked += () => OpenFeature(PageId.Usage);
        foreach (var p in new[] { _closedFiveHour, _closedWeekly }) { WatchClosedHover(p); p.RestWidthChanged += OnClosedRestWidth; }

        Vm.Usage.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is "" or null or nameof(UsageViewModel.Snapshot) or nameof(UsageViewModel.UnavailableReason)) RefreshUsageData();
        };
        RefreshUsageData();
        ProgressIndicator.GlobalStyleChanged += OnProgressStyleChanged; // the notch lives as long as the app
    }

    /// <summary>After the battery (its current width: it widens on hover) or at the edge when the battery is hidden.</summary>
    private void PlaceClosedUsage()
    {
        double left = Theme.CollapsedPadding.Left + (BatteryShown ? NotchRing.Width + Theme.UsageRingGap : 0);
        if (double.IsNaN(left) || Canvas.GetLeft(_closedUsage) == left) return;
        Canvas.SetLeft(_closedUsage, left);
        RemeasureMatchedSoon();
    }

    private void RefreshUsageData()
    {
        var snap = Vm.Usage.Snapshot;
        string? why = Vm.Usage.UnavailableReason;
        var now = DateTimeOffset.Now;
        foreach (var kind in new[] { Kind.FiveHour, Kind.Weekly })
        {
            var w = kind == Kind.FiveHour ? snap?.FiveHour : snap?.Weekly;
            DetectReset(kind, w);
            // Past its reset time (the numbers haven't caught up yet): the window is new, so it's 0%.
            double? shown = w is { ResetsAt: { } r } && r <= now ? 0 : null;
            var (closed, open) = kind == Kind.FiveHour ? (_closedFiveHour, _frame.HeaderFiveHour) : (_closedWeekly, _frame.HeaderWeekly);
            UsageIndicator.SetData(closed, w, why, shown);
            UsageIndicator.SetData(open, w, why, shown);
        }
        UpdateAutoKind(snap, now);
        ScheduleResetTimer(snap, now);
    }

    // ---- Reset moment ------------------------------------------------------------------------------------------------
    /// <summary>Fresh numbers show a later window with less used: the old window reset (if the timer didn't catch it).</summary>
    private void DetectReset(Kind kind, UsageWindow? w)
    {
        _lastWindow.TryGetValue(kind, out var prev);
        _lastWindow[kind] = w;
        if (prev?.ResetsAt is not { } pr || w?.ResetsAt is not { } nr) return;
        // Only once the old window's end has actually come (a later reset time alone can be a correction or other data).
        if (DateTimeOffset.Now >= pr - TimeSpan.FromMinutes(2) && nr > pr + TimeSpan.FromMinutes(1) && w.Percent < prev.Percent) ResetMoment(kind, pr);
    }

    /// <summary>One timer at the next known reset time (re-planned with every refresh).</summary>
    private void ScheduleResetTimer(UsageSnapshot? snap, DateTimeOffset now)
    {
        _resetTimer ??= OneShot(DispatcherQueue, 1000, OnResetTimer);
        _resetTimer.Stop();
        var next = new[] { snap?.FiveHour?.ResetsAt, snap?.Weekly?.ResetsAt }
            .Where(r => r is { } t && t > now).Select(r => r!.Value).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        if (next == DateTimeOffset.MaxValue) return;
        var wait = next - now + TimeSpan.FromSeconds(1);
        if (wait > TimeSpan.FromDays(7)) return;
        _resetTimer.Interval = wait;
        _resetTimer.Start();
    }

    private void OnResetTimer()
    {
        var snap = Vm.Usage.Snapshot;
        var now = DateTimeOffset.Now;
        foreach (var (kind, w) in new[] { (Kind.FiveHour, snap?.FiveHour), (Kind.Weekly, snap?.Weekly) })
            if (w?.ResetsAt is { } r && r <= now) ResetMoment(kind, r);
        RefreshUsageData(); // shows 0% for the windows past their reset (the number rolls down)
    }

    /// <summary>The window that ran until <paramref name="resetsAt"/> reset: roll to 0% (RefreshUsageData), a green flash,
    /// and the activity pill. Once per window.</summary>
    private void ResetMoment(Kind kind, DateTimeOffset resetsAt)
    {
        if (_resetHandled.TryGetValue(kind, out var done) && done == resetsAt) return;
        _resetHandled[kind] = resetsAt;
        if (UsageSettings?.UsageOn != true) return;
        var (closed, open) = kind == Kind.FiveHour ? (_closedFiveHour, _frame.HeaderFiveHour) : (_closedWeekly, _frame.HeaderWeekly);
        DispatcherQueue.TryEnqueue(() => { closed.FlashReset(); open.FlashReset(); }); // after the roll down has started
        Vm.Activity.Show(new Activity(ActivityKind.UsageReset, $"{UsageIndicator.Name(kind)} usage reset", Level: 0,
            Subtitle: "Back to 0%", OnClick: () => OpenFeature(PageId.Usage)));
    }

    /// <summary>Dev (the progress debug panel): play a reset of that window now.</summary>
    internal void DevUsageReset(bool fiveHour)
    {
        var kind = fiveHour ? Kind.FiveHour : Kind.Weekly;
        var w = fiveHour ? Vm.Usage.Snapshot?.FiveHour : Vm.Usage.Snapshot?.Weekly;
        var now = DateTimeOffset.Now;
        _resetHandled.Remove(kind);
        var gone = new UsageWindow(w?.Key ?? (fiveHour ? "five_hour" : "seven_day"), w?.Label ?? "", w?.Percent ?? 60, now.AddSeconds(-1));
        var s = Vm.Usage.Snapshot;
        Vm.Usage.DevSetSnapshot(new UsageSnapshot(fiveHour ? gone : s?.FiveHour, fiveHour ? s?.Weekly : gone, s?.Models ?? Array.Empty<UsageWindow>(), now));
        ResetMoment(kind, gone.ResetsAt!.Value);
    }

    // ---- Which limit the closed notch shows ----------------------------------------------------------------------
    private CustomSettings? UsageSettings => _theme?.Current;
    private bool UsageOnClosed => UsageSettings?.UsageRingPlace is "closed" or "both";
    private bool UsageOnOpen => UsageSettings?.UsageRingPlace is "open" or "both";

    /// <summary>The limit the closed notch shows (null: none).</summary>
    private Kind? ClosedKind()
    {
        if (UsageSettings is not { } s || !s.UsageOn || !UsageOnClosed || Vm.MinimalNotch) return null;
        return s.UsageClosedShows switch { "fivehour" => Kind.FiveHour, "weekly" => Kind.Weekly, _ => _autoKind };
    }

    /// <summary>Auto: whichever limit is closer to running out (the higher %); it only switches once the other is
    /// <see cref="ProgressPalette.Pill.AutoSwitchMargin"/> points ahead, so it never flips back and forth.</summary>
    private void UpdateAutoKind(UsageSnapshot? snap, DateTimeOffset now)
    {
        double Pct(UsageWindow? w) => w == null ? -1 : w.ResetsAt is { } r && r <= now ? 0 : w.Percent;
        double five = Pct(snap?.FiveHour), week = Pct(snap?.Weekly);
        var next = _autoKind;
        if (five < 0 && week >= 0) next = Kind.Weekly;
        else if (week < 0 && five >= 0) next = Kind.FiveHour;
        else if (_autoKind == Kind.FiveHour && week > five + ProgressPalette.Pill.AutoSwitchMargin) next = Kind.Weekly;
        else if (_autoKind == Kind.Weekly && five > week + ProgressPalette.Pill.AutoSwitchMargin) next = Kind.FiveHour;
        if (next == _autoKind) return;
        _autoKind = next;
        if (UsageSettings?.UsageClosedShows is "auto" or null) ApplyUsageRings(animate: true, swap: true);
    }

    /// <summary>
    /// Extra width for the closed notch (each side) so the battery and the usage indicator fit without crowding the clock:
    /// everything shown on the left beyond the one ring the notch is designed around. It uses each indicator's own resting
    /// width (a pill fits its number), so the notch is only as wide as what it shows; a hovered pill's widening is added
    /// separately (<see cref="ClosedHoverExtra"/>).
    /// </summary>
    private double ClosedUsageExtra
    {
        get
        {
            if (Vm.MinimalNotch) return 0;
            double content = 0;
            bool battery = BatteryShown;
            if (battery) content += NotchRing.RestWidth;
            if (_closedFiveHour != null && ClosedKind() is { } kind)
                content += (kind == Kind.FiveHour ? _closedFiveHour : _closedWeekly).RestWidth + (battery ? Theme.UsageRingGap : 0);
            return Math.Max(0, content - Theme.NotchRingSize);
        }
    }

    /// <summary>A closed indicator's resting width changed (a digit more or less, the bolt): the closed notch follows.</summary>
    private void OnClosedRestWidth()
    {
        PlaceClosedUsage();
        if (_state == NotchState.Collapsed) ApplyTargets();
    }

    /// <summary>Shows / hides each indicator for the settings (popping in and out; Auto's switch cross-fades in place),
    /// then re-measures the flights.</summary>
    private void ApplyUsageRings(bool animate, bool swap = false)
    {
        if (UsageSettings is not { } s) return;
        animate &= _usageApplied && Anim.Enabled;
        _usageApplied = true;
        bool open = UsageOnOpen && s.UsageOn;
        var kind = ClosedKind();
        bool headerChanges = (_frame.HeaderFiveHour.Visibility == Visibility.Visible) != open
                          || (_frame.HeaderWeekly.Visibility == Visibility.Visible) != open;
        if (headerChanges && animate) _frame.SlideHeaderOnce();
        _closedFiveHour.SetShown(kind == Kind.FiveHour, animate, fadeOnly: swap);
        _closedWeekly.SetShown(kind == Kind.Weekly, animate, fadeOnly: swap);
        _frame.HeaderFiveHour.SetShown(open, animate);
        _frame.HeaderWeekly.SetShown(open, animate);
        ApplyBatteryShown(animate);
        ApplyTargets();
        RemeasureMatchedSoon();
    }

    /// <summary>
    /// Settings ▸ Progress style (or the colour-blind glyphs) changed: every indicator cross-fades by itself; here the
    /// layouts around them follow (the closed notch's width and the usage indicator's spot glide, the header slides) and
    /// the flights re-measure.
    /// </summary>
    private void OnProgressStyleChanged(bool animate)
    {
        if (animate && Anim.Enabled)
        {
            _frame.SlideHeaderOnce();
            Motions.SlideIntoPlace(_closedUsage, 320);
        }
        PlaceClosedUsage();
        ApplyTargets();
        RemeasureMatchedSoon();
    }

    /// <summary>Polling for the indicators: allowed while any is on; refreshing while one is on screen.</summary>
    private void UpdateUsageDemand()
    {
        if (UsageSettings is not { } s) return;
        bool wanted = s.UsageOn;
        bool onScreen = wanted && (_state == NotchState.Expanded ? UsageOnOpen : _state == NotchState.Collapsed && ClosedKind() != null);
        Vm.Usage.SetRingDemand(wanted, onScreen);
    }

    /// <summary>
    /// Something moved in the header or on the closed notch without changing its own size (an indicator appeared next to
    /// it): once layout has run, every flight re-measures its two ends.
    /// </summary>
    private void RemeasureMatchedSoon()
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            foreach (var pair in _matched) Measure(pair);
            UpdateMatchedFlags();
        });
    }
}
