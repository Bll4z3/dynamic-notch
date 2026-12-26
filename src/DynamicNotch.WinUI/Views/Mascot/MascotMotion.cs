using Windows.UI;

namespace DynamicNotch.Mascots;

/// <summary>
/// Every number of the mascots and the orbit Agents panel, from <c>docs/mascot/nib-mascot-spec.html</c> (the comment block
/// and the code), in one place like <see cref="Views.ClaudeMotion"/>. Lengths are DIPs, times seconds unless named Ms.
/// </summary>
public static class MascotMotion
{
    // ---- Sprites ----
    /// <summary>Sprite tick: 125 ms (8 fps).</summary>
    public const int TickMs = 125;
    /// <summary>Main ghost: 22×20 at S 5 (110×100); orbit agents: 20×18 at S 2 (40×36).</summary>
    public const int MainS = 5, AgentS = 2;
    /// <summary>A state change cross-fades this long; each state stays at least this long (no flicker).</summary>
    public const int CrossFadeMs = 150, MinStateMs = 600;
    /// <summary>Done turns Idle after this; a failed tool shows Error this long (one wobble cycle).</summary>
    public const int DoneHoldMs = 3000, ErrorHoldMs = 2000;

    // ---- Orbit ----
    public const double RX = 118, RY = 58;
    /// <summary>Orbit speed (rad/s) at "normal".</summary>
    public const double OrbitSpeed = 0.22;
    /// <summary>The orbit's centre sits this far above the middle of the orbit area.</summary>
    public const double CentreLift = 6;
    public const double TeamScale = 0.62, AloneScale = 1.12;
    public const double SpawnDur = 1.0, LeaveDur = 0.95;
    /// <summary>Exponential smoothing rates (1/s): re-spacing, ring opacity, main scale, hover highlight / dim.</summary>
    public const double RespaceRate = 1.6, RingRate = 3, MainRate = 3.2, HoverRate = 8;
    /// <summary>The spiral's extra angular speed at the end of a finish.</summary>
    public const double LeaveSpin = 1.6;
    /// <summary>The main ghost's swell on an arrival and the ring flash in the agent's colour.</summary>
    public const double BumpDur = 0.6, BumpAmount = 0.08, FlashDur = 0.9;
    public const double PulsePeriod = 1.6, PingPeriod = 1.8;
    public const double BobAmp = 3, BobFreq = 2.4, BobPhase = 1.7, PulsePhase = 0.33;
    /// <summary>Depth: scale 0.8→1.1, opacity 0.6→1; hover: +15 % and others dimmed by 65 %.</summary>
    public const double DepthScale0 = 0.8, DepthScaleRange = 0.3, DepthOpacity0 = 0.6, DepthOpacityRange = 0.4;
    public const double HoverGrow = 0.15, HoverDim = 0.65;
    /// <summary>Dash patterns (SVG units) and how fast they flow (px/s).</summary>
    public const double RingDashFlow = 6, LineDashFlow = 8;
    public const double LineOpacity = 0.3, LineHoverOpacity = 0.5;
    /// <summary>
    /// Pixel sparks (not in the spec: they replace its pulsing glow ring and arrival flash ring, asked for). Little squares
    /// in the main ghost's colour drift up around it; distances are in its own unscaled DIPs, so they keep to its size.
    /// </summary>
    public const int Sparks = 7;
    public const double SparkPeriod = 2.8, SparkSize = 3.6, SparkSpread = 62, SparkFrom = 34, SparkRise = 84, SparkOpacity = 0.75;
    /// <summary>How many of them there are to see: all while it works, fainter while idle, none asleep (eased at this rate, 1/s).</summary>
    public const double SparkIdle = 0.5, SparkRate = 4;
    /// <summary>An agent arriving: a burst of squares in the agent's colour flies out from the main ghost (DIPs).</summary>
    public const int BurstSparks = 10;
    public const double BurstR0 = 22, BurstGrow = 40, BurstSize = 3, BurstOpacity = 0.9;
    public const double PulseR = 2.5;
    /// <summary>The sparks take the main ghost's colour, easing to a new one at this rate (1/s; ~150 ms, like the sprite's cross-fade).</summary>
    public const double SparkColourRate = 14;
    /// <summary>Tag offset under the agent (× its scale) and the slide-up while it fades in.</summary>
    public const double TagDrop = 12, TagSlide = 6;

