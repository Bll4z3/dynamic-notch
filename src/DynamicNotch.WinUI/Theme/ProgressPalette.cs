using DynamicNotch.Animation;
using Windows.UI;

namespace DynamicNotch.Design;

/// <summary>
/// Colours, thresholds and timings for every progress indicator (<see cref="Views.ProgressIndicator"/>: the battery,
/// Claude usage and device indicators, ring and pill styles). Tweak them here: nothing else hard-codes them.
/// <para>
/// The colour follows the value smoothly: around each threshold the two neighbouring colours blend over
/// <see cref="BlendWidth"/> percentage points (centred on the threshold) instead of switching at one value.
/// </para>
/// </summary>
public static class ProgressPalette
{
    // ---- Colours (chosen for the notch's black background) ----
    public static readonly Color Good = Color.FromArgb(0xFF, 0x32, 0xD7, 0x4B);
    public static readonly Color Warn = Color.FromArgb(0xFF, 0xFF, 0xB0, 0x20);
    public static readonly Color Bad = Color.FromArgb(0xFF, 0xFF, 0x45, 0x3A);
    /// <summary>The notch's own battery while plugged in (whatever the level).</summary>
    public static Color Charging => Theme.ChargingColor;

    // ---- Thresholds (%) ----
    /// <summary>Battery, high is good: ≥ <see cref="BatteryOk"/> green, ≥ <see cref="BatteryLow"/> amber, below it red.</summary>
    public const double BatteryLow = 20, BatteryOk = 50;
    /// <summary>Claude usage, low is good: below <see cref="UsageWarn"/> green, below <see cref="UsageHigh"/> amber, from it red.</summary>
    public const double UsageWarn = 50, UsageHigh = 80;
    /// <summary>How many percentage points each colour change blends across (centred on its threshold).</summary>
    public const double BlendWidth = 8;

    // ---- Timings (ms) ----
    /// <summary>A value change: the fill / arc and its colour move together over this long (ease-out).</summary>
    public const int ValueMs = 400;
    /// <summary>Plugging in / unplugging: the cross-fade to and from <see cref="Charging"/>.</summary>
    public const int ChargeMs = 300;
    /// <summary>Settings ▸ Progress style changed: the cross-fade and scale between the two styles.</summary>
    public const int StyleSwitchMs = 250;
    /// <summary>The outgoing style shrinks to (and the incoming one grows from) this scale.</summary>
    public const double StyleSwitchScale = 0.85;

    /// <summary>Three colours from 0% up and the two thresholds between them.</summary>
    public readonly record struct Scheme(Color Low, Color Mid, Color High, double T1, double T2);

    public static readonly Scheme Battery = new(Bad, Warn, Good, BatteryLow, BatteryOk);
    public static readonly Scheme Usage = new(Good, Warn, Bad, UsageWarn, UsageHigh);

    /// <summary>The blend factor across one threshold (0 = the colour below, 1 = the colour above).</summary>
    public static double Mix(double percent, double threshold) => Math.Clamp((percent - threshold) / BlendWidth + 0.5, 0, 1);

    /// <summary>The colour for a value (the same blend the compositor draws).</summary>
    public static Color ColorFor(Scheme s, double percent)
    {
        var lowMid = Lerp(s.Low, s.Mid, Mix(percent, s.T1));
        return Lerp(lowMid, s.High, Mix(percent, s.T2));
    }

