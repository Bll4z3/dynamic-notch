using DynamicNotch.Animation;
using DynamicNotch.Design;
using Windows.UI;

namespace DynamicNotch.Views;

/// <summary>
/// Every tuning value of the page navigator (the open notch's footer bar) in one place, to tweak the feel. Sizes are
/// DIPs before the notch scale (Settings ▸ Customisation ▸ Size scales the whole notch, so they scale with it).
/// Springs are <see cref="SpringPreset"/>s: FromResponse(response in seconds, damping ratio); lower damping = bouncier,
/// longer response = slower. They go through the app's Animation style and speed like every other spring.
/// </summary>
public static class NavigatorTuning
{
    // ---- Open bar: buttons --------------------------------------------------------------------------------
    /// <summary>One button's hit target (the open bar is exactly one button tall).</summary>
    public const double ButtonWidth = 42, ButtonHeight = 36;
    /// <summary>Space between neighbouring buttons.</summary>
    public const double ButtonGap = 6;
    /// <summary>Page icon size.</summary>
    public const double IconSize = 20;
    /// <summary>Extra hover area either side of the bar.</summary>
    public const double HitPadding = 10;
    /// <summary>How far below the footer row's centre the bar sits (clear of the pages' content above it).</summary>
    public const double FooterNudgeDown = 4;

