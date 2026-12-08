using DynamicNotch.Animation;
using DynamicNotch.Design;

namespace DynamicNotch.Views;

/// <summary>
/// Every motion value of the Phone page's thread, in one place to tweak. Springs go through the app's
/// <see cref="Motion.Tune"/> like every other spring, so Settings ▸ Customisation ▸ Motion (animation style and speed)
/// applies; plain durations are scaled the same way by <see cref="Ms"/>. In performance mode, or with Windows "Animation
/// effects" off, everything falls back to a quick fade with no springs, glides or stagger (<see cref="Plain"/>).
/// </summary>
public static class PhoneMotion
{
    // ---- A bubble arriving -----------------------------------------------------------------------------------------
    /// <summary>Light damping: settles with a hint of overshoot, no visible bounce.</summary>
    public static readonly SpringPreset Arrive = SpringPreset.FromResponse(0.46, 0.8);
    /// <summary>Slides in from its own side (left = the phone's, right = mine), from this far (DIPs).</summary>
    public const double ArriveSlideX = 22;
    /// <summary>…and rises this much (DIPs) while it comes in.</summary>
    public const double ArriveRiseY = 10;
    public const double ArriveStartScale = 0.92;

    /// <summary>The phone's message replacing its typing bubble: grows from the dots' spot, no slide.</summary>
    public const double FromTypingStartScale = 0.82;

    // ---- Bursts (several at once, e.g. the phone's queue after it reconnects) ----------------------------------------
    /// <summary>Gap between bubbles of a burst (ms at 1x).</summary>
    public const double StaggerMs = 50;
    /// <summary>The longest any bubble of a burst waits (ms at 1x): a big batch doesn't trickle in for seconds.</summary>
    public const double StaggerCapMs = 350;

    // ---- Bubbles making room / regrouping ---------------------------------------------------------------------------
    /// <summary>Existing bubbles glide to their new place (implicit Offset animation, ms at 1x).</summary>
    public const double GlideMs = 340;
    /// <summary>A bubble's corners changing shape as a neighbour joins its group: a cross-fade (ms at 1x).</summary>
    public const double CornerFadeMs = 180;
    /// <summary>Spacing inside a group and between groups (DIPs).</summary>
    public const double GroupedGap = 2, GroupGap = 8;
    /// <summary>Corner radii: the round outer corner, a corner where a group's bubbles meet, the tail of a group's last bubble.</summary>
    public const double CornerRound = 14, CornerJoined = 5, CornerTail = 2;

    // ---- Typing bubble ---------------------------------------------------------------------------------------------
    public static readonly SpringPreset TypingIn = SpringPreset.FromResponse(0.38, 0.86);
    public const double TypingStartScale = 0.7;
    /// <summary>Fade-out when typing stops (or a message replaces it: then it cross-fades with the message), ms at 1x.</summary>
    public const double TypingOutMs = 160;
    /// <summary>One cycle of the dots' pulse, and the delay between the dots (ms at 1x).</summary>
    public const double DotPeriodMs = 1150, DotStaggerMs = 170;

    // ---- "New message ↓" pill and scrolling ---------------------------------------------------------------------------
    public static readonly SpringPreset NewPillIn = Motion.Pop;
    /// <summary>How close to the bottom (DIPs) still counts as "at the bottom" (new messages then scroll into view).</summary>
    public const double BottomSlack = 24;

    // ---- Fallback ----------------------------------------------------------------------------------------------------
    /// <summary>Performance mode or Windows animations off: a quick fade, nothing else.</summary>
    public const double PlainFadeMs = 120;

    /// <summary>True in performance mode or with Windows "Animation effects" off (the plain fallback).</summary>
    public static bool Plain => Motion.LowPower || !Anim.Enabled;

    /// <summary>A duration in ms, scaled like the springs by the animation style and speed settings.</summary>
    public static TimeSpan Ms(double ms)
    {
        double feel = Motion.Feel switch { "snappy" => 0.72, "bouncy" => 0.95, "calm" => 1.35, "reduced" => 0.6, _ => 1 };
        return TimeSpan.FromMilliseconds(Math.Max(1, ms * feel / (Motion.Speed * Motion.DevSlowdown)));
    }
}
