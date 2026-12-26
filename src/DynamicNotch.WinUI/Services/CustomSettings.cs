using DynamicNotch.Design;

namespace DynamicNotch.Services;

/// <summary>
/// Everything in Settings ▸ Customisation (persisted inside settings.json as "Custom"). Plain values only,
/// so it round-trips through JSON (export / import).
/// <see cref="Sanitize"/> clamps anything a hand-edited or imported file could get wrong.
/// </summary>
public sealed class CustomSettings
{
    // ---- Accent ----
    /// <summary>Preset id (see <see cref="AccentPresets"/>) or "custom".</summary>
    public string AccentPreset { get; set; } = "pink";
    public string CustomAccent { get; set; } = "#FF375F";
    public List<string> RecentColors { get; set; } = new();
    public bool MatchWindowsAccent { get; set; }
    public bool FollowAlbumColor { get; set; }

    // ---- Shape ----
    public double CornerRadius { get; set; } = Theme.DefaultCornerRadius;
    public double TileRadius { get; set; } = Theme.DefaultCornerRadiusSmall;
    public bool LinkTileRadius { get; set; } = true;
    /// <summary>Button roundness, 0..1: 1 = full pills (default), 0 = softly squared buttons and segmented controls.</summary>
    public double ButtonRoundness { get; set; } = 1.0;

    // ---- Motion ----
    /// <summary>smooth (default), snappy, bouncy, calm, reduced.</summary>
    public string MotionFeel { get; set; } = "smooth";
    public double MotionSpeed { get; set; } = 1.0;
    /// <summary>Soft blur that follows the animations while things move (off in performance mode; docs/BLUR-PLAN.md).</summary>
    public bool MotionBlur { get; set; } = true;
    /// <summary>subtle, standard (default), strong.</summary>
    public string MotionBlurStrength { get; set; } = "standard";
    /// <summary>How the open notch changes page: depth (default: the old page recedes, the new one glides into focus),
    /// slide (the original full-width pager) or smooth (the old page softly fades back, the new one comes into focus).</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(PageTransitionConverter))]
    public string PageTransition { get; set; } = "depth";

    // ---- Notch look ----
    public double Highlight { get; set; } = Theme.DefaultHighlight;
    public double ShadowIntensity { get; set; } = 1.0;
    public bool GlowEnabled { get; set; } = true;
    public double GlowIntensity { get; set; } = 1.0;
    /// <summary>The media player's glow pulses with whatever is playing (system audio loopback).</summary>
    public bool MusicReactiveGlow { get; set; } = true;
    /// <summary>The music-reactive glow's look: visualiser (default, every effect), club (bigger punches, shockwaves and
    /// drops) or chill (the album-art glow, the vocal aurora and a gentle bass only).</summary>
    public string GlowStyle { get; set; } = "visualiser";
    /// <summary>How readily beats and onsets trigger (0..1).</summary>
    public double BeatSensitivity { get; set; } = 0.5;
    /// <summary>The music glow's effect groups.</summary>
    public bool GlowKick { get; set; } = true;
    public bool GlowBass { get; set; } = true;
    public bool GlowSnare { get; set; } = true;
    public bool GlowVocal { get; set; } = true;
    public bool GlowSparkles { get; set; } = true;
    public bool GlowDrops { get; set; } = true;
    /// <summary>Live analysis overlay on the media page (levels and onset flashes).</summary>
    public bool GlowDebug { get; set; }
    /// <summary>bars (default), wave, off.</summary>
    public string Visualizer { get; set; } = "bars";
    /// <summary>album (default) or accent.</summary>
    public string GlowSource { get; set; } = "album";
    public double NotchScale { get; set; } = 1.0;
    /// <summary>The page navigator's selection pill takes the accent colour (off: a soft white pill).</summary>
    public bool NavigatorAccentTint { get; set; }
    /// <summary>Collapsed visualiser colour: accent (default) or white.</summary>
    public string VisualizerColor { get; set; } = "accent";