    // ---- Bar ----------------------------------------------------------------------------------------------
    /// <summary>The bar's fill (near-black, a touch lifted off the notch's pure black so the bar reads as a surface).</summary>
    public static readonly Color BarColor = Color.FromArgb(0xFF, 0x0E, 0x0E, 0x11);
    /// <summary>The bar's hairline border: white at ~8%.</summary>
    public static readonly Color BarBorderColor = Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF);
    public const double BarBorderThickness = 0.5;

    // ---- Closed (not hovered): a small capsule of dots -----------------------------------------------------
    public const double DotSize = 6;
    /// <summary>The one spacing of the closed form: the clear gap between EVERY pair of neighbours, dot or pill. The pill
    /// takes its own wider slot and the dots around it move apart, so it never eats into a neighbouring gap.</summary>
    public const double DotGap = 8;
    /// <summary>Centre-to-centre distance of two neighbouring plain dots (derived: one dot plus one gap).</summary>
    public const double DotPitch = DotSize + DotGap;
    /// <summary>The current page's dot is the selection pill, squeezed to this width.</summary>
    public const double ActiveDotWidth = 16;
    public const double ClosedBarHeight = 16, ClosedBarPadding = 7;
    public static readonly Color DotColor = Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF);
    /// <summary>The selection pill as a dot: bright, so it reads as "you are here".</summary>
    public static readonly Color ActiveDotColor = Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF);

    // ---- Opening on hover ---------------------------------------------------------------------------------
    /// <summary>Dots → bar: a soft spring with a little overshoot.</summary>
    public static readonly SpringPreset Open = SpringPreset.FromResponse(0.42, 0.78);
    /// <summary>Bar → dots: no overshoot.</summary>
    public static readonly SpringPreset Close = SpringPreset.FromResponse(0.36, 1.0);
    /// <summary>After the pointer leaves, the bar waits this long before closing (longer after a touch, which has no hover).</summary>
    public const double CloseDelayMs = 250, TouchCloseDelayMs = 2500;

    // ---- Selection pill -----------------------------------------------------------------------------------
    /// <summary>The pill sits this far inside its button on every side (so its ends stay concentric with the bar's).</summary>
    public const double PillInset = 3;
    /// <summary>Pill fill: white at ~16%.</summary>
    public static readonly Color PillColor = Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF);
    /// <summary>Pill fill with "Tint page navigator" on: the accent at ~35%.</summary>
    public const byte PillAccentAlpha = 0x59;
    /// <summary>The pill's top-lit hairline: white at ~14% along the top, fading out by <see cref="PillBorderFadeAt"/>.</summary>
    public static readonly Color PillBorderColor = Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF);
    public const double PillBorderThickness = 0.5;
    public const float PillBorderFadeAt = 0.65f;

    // ---- Jelly: each edge has its own spring ---------------------------------------------------------------
    /// <summary>The edge on the side the pill moves towards: fast and stiff.</summary>
    public static readonly SpringPreset LeadEdge = SpringPreset.FromResponse(0.30, 0.74);
    /// <summary>The other edge trails: slower and looser, so the pill stretches, then the back catches up with a wobble.</summary>
    public static readonly SpringPreset TrailEdge = SpringPreset.FromResponse(0.56, 0.60);
    /// <summary>Squash while stretched: height = rest height − Clamp((width − rest width) / Divisor, 0, Max).</summary>
    public const double SquashDivisor = 10, SquashMax = 7;

    // ---- Hover pill and tooltip ---------------------------------------------------------------------------
    /// <summary>The fainter pill that follows the pointer: white at ~6%, ~12% while pressed.</summary>
    public static readonly Color HoverPillColor = Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF);
    public static readonly Color HoverPillPressedColor = Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF);
    public static readonly SpringPreset HoverSlide = SpringPreset.FromResponse(0.32, 0.86);
    /// <summary>Hover pill / tooltip fades.</summary>
    public const double HoverFadeInMs = 160, HoverFadeOutMs = 180;
    /// <summary>Tooltip label: a small rounded chip above the hovered icon (below would be outside the notch's clip).</summary>
    public static readonly Color TooltipColor = Color.FromArgb(0xF2, 0x22, 0x22, 0x27);
    public static readonly Color TooltipBorderColor = Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF);
    public const double TooltipRadius = 7, TooltipFontSize = 11, TooltipGap = 6;
    public const double TooltipPadX = 8, TooltipPadY = 3;
    /// <summary>The tooltip grows from this scale as it fades in.</summary>
    public const float TooltipStartScale = 0.9f;
    public const float TooltipScaleDamping = 0.6f;
    public const double TooltipScalePeriodMs = 45;
    /// <summary>A beat before the tooltip first appears (sliding between icons once it's up has no delay).</summary>
    public const double TooltipAppearDelayMs = 120;
    /// <summary>After it has been hidden this long, the tooltip / hover pill appears in place instead of sliding from the last icon.</summary>
    public const double TooltipForgetMs = 250;

    // ---- Icons --------------------------------------------------------------------------------------------
    public const float IconActiveOpacity = 1f, IconInactiveOpacity = 0.45f, IconHoverOpacity = 0.75f;
    public const double IconFadeMs = 200;
    /// <summary>Icons grow from this scale as the bar opens (and emerge from their dots).</summary>
    public const double IconClosedScale = 0.4;
    /// <summary>The "pop" when an icon is selected: scale dips, overshoots, settles (with a small tilt).</summary>
    public const double PopMs = 450;
    public const float PopDipScale = 0.7f, PopPeakScale = 1.2f;
    public const float PopDipAngle = -8f, PopPeakAngle = 3f;
    /// <summary>Where in the pop (0..1) the dip and the peak land.</summary>
    public const float PopDipAt = 0.15f, PopPeakAt = 0.55f;

    // ---- Press / touch feedback ---------------------------------------------------------------------------
    /// <summary>The pressed button squashes to this, quickly…</summary>
    public const float PressScale = 0.86f;
    public const double PressMs = 90;
    /// <summary>…and springs back with a bounce on release.</summary>
    public const float ReleaseDamping = 0.42f;
    public const double ReleasePeriodMs = 40;
    /// <summary>The pill under the pressed icon (selection or hover) shrinks by this fraction while held.</summary>
    public const double PillPressShrink = 0.08;
    public static readonly SpringPreset PillPress = SpringPreset.FromResponse(0.2, 0.9);
    public static readonly SpringPreset PillRelease = SpringPreset.FromResponse(0.38, 0.5);
    /// <summary>A soft light fades in over the whole pill while held and fades out on release. It's the pill's own size and
    /// shape; held, it undoes the button's squash so it still matches the pill under it.</summary>
    public const float BloomPeakOpacity = 0.16f, BloomHeldScale = (float)((1 - PillPressShrink) / PressScale);
    public const double BloomInMs = 160, BloomOutMs = 420;

    // ---- Badge --------------------------------------------------------------------------------------------
    public const double BadgeSize = 7, BadgeRingThickness = 1.5;
    public const float BadgeDamping = 0.55f;
    public const double BadgePeriodMs = 45, BadgeOutMs = 140;

    // ---- Focus ring ---------------------------------------------------------------------------------------
    public const double FocusRingThickness = 1.5;

    // ---- Wheel / touchpad ---------------------------------------------------------------------------------
    /// <summary>Small (touchpad) deltas add up until they reach this; a mouse wheel notch is 120.</summary>
    public const int WheelThreshold = 40;
    /// <summary>After a page switch, the wheel waits this long before the next.</summary>
    public const int WheelCooldownMs = 180;
    /// <summary>A touchpad gesture has ended once no delta arrived for this long (one gesture = one page).</summary>
    public const int WheelGestureGapMs = 140;

    // ---- Reduced motion -----------------------------------------------------------------------------------
    /// <summary>Performance mode or reduced motion: every spring becomes this short critically damped one (no stretch, no bounce).</summary>
    public static readonly SpringPreset ReducedSpring = SpringPreset.FromResponse(0.2, 1.0);
    /// <summary>Plain fades in reduced motion.</summary>
    public const double ReducedMs = 150;

    private static readonly Windows.UI.ViewManagement.UISettings? Ui = TryUi();
    private static Windows.UI.ViewManagement.UISettings? TryUi() { try { return new(); } catch { return null; } }

    /// <summary>
    /// True when the navigator uses short plain motion instead of springs: performance mode is on, the app's Animation
    /// style is "Reduced", or Windows animations are off (UISettings.AnimationsEnabled, plus the app's own reading of the
    /// same setting). Read at every animation start, so switching either takes effect on the next move.
    /// </summary>
    public static bool Reduced
    {
        get
        {
            if (Motion.LowPower || !Anim.Enabled || Motion.Feel == "reduced") return true;
            try { return Ui != null && !Ui.AnimationsEnabled; } catch { return false; }
        }
    }
}
