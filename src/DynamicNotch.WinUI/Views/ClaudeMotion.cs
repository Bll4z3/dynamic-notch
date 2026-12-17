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
    /// <summary>The fill: a snappy spring that never jumps, ~2 % overshoot (none at Subtle).</summary>
    public static SpringPreset Fill => Spring(FillBase);
    private static readonly SpringPreset FillBase = SpringPreset.FromResponse(0.6, 0.82);
    /// <summary>The strip arriving on / leaving the closed notch.</summary>
    public static SpringPreset Show => Spring(ShowBase);
    private static readonly SpringPreset ShowBase = SpringPreset.FromResponse(0.42, 0.9);
    /// <summary>The spark ⇄ tick ⇄ alert morph (a little overshoot, no wobble).</summary>
    public static SpringPreset Morph => Spring(MorphBase);
    private static readonly SpringPreset MorphBase = SpringPreset.FromResponse(0.4, 0.72);
    /// <summary>A shimmer pass along the fill (s), down to <see cref="ShimmerPeriodNearDone"/> between 75 % and 100 %, and the rest between passes (s).</summary>
    public const double ShimmerPeriod = 1.6, ShimmerPeriodNearDone = 1.1, ShimmerRest = 0.5;
    /// <summary>The soft glow riding the fill's leading edge: its size (DIPs) and opacity.</summary>
    public const double HeadGlowSize = 12, HeadGlowOpacity = 0.55;
    /// <summary>Entering an attention state: the glow's one-shot "ping" (ms).</summary>
    public const int PingMs = 520;
    /// <summary>The done moment's particles: how far they fly (DIPs) and for how long (ms).</summary>
    public const double ParticleMin = 10, ParticleMax = 18;
    public const int ParticleMs = 600;
    /// <summary>A gentle sideways nudge for an error (low damping, small impulse: ±2 px).</summary>
    public static readonly SpringPreset Nudge = SpringPreset.FromResponse(0.22, 0.42);
    public const double NudgeImpulse = 70;
    /// <summary>The strip leaving after the completion moment: a soft shrink, slower than the quick fade.</summary>
    public static SpringPreset Leave => Spring(LeaveBase);
    private static readonly SpringPreset LeaveBase = SpringPreset.FromResponse(0.38, 1.0);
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

    // ---- The Claude page (open notch) ---------------------------------------------------------------------------
    /// <summary>Session tabs: height, the ring around each tab's logo.</summary>
    public const double TabHeight = 26, TabRing = 16, TabRingThickness = 1.8, TabLogo = 8;
    /// <summary>The context meter's ring.</summary>
    public const double ContextRing = 18, ContextRingThickness = 2.2;
    /// <summary>The subagents card's width (it folds away when there are none).</summary>
    public const double AgentsWidth = 212;
    /// <summary>Task and agent rows: height, the status glyph's box.</summary>
    public const double RowHeight = 22, GlyphBox = 16;
    /// <summary>Done rows fade to this opacity.</summary>
    public const double DoneOpacity = 0.5;
    /// <summary>Rows arriving one after another (ms), capped.</summary>
    public const int RowStaggerMs = 40, RowStaggerCapMs = 280;
    /// <summary>A leaving row's fade before it is taken out (ms), and the glide of the rows that close the gap (ms).</summary>
    public const int RowLeaveMs = 200, RowGlideMs = 300;
    /// <summary>Rows: arriving (rise from below, slight grow), leaving (slide left), the neighbours' push (a spring).</summary>
    public static SpringPreset RowEnter => Spring(RowEnterBase);
    public static SpringPreset RowPush => Spring(RowPushBase);
    private static readonly SpringPreset RowEnterBase = SpringPreset.FromResponse(0.34, 0.86), RowPushBase = SpringPreset.FromResponse(0.36, 0.86);
    public const double RowRise = 4, RowLeaveSlide = 8, RowStartScale = 0.97;
    /// <summary>The page's entrance: task rows cascade in this far apart (s), at most this many staggered.</summary>
    public const double EntranceRowStep = 0.03;
    public const int EntranceRowCap = 6;
    /// <summary>The active task's lane: its tint alpha, the breath's low point and period (s), its glide between rows.</summary>
    public const byte LaneAlpha = 0x17;
    public const double LaneBreathLow = 0.55, LaneBreathPeriod = 2.4;
    public static SpringPreset LaneMove => Spring(LaneMoveBase);
    private static readonly SpringPreset LaneMoveBase = SpringPreset.FromResponse(0.4, 0.84);
    /// <summary>A finished task's strike-through sweep and the label dimming after it.</summary>
    public static SpringPreset Strike => Spring(StrikeBase);
    private static readonly SpringPreset StrikeBase = SpringPreset.FromResponse(0.36, 1.0);
    /// <summary>A fill change on the page's rings (ms) and the running agent's spinner (s per turn).</summary>
    public const int RingFillMs = 450;
    /// <summary>The closed strip: after a wheel step it names the session and its place ("Notch · 2/3") this long (ms);
    /// between equally ranked sessions the most recently active one takes over at most this often (ms).</summary>
    public const int CyclePositionMs = 1800, FocusDwellMs = 4000;
    public const double SpinPeriod = 1.1;

    // ---- Permission prompts (the card that covers the open notch) -----------------------------------------------
    /// <summary>The card's notch width, its padding, and the width inside it.</summary>
    public const double PromptWidth = 600, PromptPadX = Theme.S5, PromptPadTop = Theme.S3 + 2, PromptPadBottom = Theme.S3 + 2;
    public const double PromptInnerWidth = PromptWidth - 2 * PromptPadX;
    /// <summary>The shortest card (the notch never shrinks below the normal open height's feel).</summary>
    public const double PromptMinHeight = 160;
    /// <summary>The command / diff box: compact height, and expanded ("Show more") up to the notch's tallest.</summary>
    public const double PromptCodeCompact = 96, PromptDiffCompact = 132, PromptBodyExpanded = 300;
    /// <summary>The header's logo, the countdown ring around its seconds.</summary>
    public const double PromptLogo = 16, PromptRing = 26, PromptRingThickness = 2.2;
    /// <summary>The countdown turns red for its last seconds.</summary>
    public const double PromptCountdownWarn = 10;
    /// <summary>Buttons fade from this opacity to full when they wake up (ms).</summary>
    public const double PromptAsleepOpacity = 0.35;
    public const int PromptArmFadeMs = 160;
    /// <summary>How close the pointer may be to a button (DIPs) when they wake, and how often to look again while it's there (ms).</summary>
    public const double PromptCursorMargin = 10;
    public const int PromptArmRetryMs = 120;
    /// <summary>The card arriving: it drops this far (DIPs) and grows from this scale about its top, on a gentle settle.</summary>
    public const double CardDrop = 10, CardStartScale = 0.965;
    public static SpringPreset CardIn => Spring(CardInBase);
    private static readonly SpringPreset CardInBase = SpringPreset.FromResponse(0.42, 0.8);
    /// <summary>The entrance blur clearing (DIPs of blur, ms), the edge glow's pulse (s per pulse).</summary>
    public const double CardBlur = 6, CardBlurMs = 220, EdgePulsePeriod = 1.0;
    /// <summary>Switching prompts: the body slides this far in the direction of travel.</summary>
    public const double PromptSwitchSlide = 6;
    /// <summary>After an answer the card stays this long (ms) so its confirm (ripple / tint) is seen; the answer has already gone.</summary>
    public const int ConfirmHoldMs = 160;
    /// <summary>Danger: the card's tint and border.</summary>
    public static readonly Color DangerTint = Color.FromArgb(0x1C, 0xFF, 0x45, 0x3A);
    public static readonly Color DangerBorder = Color.FromArgb(0x8C, 0xFF, 0x45, 0x3A);

    // ---- Questions (AskUserQuestion in the prompt card) ----
    /// <summary>An option card's least height, the header chips' height, the answer box's height, the preview's tallest.</summary>
    public const double QuestionOptionHeight = 44, QuestionChipHeight = 22, QuestionInputHeight = 34, QuestionPreviewMax = 110;

    // ---- Diff preview ----
    public const double DiffRowHeight = 18, DiffFontSize = 11.5, DiffDigitWidth = 7, DiffSignWidth = 14;
    public static readonly Color DiffAddedBack = Color.FromArgb(0x2E, 0x30, 0xD1, 0x58);
    public static readonly Color DiffRemovedBack = Color.FromArgb(0x2E, 0xFF, 0x45, 0x3A);
    public static readonly Color DiffAddedText = Color.FromArgb(0xFF, 0x5E, 0xE0, 0x7E);
    public static readonly Color DiffRemovedText = Color.FromArgb(0xFF, 0xFF, 0x7A, 0x70);

    /// <summary>No loops, no marquee, quick fades: performance mode, Windows animations off or the Reduced feel.</summary>
    public static bool Plain => Motion.LowPower || !Anim.Enabled || Motion.Feel == "reduced";

    /// <summary>A duration under the motion speed setting.</summary>
    public static double Seconds(double s) => s / Math.Max(0.5, Motion.Speed * Motion.DevSlowdown);

    // ---- Intensity (Settings ▸ Claude Code ▸ Animation) --------------------------------------------------------
    /// <summary>Subtle / Standard / Expressive. <see cref="Plain"/> always wins over it.</summary>
    public static ClaudeIntensity Intensity { get; private set; } = ClaudeIntensity.Standard;
    /// <summary>The highlight sweep on the closed strip's fill.</summary>
    public static bool ShimmerEnabled { get; private set; } = true;
    /// <summary>Raised when the intensity or shimmer setting changes.</summary>
    public static event Action? Changed;

    public static void Apply(Services.AppSettings s)
    {
        var i = s.ClaudeAnimationIntensity switch { "subtle" => ClaudeIntensity.Subtle, "expressive" => ClaudeIntensity.Expressive, _ => ClaudeIntensity.Standard };
        if (i == Intensity && s.ClaudeShimmerEnabled == ShimmerEnabled) return;
        Intensity = i;
        ShimmerEnabled = s.ClaudeShimmerEnabled;
        Changed?.Invoke();
    }

    /// <summary>The extras (blur, particles, bloom, hover lift, edge pulse): not at Subtle, never when <see cref="Plain"/>.</summary>
    public static bool Rich => !Plain && Intensity != ClaudeIntensity.Subtle;

    /// <summary>
    /// A spring under the intensity: Subtle never overshoots, Expressive allows a small overshoot on surfaces. An absolute,
    /// idempotent mapping on Morph and Playful springs only (settle and elastic springs are left alone).
    /// </summary>
    public static SpringPreset Spring(SpringPreset p)
    {
        if (Intensity == ClaudeIntensity.Standard) return p;
        double w = Math.Sqrt(p.Stiffness / p.Mass);
        double response = 2 * Math.PI / w, zeta = p.Damping / (2 * Math.Sqrt(p.Stiffness * p.Mass));
        if (zeta >= 0.999 || zeta < 0.65) return p;
        zeta = Intensity == ClaudeIntensity.Subtle ? 1.0 : zeta >= 0.75 ? Math.Min(zeta, 0.78) : zeta;
        return SpringPreset.FromResponse(response, zeta);
    }

    /// <summary>How strong glows and blooms are.</summary>
    public static double GlowScale => Intensity == ClaudeIntensity.Expressive ? 1.25 : 1;
    /// <summary>Particles in the completion burst (none at Subtle).</summary>
    public static int ParticleCount => !Rich ? 0 : Intensity == ClaudeIntensity.Expressive ? 10 : 6;
    /// <summary>How far buttons, tabs and option cards lift on hover (DIPs).</summary>
    public static double HoverLift => Intensity == ClaudeIntensity.Expressive ? 2 : 1.5;
}

public enum ClaudeIntensity { Subtle, Standard, Expressive }