    // ---- Lyrics ----
    /// <summary>The closed notch shows the line being sung (not in minimal mode).</summary>
    public bool LyricsOnClosedNotch { get; set; } = true;
    /// <summary>Words light up one by one as they're sung (off: the whole line lights at once).</summary>
    public bool LyricsWordByWord { get; set; } = true;
    /// <summary>Lyrics panel text size, as a multiple of the default (0.8..1.3).</summary>
    public double LyricsTextSize { get; set; } = 1.0;
    /// <summary>Sync offset in ms: positive shows the lyrics later, negative sooner.</summary>
    public int LyricsOffsetMs { get; set; }
    /// <summary>Soft album-coloured glow on the current line and the word being sung (0 = none, 1 = default, up to 2).</summary>
    public double LyricsGlow { get; set; } = 1.0;

    // ---- Claude usage rings (next to the battery ring) ----
    /// <summary>Show the weekly limit's ring.</summary>
    public bool UsageRingWeekly { get; set; }
    /// <summary>Show the 5-hour session's ring.</summary>
    public bool UsageRingFiveHour { get; set; }
    /// <summary>Where the rings show: closed (the closed notch), open (the open notch's header) or both.</summary>
    public string UsageRingPlace { get; set; } = "both";
    /// <summary>Which limit the closed notch's usage indicator shows: auto (whichever is closer to running out), fivehour
    /// or weekly. The open notch's header always shows both.</summary>
    public string UsageClosedShows { get; set; } = "auto";
    /// <summary>When the battery shows (closed and open notch): always, below50, below20, charginglow (charging or below 20%).</summary>
    public string BatteryShow { get; set; } = "always";
    /// <summary>A tiny glyph before the % at amber (•) and red (!) levels, for colour-blind friendliness.</summary>
    public bool ColorBlindGlyphs { get; set; }

    /// <summary>Claude usage indicators are on (either limit; the closed notch shows one, the header both).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool UsageOn => UsageRingFiveHour || UsageRingWeekly;

    // ---- Progress indicators (battery, Claude usage, devices) ----
    /// <summary>ring (default) or pill: every progress indicator follows it.</summary>
    public string ProgressStyle { get; set; } = "ring";

    // ---- Collapsed notch ----
    public bool ShowBatteryRing { get; set; } = true;
    public bool ShowClock { get; set; } = true;
    public bool ShowDate { get; set; }
    /// <summary>system (default), 12, 24.</summary>
    public string ClockFormat { get; set; } = "system";

    // ---- Behaviour ----
    public int HoverDelayMs { get; set; } = Motion.HoverExpandDelayMs;
    public int CollapseDelayMs { get; set; } = Motion.HoverCollapseDelayMs;
    /// <summary>Hovering doesn't open the notch; a click does (closing is unchanged).</summary>
    public bool ClickToOpen { get; set; }
    /// <summary>primary (default) or mouse (the monitor under the pointer at start-up / display change).</summary>
    public string Monitor { get; set; } = "primary";

    // ---- Performance ----
    /// <summary>auto (default: Low power on battery saver and in remote sessions), standard, low.</summary>
    public string PerformanceMode { get; set; } = "auto";

