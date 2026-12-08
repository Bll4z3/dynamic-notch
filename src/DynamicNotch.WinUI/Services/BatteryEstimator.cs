using Windows.Devices.Power;
using Windows.System.Power;
using P = DynamicNotch.Design.ProgressPalette.Pill;

namespace DynamicNotch.Services;

/// <summary>
/// Battery time estimates for the battery pill's hover detail ("2h 10m left", "full in 38m"): Windows' own estimate
/// (time to empty on battery; time to full from the charge rate while charging), averaged over the last
/// <see cref="P.EstimateSamples"/> readings. Until at least <see cref="P.EstimateMinSamples"/> readings agree to within
/// <see cref="P.EstimateSpread"/> it says "calculating…". Readings come from battery report updates (event-driven) and,
/// at most every <see cref="MinGap"/>, when the detail is asked for: nothing polls in the background.
/// </summary>
public static class BatteryEstimator
{
    private static readonly List<double> _minutes = new();
    private static bool? _charging;
    private static DateTime _last = DateTime.MinValue;
    private static readonly TimeSpan MinGap = TimeSpan.FromSeconds(15);

    /// <summary>Takes a reading (the battery report changed, or the detail is shown).</summary>
    public static void Sample(bool charging, bool force = false)
    {
        if (_charging != charging) { _minutes.Clear(); _charging = charging; }
        var now = DateTime.UtcNow;
        if (!force && now - _last < MinGap) return;
        _last = now;
        double? m = Read(charging);
        if (m is not { } v) return;
        _minutes.Add(v);
        if (_minutes.Count > P.EstimateSamples) _minutes.RemoveAt(0);
    }

    private static double? Read(bool charging)
    {
        try
        {
            if (!charging)
            {
                var left = PowerManager.RemainingDischargeTime;
                return left > TimeSpan.Zero && left < TimeSpan.FromDays(2) ? left.TotalMinutes : null;
            }
            var r = Battery.AggregateBattery.GetReport();
            if (r.ChargeRateInMilliwatts is int rate && rate > 0 && r.FullChargeCapacityInMilliwattHours is int full &&
                r.RemainingCapacityInMilliwattHours is int remaining && full > remaining)
                return (double)(full - remaining) / rate * 60;
        }
        catch { }
        return null;
    }

    /// <summary>The averaged estimate in minutes, or null while it isn't stable yet.</summary>
    public static double? StableMinutes(bool charging)
    {
        if (_charging != charging || _minutes.Count < P.EstimateMinSamples) return null;
        var recent = _minutes.TakeLast(P.EstimateMinSamples).ToList();
        double avg = _minutes.Average();
        if (avg <= 0 || (recent.Max() - recent.Min()) / avg > P.EstimateSpread) return null;
        return avg;
    }

    /// <summary>"2h 10m" / "38m".</summary>
    public static string Short(double minutes)
    {
        var t = TimeSpan.FromMinutes(Math.Max(1, Math.Round(minutes)));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" : $"{t.Minutes}m";
    }

    /// <summary>"2 hours 10 minutes" (for screen readers).</summary>
    public static string Spoken(double minutes)
    {
        var t = TimeSpan.FromMinutes(Math.Max(1, Math.Round(minutes)));
        int h = (int)t.TotalHours, m = t.Minutes;
        string Unit(int n, string w) => $"{n} {w}{(n == 1 ? "" : "s")}";
        return h > 0 ? (m > 0 ? $"{Unit(h, "hour")} {Unit(m, "minute")}" : Unit(h, "hour")) : Unit(Math.Max(1, m), "minute");
    }
}
