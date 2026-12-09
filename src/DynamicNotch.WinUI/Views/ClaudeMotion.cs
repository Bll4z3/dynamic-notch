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
}