    // ---- Panel layout ----
    /// <summary>The Agents panel's content width (CSS content-box: padding comes on top) and the orbit area's height.</summary>
    public const double PanelTeam = 330, PanelAlone = 180, OrbTeam = 200, OrbAlone = 150;
    public const double PanelPadTop = 8, PanelPadX = 10, PanelPadBottom = 10, OrbBleed = 4, PanelGap = 10;
    public const double HeaderFont = 12, HeaderGap = 6, HeaderHeight = 16;
    public const double PanelDur = 0.8, ListDur = 0.7, ListFadeDur = 0.5, RowDur = 0.55, RowFadeDur = 0.45, RowRise = 4;
    public const int RowDelayMs = 180, RowRemoveMs = 700, FinishStaggerMs = 260, AloneAfterMs = 900, SpawnAfterTeamMs = 650;
    /// <summary>List rows: height, font, dot, gap; the list's top border (margin 2, border 1, padding 6).</summary>
    public const double RowHeight = 22, RowFont = 12, RowDot = 7, RowGap = 7, RowPadX = 4, RowRadius = 6;
    public const double ListTopMargin = 2, ListTopBorder = 1, ListTopPad = 6;
    /// <summary>Rows beyond this many scroll inside the list.</summary>
    public const int ListMaxRows = 4;

    // ---- Tag ----
    public const double TagMaxWidth = 128, TagFont = 11, TagLineHeight = 11 * 4.0 / 3, TagPadLeft = 7, TagPadRight = 9, TagPadY = 3, TagDot = 6, TagGap = 6;
    public const double TagLetterSpacing = 0.01; // em
    public const double PingInset = 3, PingStroke = 1.5, PingFrom = 0.5, PingTo = 1.6, PingOpacity = 0.7;
    public const double TagBlur = 6;
    /// <summary>Marquee: hold, scroll at ov/22 s (clamped 1.4–4.5), hold, fade out, jump, fade in; 8 px edge fades.</summary>
    public const double Hold = 1.4, FadeOut = 0.18, FadeIn = 0.22, Edge = 8, ScrollRate = 22, ScrollMin = 1.4, ScrollMax = 4.5;
    /// <summary>The shortest time an agent's action text stays before the next replaces it (as the strip's stage line).</summary>
    public const int TagDwellMs = 1200;

    // ---- Colours ----
    public static readonly Color Ring = C(0x2E, 0x2E, 0x2E);
    public static readonly Color TagFill = Color.FromArgb((byte)Math.Round(0.86 * 255), 26, 26, 26);
    public static readonly Color TagBorder = Color.FromArgb((byte)Math.Round(0.08 * 255), 255, 255, 255);
    public static readonly Color TagText = C(0xE8, 0xE8, 0xE8);
    public static readonly Color Muted = C(0x8A, 0x8A, 0x8A), RowText = C(0xEE, 0xEE, 0xEE), RowHover = C(0x1F, 0x1F, 0x1F), ListBorder = C(0x22, 0x22, 0x22);

    public static Color C(byte r, byte g, byte b) => Color.FromArgb(255, r, g, b);
    public static Color FromArgb(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    // ---- Settings (Settings ▸ Claude Code ▸ Claude page) ----
    /// <summary>Mascot size: ×0.8 / ×1 / ×1.25 on the sprites (the orbit stays 118 × 58).</summary>
    public static double SizeScale { get; private set; } = 1;
    /// <summary>Orbit speed (rad/s): 0.11 / 0.22 / 0.44.</summary>
    public static double Speed { get; private set; } = OrbitSpeed;
    public static bool OrbitMotion { get; private set; } = true;
    public static bool ScrollingTags { get; private set; } = true;
    public static event Action? Changed;

    public static void Apply(Services.AppSettings s)
    {
        double size = s.ClaudeMascotSize switch { "small" => 0.8, "large" => 1.25, _ => 1 };
        double speed = s.ClaudeOrbitSpeed switch { "slow" => OrbitSpeed / 2, "fast" => OrbitSpeed * 2, _ => OrbitSpeed };
        if (size == SizeScale && speed == Speed && s.ClaudeOrbitMotion == OrbitMotion && s.ClaudeScrollingTags == ScrollingTags) return;
        SizeScale = size;
        Speed = speed;
        OrbitMotion = s.ClaudeOrbitMotion;
        ScrollingTags = s.ClaudeScrollingTags;
        Changed?.Invoke();
    }

    // ---- Modes ----
    /// <summary>Windows animations off or the Reduced feel: no orbit movement, instant transitions, static sprites.</summary>
    public static bool Static => DevStatic || !Animation.Anim.Enabled || Design.Motion.Feel == "reduced";
    /// <summary>Performance mode: the orbit at ~30 fps, no sparks, pulse dots, ping or tag blur.</summary>
    public static bool Low => DevLow || Design.Motion.LowPower;
    /// <summary>Dev (the mascot lab's --static / --low): act as if animations were off / performance mode were on.</summary>
    public static bool DevStatic { get; set; }
    public static bool DevLow { get; set; }
}