    public CustomSettings Clone()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(this);
        return System.Text.Json.JsonSerializer.Deserialize<CustomSettings>(json)!;
    }

    /// <summary>Clamps every value into its safe range and fills anything missing.</summary>
    public CustomSettings Sanitize()
    {
        static double C(double v, double lo, double hi, double def) => double.IsFinite(v) ? Math.Clamp(v, lo, hi) : def;
        static string Pick(string? v, string def, params string[] allowed) => v != null && allowed.Contains(v) ? v : def;
        AccentPreset = AccentPresets.All.Any(p => p.Id == AccentPreset) || AccentPreset == "custom" ? AccentPreset : "pink";
        CustomAccent = ColorUtil.TryParse(CustomAccent, out _) ? CustomAccent : "#FF375F";
        RecentColors = (RecentColors ?? new()).Where(c => ColorUtil.TryParse(c, out _)).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList();
        CornerRadius = C(CornerRadius, Theme.MinCornerRadius, Theme.MaxCornerRadius, Theme.DefaultCornerRadius);
        TileRadius = C(TileRadius, Theme.MinCornerRadiusSmall, Theme.MaxCornerRadiusSmall, Theme.DefaultCornerRadiusSmall);
        ButtonRoundness = C(ButtonRoundness, 0, 1, 1);
        MotionFeel = Pick(MotionFeel, "smooth", "smooth", "snappy", "bouncy", "calm", "reduced");
        MotionSpeed = C(MotionSpeed, 0.5, 1.5, 1);
        MotionBlurStrength = Pick(MotionBlurStrength, "standard", "subtle", "standard", "strong");
        PageTransition = Pick(PageTransition, "depth", "depth", "slide", "smooth");
        Highlight = C(Highlight, 0, 0.2, Theme.DefaultHighlight);
        ShadowIntensity = C(ShadowIntensity, 0, 1.5, 1);
        GlowIntensity = C(GlowIntensity, 0, 1.5, 1);
        Visualizer = Pick(Visualizer, "bars", "bars", "wave", "off");
        GlowSource = Pick(GlowSource, "album", "album", "accent");
        GlowStyle = Pick(GlowStyle, "visualiser", "visualiser", "club", "chill");
        BeatSensitivity = C(BeatSensitivity, 0, 1, 0.5);
        NotchScale = C(NotchScale, 0.85, 1.25, 1);
        VisualizerColor = Pick(VisualizerColor, "accent", "accent", "white");
        ClockFormat = Pick(ClockFormat, "system", "system", "12", "24");
        LyricsTextSize = C(LyricsTextSize, 0.8, 1.3, 1);
        LyricsOffsetMs = (int)C(LyricsOffsetMs, -3000, 3000, 0);
        LyricsGlow = C(LyricsGlow, 0, 2, 1);
        UsageRingPlace = Pick(UsageRingPlace, "both", "closed", "open", "both");
        ProgressStyle = Pick(ProgressStyle, "ring", "ring", "pill");
        UsageClosedShows = Pick(UsageClosedShows, "auto", "auto", "fivehour", "weekly");
        BatteryShow = Pick(BatteryShow, "always", "always", "below50", "below20", "charginglow");
        HoverDelayMs = (int)C(HoverDelayMs, 0, 600, Motion.HoverExpandDelayMs);
        CollapseDelayMs = (int)C(CollapseDelayMs, 150, 2000, Motion.HoverCollapseDelayMs);
        Monitor = Pick(Monitor, "primary", "primary", "mouse");
        PerformanceMode = Pick(PerformanceMode, "auto", "auto", "standard", "low");
        return this;
    }
}

/// <summary>Reads the page change also from a plain switch (true = depth, false = slide), so such a file still loads.</summary>
internal sealed class PageTransitionConverter : System.Text.Json.Serialization.JsonConverter<string>
{
    public override string? Read(ref System.Text.Json.Utf8JsonReader reader, Type type, System.Text.Json.JsonSerializerOptions options) => reader.TokenType switch
    {
        System.Text.Json.JsonTokenType.True => "depth",
        System.Text.Json.JsonTokenType.False => "slide",
        _ => reader.GetString(),
    };
    public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value);
}

public sealed record AccentPreset(string Id, string Name, Windows.UI.Color Color);

public static class AccentPresets
{
    private static Windows.UI.Color C(uint rgb) => Windows.UI.Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    public static readonly AccentPreset[] All =
    {
        new("pink", "Pink", C(0xFF375F)),
        new("red", "Red", C(0xFF453A)),
        new("orange", "Orange", C(0xFF9F0A)),
        new("amber", "Amber", C(0xFFD60A)),
        new("green", "Green", C(0x30D158)),
        new("teal", "Teal", C(0x40C8E0)),
        new("blue", "Blue", C(0x0A84FF)),
        new("indigo", "Indigo", C(0x5E5CE6)),
        new("purple", "Purple", C(0xBF5AF2)),
        new("mono", "Mono White", C(0xF5F5F7)),
    };
}

public static class ColorUtil
{
    public static bool TryParse(string? hex, out Windows.UI.Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        var s = hex.Trim().TrimStart('#');
        if (s.Length == 3) s = string.Concat(s.Select(ch => $"{ch}{ch}"));
        if (s.Length != 6 || !uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out var v)) return false;
        color = Windows.UI.Color.FromArgb(0xFF, (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return true;
    }

    public static string ToHex(Windows.UI.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static (double h, double s, double v) ToHsv(Windows.UI.Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    public static Windows.UI.Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return Windows.UI.Color.FromArgb(0xFF, (byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}