    public static Color Lerp(Color a, Color b, double t) => Color.FromArgb(
        (byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    // =============================================================================================================
    // Pill style (Settings ▸ Customisation ▸ Progress style ▸ Pill): every size, opacity, timing and threshold.
    // =============================================================================================================

    /// <summary>The level as a colour band (the pill's tint and text). Bands change with <see cref="Hysteresis"/>.</summary>
    public enum Band { Good, Warn, Bad }

    /// <summary>A band only changes once the value is this many points past the threshold (no flicker at 49 ↔ 50).</summary>
    public const double Hysteresis = 2;

    /// <summary>The band for a value, staying in <paramref name="current"/> while the value is within the hysteresis.</summary>
    public static Band BandFor(Scheme s, double percent, Band? current)
    {
        Band Raw(double p) => s.Low == Good
            ? (p < s.T1 ? Band.Good : p < s.T2 ? Band.Warn : Band.Bad)    // usage: low is good
            : (p >= s.T2 ? Band.Good : p >= s.T1 ? Band.Warn : Band.Bad); // battery: high is good
        var raw = Raw(percent);
        if (current is not { } cur || cur == raw) return raw;
        // Still within the hysteresis of the current band's edge: stay.
        return Raw(percent + Hysteresis) == cur || Raw(percent - Hysteresis) == cur ? cur : raw;
    }

    public static Color ColorOf(Band b) => b switch { Band.Good => Good, Band.Warn => Warn, _ => Bad };

    /// <summary>Pill sizes, opacities and timings. Sizes are for the closed notch (ring size <see cref="Theme.NotchRingSize"/>)
    /// and scale with the indicator's size (the open header's are bigger) and with the notch scale.</summary>
    public static class Pill
    {
        // ---- Look ----
        /// <summary>The % font size at the closed notch's size (the open header scales it up with the ring size).</summary>
        public const double FontSize = 12;
        /// <summary>Above this ring size the indicator is a big gauge (the Claude Usage page): its font is the size × this.</summary>
        public const double BigFontPerSize = 0.24;
        /// <summary>Horizontal / vertical padding, as a fraction of the font size (8 / 12 and 4 / 12 DIP at 12 px): the capsule
        /// hugs its number so it adds as little width to the closed notch as possible.</summary>
        public const double PadX = 8.0 / 12, PadY = 4.0 / 12;
        /// <summary>The digits' ink height (tight line bounds) as a fraction of the font size: the capsule fits the text.</summary>
        public const double TextHeight = 0.74;
        /// <summary>Gap between the glyph / label and the number, and around the "·" of the hover detail (× font size).</summary>
        public const double Gap = 0.3;
        /// <summary>The bolt / check / device glyph size relative to the font size.</summary>
        public const double GlyphScale = 0.95;
        /// <summary>The hover detail ("· 2h 10m left") opacity, in the status colour.</summary>
        public const double DetailOpacity = 0.75;

        // ---- Tint (the status colour behind the text) ----
        public const double TintOpacity = 0.16;
        /// <summary>A value change: the tint brightens to this and back.</summary>
        public const double FlashOpacity = 0.28;
        public const int FlashMs = 500;
        /// <summary>A Claude usage window reset: a stronger green flash.</summary>
        public const double ResetFlashOpacity = 0.40;
        public const int ResetFlashMs = 700;
        /// <summary>Critical: the tint breathes up to this, one breath every <see cref="Motion.ChargePulsePeriod"/> (2.4 s).</summary>
        public const double BreatheOpacity = 0.26;
        /// <summary>Critical thresholds: battery below this (not charging), Claude usage at or above this.</summary>
        public const double CriticalBattery = 10, CriticalUsage = 95;
        /// <summary>Colour changes (tint and text together).</summary>
        public const int ColorMs = 400;

        // ---- The number ----
        /// <summary>The rolling number: the old value slides out, the new one in (up when rising, down when falling).</summary>
        public const int RollMs = 320;

        // ---- Hover expansion ----
        /// <summary>The capsule widening to show the detail (spring: response s, damping ratio).</summary>
        public static readonly SpringPreset Expand = SpringPreset.FromResponse(0.34, 0.86);
        public static readonly SpringPreset Shrink = SpringPreset.FromResponse(0.28, 1.0);
        /// <summary>The open header's time and date fade out while a header pill is widened, and back in this long after it
        /// starts narrowing (so they never slide back under it).</summary>
        public const int HeaderTextBackMs = 220;
        /// <summary>While expanded the detail refreshes this often (time estimates, countdowns).</summary>
        public const int DetailRefreshMs = 1000;

        // ---- Charging ----
        /// <summary>The bolt pulses with the charging glow: its opacity between this and 1.</summary>
        public const double BoltPulseMin = 0.55;
        /// <summary>Full and still plugged in: the glow breathes this much slower and dimmer.</summary>
        public const double FullGlowSlowdown = 2, FullGlowMin = 0.08, FullGlowMax = 0.25;
        /// <summary>Around a pill the glow is one soft ellipse this much wider than the capsule (plus the usual halo margin).</summary>
        public const double GlowWidthScale = 1.15;

        // ---- Press ----
        public const float PressScale = 0.94f;
        public const int PressMs = 90;
        public static readonly SpringPreset Release = SpringPreset.FromResponse(0.3, 0.55);

        // ---- Show / hide (auto-hide) ----
        /// <summary>Hidden pills fade out over this while the items around them slide over.</summary>
        public const int HideSlideMs = 320;

        // ---- Claude usage ----
        /// <summary>Auto label: switch to the other limit only once it's this many points closer to running out.</summary>
        public const double AutoSwitchMargin = 2;
        public const int LabelSwapMs = 160;

        // ---- Reduced motion / performance mode ----
        /// <summary>Simple fades and eases instead of springs, breathing and flashes.</summary>
        public const int ReducedMs = 150;

        // ---- Battery time estimate ----
        /// <summary>Estimates are averaged over this many readings…</summary>
        public const int EstimateSamples = 6;
        /// <summary>…and shown once at least this many agree to within <see cref="EstimateSpread"/> (else "calculating…").</summary>
        public const int EstimateMinSamples = 3;
        public const double EstimateSpread = 0.35;
    }
}
