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
    public const double Entrance = 8, Page = 6, Overlay = 8, Popup = 6, PopupPanel = 4, Popover = 6, Pill = 5, Collapsed = 3,
                        ClaudeStrip = 3, StripText = 2.5, MusicMorph = 5, Item = 5, Usage = 6, AskSwap = 6, AskTurn = 4, SoftArt = 6;

    /// <summary>The factor for a strength setting (subtle | standard | strong).</summary>
    public static double Factor(string? strength) => strength switch { "subtle" => Subtle, "strong" => Strong, _ => Standard };
}
