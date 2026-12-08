using System.Globalization;
using System.Runtime.CompilerServices;
using DynamicNotch.Services;

namespace DynamicNotch.Views;

/// <summary>
/// Claude usage indicators (the 5-hour and weekly limits beside the battery, closed and open notch): a
/// <see cref="ProgressIndicator"/> with the usage colours (the pill shows only the %). Ring style: a tooltip card with the exact
/// % and when the window resets. Pill style: hovering widens the pill to "5-hour · resets 1h 20m · on track" (the pace compares the
/// share of the limit used with the share of the window gone by).
/// </summary>
public static class UsageIndicator
{
    public enum Kind { FiveHour, Weekly }

    private sealed class State
    {
        public Kind Kind;
        public UsageWindow? Window;
        public string? Unavailable;
    }

    private static readonly ConditionalWeakTable<ProgressIndicator, State> States = new();

    public static ProgressIndicator Create(Kind kind, double size, double thickness)
    {
        var p = new ProgressIndicator { RingSize = size, Thickness = thickness, Scheme = ProgressScheme.Usage, CanBeCritical = true };
        var state = new State { Kind = kind };
        States.Add(p, state);
        p.SetTooltip(() => Tooltip(state));
        p.SetDetailProvider(() => Detail(state, DateTimeOffset.Now));
        p.SetAccessibleName(() => Spoken(state, p.Percent, DateTimeOffset.Now));
        return p;
    }

    public static string Tag(Kind kind) => kind == Kind.FiveHour ? "5h" : "wk";

    public static string Name(Kind kind) => kind == Kind.FiveHour ? "5-hour" : "Weekly";

    public static TimeSpan WindowLength(Kind kind) => kind == Kind.FiveHour ? TimeSpan.FromHours(5) : TimeSpan.FromDays(7);

    /// <summary>New data from the usage page's view model (null window: no data yet or unavailable).
    /// <paramref name="percent"/> overrides the shown value (a window that has just reset shows 0%).</summary>
    public static void SetData(ProgressIndicator p, UsageWindow? window, string? unavailable, double? percent = null)
    {
        if (States.TryGetValue(p, out var state)) { state.Window = window; state.Unavailable = unavailable; }
        p.Percent = percent ?? window?.Percent ?? -1;
    }

    private static string Tooltip(State s)
    {
        string name = s.Kind == Kind.FiveHour ? "5-hour session" : "Weekly";
        if (s.Window is not { } w) return $"Claude usage · {name}\n{s.Unavailable ?? "Loading…"}";
        var now = DateTimeOffset.Now;
        string clock = UsagePage.ClockText(w.ResetsAt, now);
        string reset = UsagePage.Countdown(w.ResetsAt, now) + (string.IsNullOrEmpty(clock) ? "" : $" ({clock})");
        string pace = Pace(s.Kind, w, now) is { } pc ? $" · {pc}" : "";
        return $"Claude usage · {name}: {w.Percent.ToString("0.#", CultureInfo.CurrentCulture)}%{pace}\n{reset}";
    }

    /// <summary>The pill's hover detail: "resets 1h 20m · on track" / "resets Thu · ahead of pace".</summary>
    private static string? Detail(State s, DateTimeOffset now)
    {
        string name = s.Kind == Kind.FiveHour ? "5-hour" : "weekly"; // the pill has no label: the detail says which limit it is
        if (s.Window is not { } w) return $"{name} · {s.Unavailable ?? "loading…"}";
        string reset = Resets(w.ResetsAt, now, spoken: false);
        string? pace = Pace(s.Kind, w, now);
        return pace == null ? $"{name} · {reset}" : $"{name} · {reset} · {pace}";
    }

    /// <summary>"resets 1h 20m" within a day, else "resets Thu".</summary>
    private static string Resets(DateTimeOffset? at, DateTimeOffset now, bool spoken)
    {
        if (at is not { } r) return spoken ? "reset time unknown" : "no reset time";
        var left = r - now;
        if (left <= TimeSpan.Zero) return spoken ? "resetting now" : "resetting";
        if (left >= TimeSpan.FromDays(1))
            return spoken ? $"resets on {r.LocalDateTime.ToString("dddd", CultureInfo.CurrentCulture)}" : $"resets {r.LocalDateTime.ToString("ddd", CultureInfo.CurrentCulture)}";
        return spoken ? $"resets in {BatteryEstimator.Spoken(left.TotalMinutes)}" : $"resets {BatteryEstimator.Short(left.TotalMinutes)}";
    }

    /// <summary>
    /// Pace: the share of the limit used against the share of the window that has gone by. Using it faster than the
    /// window passes (by more than 5 points) is "ahead of pace", else "on track". Null without a reset time.
    /// </summary>
    public static string? Pace(Kind kind, UsageWindow w, DateTimeOffset now)
    {
        if (w.ResetsAt is not { } r) return null;
        double length = WindowLength(kind).TotalMinutes;
        double elapsed = Math.Clamp(1 - (r - now).TotalMinutes / length, 0, 1);
        return w.Percent > elapsed * 100 + 5 ? "ahead of pace" : "on track";
    }

    private static string Spoken(State s, double percent, DateTimeOffset now)
    {
        string name = $"Claude {(s.Kind == Kind.FiveHour ? "5-hour" : "weekly")} usage";
        if (s.Window is not { } w || percent < 0) return $"{name}, {s.Unavailable ?? "loading"}";
        return $"{name} {Math.Round(percent)} percent, {Resets(w.ResetsAt, now, spoken: true)}";
    }
}
