namespace DynamicNotch.Views;

/// <summary>
/// Every motion-blur number (docs/BLUR-PLAN.md). The blur only follows animations; nothing here changes how anything
/// moves. Radii are in DIPs at the Standard strength: Subtle and Strong scale them, and <see cref="Cap"/> bounds them.
/// </summary>
public static class BlurTuning
{
    // ---- Global ----
    /// <summary>Largest blur any layer ever draws (DIPs), at any strength.</summary>
    public const double Cap = 12;
    /// <summary>Strength factors (Settings ▸ Customisation ▸ Motion ▸ Blur strength).</summary>
    public const double Subtle = 0.6, Standard = 1.0, Strong = 1.4;
    /// <summary>A layer's sprite fades in over the first this-many DIPs of blur, so the blur never shows a faint shift
    /// at a radius near zero.</summary>
    public const double Ramp = 0.75;
    /// <summary>A layer stays shown this long after its spring settles (s), so the last frame is always sharp.</summary>
    public const double Slack = 0.05;
    /// <summary>Item layers reach this far past the item (DIPs), so its edges blur outward too.</summary>
    public const double ItemPad = 6;
    /// <summary>Most item layers (tiles, rows, bubbles, the screenshot) blurring at the same time. More stay sharp.</summary>
    public const int PoolSize = 4;
    /// <summary>The pager blur leaves the Claude page's Agents panel sharp, plus this margin around it (DIPs: its glow
    /// and rings reach a little past the panel). The mascot sprites are never blurred.</summary>
    public const double MascotHoleMargin = 6;
    /// <summary>`--blur-debug`: the faint red tint over each live layer (alpha 0..255).</summary>
    public const byte DebugTintAlpha = 0x38;

    // ---- Per surface (max radius at Standard, DIPs) ----
    /// <summary>
    /// Page slides, iOS-style: a subtle blur (<see cref="Page"/>) shown only while the slide moves fast. The pager layer
    /// is up only while the slide's blur is at least this many DIPs; it fades in above it, so it never pops. Its slow
    /// start and long settle tail draw no backdrop at all (a full-viewport backdrop each frame is heavy on built-in GPUs).
    /// </summary>
    public const double SlideFloor = 1;
    /// <summary>A layer due to show later is shown this much early (s): the start timer can run a frame late.</summary>
    public const double StartLead = 0.02;
    public const double Page = 4;
    public const double Entrance = 8, Overlay = 8, Popup = 6, PopupPanel = 4, Popover = 6, Pill = 5,
                        ClaudeStrip = 3, MusicMorph = 5, Item = 5, Usage = 6, AskSwap = 6, AskTurn = 4, SoftArt = 6;

    // ---- Media page (Phase C) ----
    /// <summary>Track change soft text (technique B, the lyrics' recipe): the sharp text dims by up to this much while its
    /// soft copy takes over…</summary>
    public const double SoftTextDim = 0.85;
    /// <summary>…the soft copy's peak opacity, and how fast it rises with the term (it reaches its peak at 1 / Rise).</summary>
    public const double SoftTextOpacity = 0.95, SoftTextRise = 1.4;
    /// <summary>The soft copy's blur radius at Standard: Base + PerPt × the font size (DIPs), times the term.</summary>
    public const double SoftTextBase = 1, SoftTextPerPt = 0.16;
    /// <summary>The baked soft cover's resolution (px). Its blur is <see cref="SoftArt"/> DIPs at the shown size.</summary>
    public const int SoftArtPx = 160;
    /// <summary>The music layer's side-view area starts this far left of the details column (they slide 22 DIPs left
    /// into the gap; the album art stays outside it).</summary>
    public const double MusicSideMargin = 8;
    /// <summary>The Spotify panel drops in this far as the notch grows over it (the music layer covers the drop).</summary>
    public const double MusicPanelDrop = 12;

    /// <summary>The factor for a strength setting (subtle | standard | strong).</summary>
    public static double Factor(string? strength) => strength switch { "subtle" => Subtle, "strong" => Strong, _ => Standard };
}
