using DynamicNotch.Animation;
using DynamicNotch.Design;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// Every size, colour and motion value of the Claude Code progress strip on the closed notch
/// (<see cref="ClaudeProgressView"/>), in one place like <see cref="PhoneMotion"/>.
/// </summary>
public static class ClaudeMotion
{
    // ---- Colours: one per state ----------------------------------------------------------------------------------
    /// <summary>Working: Claude's terracotta.</summary>
    public static readonly Color Working = Color.FromArgb(0xFF, 0xD9, 0x77, 0x57);
    /// <summary>Waiting for a permission decision: amber, pulsing.</summary>
    public static readonly Color Permission = ProgressPalette.Warn;
    /// <summary>Waiting for the person's answer: a soft lavender that breathes.</summary>
    public static readonly Color Input = Color.FromArgb(0xFF, 0xB4, 0x9C, 0xFF);
    public static readonly Color Error = ProgressPalette.Bad;
    public static readonly Color Done = ProgressPalette.Good;

    // ---- Sizes ---------------------------------------------------------------------------------------------------
    /// <summary>The full strip's width on the closed notch.</summary>
    public const double StripWidth = 384;
    public const double SparkSize = 15;
    /// <summary>Pill style: the bar's length and thickness.</summary>
    public const double BarWidth = 64, BarHeight = 5;
    /// <summary>Ring style: the ring around the spark.</summary>
    public const double RingSize = 22, RingThickness = 2.2;
    public const double Gap = 8;
    public const double TextSize = Theme.FontCaption + 1;
    public const double NumberSize = Theme.FontCaption + 1;
    /// <summary>The fade at the ends of a scrolling stage line.</summary>
    public const double EdgeFade = 14;
    /// <summary>The compact form (beside a timer that has the closed notch).</summary>
    public const double CompactRing = 16, CompactThickness = 2;

    // ---- Motion --------------------------------------------------------------------------------------------------
    /// <summary>The fill: a soft spring that never jumps, with a hint of overshoot.</summary>
    public static readonly SpringPreset Fill = SpringPreset.FromResponse(0.75, 0.9);
    /// <summary>The strip arriving on / leaving the closed notch.</summary>
    public static readonly SpringPreset Show = SpringPreset.FromResponse(0.42, 0.9);
    /// <summary>The spark ⇄ tick ⇄ alert morph.</summary>
    public static readonly SpringPreset Morph = SpringPreset.FromResponse(0.4, 0.62);
    /// <summary>A shimmer pass along the fill (s).</summary>
    public const double ShimmerPeriod = 1.6;
    /// <summary>The spark's slow turn while working (s per turn) and its breath.</summary>
    public const double SparkTurnPeriod = 6, SparkBreathPeriod = 1.8;
    /// <summary>Permission: the amber pulse (s); input: the slower breath (s).</summary>
    public const double PermissionPulse = 1.1, InputBreath = 2.6;
    /// <summary>Colour changes between states (ms).</summary>
    public const int ColorMs = 320;
    /// <summary>Stage text: shortest time a stage stays before the next replaces it (ms), so quick tools don't flicker.</summary>
    public const int StageDwellMs = 1200;
    /// <summary>Marquee: the pause at each end (s) and the scroll speed (DIPs per second).</summary>
    public const double MarqueeHold = 1.6, MarqueeSpeed = 28;
    /// <summary>The completion moment: the flash (ms), the hold before the strip leaves (ms).</summary>
    public const int FlashMs = 520, DoneHoldMs = 2200;
    /// <summary>A failed turn stays this long (ms).</summary>
    public const int ErrorHoldMs = 6000;

    /// <summary>No loops, no marquee, quick fades: performance mode, Windows animations off or the Reduced feel.</summary>
    public static bool Plain => Motion.LowPower || !Anim.Enabled || Motion.Feel == "reduced";

    /// <summary>A duration under the motion speed setting.</summary>
    public static double Seconds(double s) => s / Math.Max(0.5, Motion.Speed * Motion.DevSlowdown);
}
