namespace DynamicNotch.Mascots;

/// <summary>The seven subagent roles, in the spec's ROLES order.</summary>
public enum MascotRole { Researcher, Coder, Explorer, Tester, Planner, Reviewer, General }

/// <summary>The main ghost's eight states, in the spec's STATES order.</summary>
public enum MascotState { Idle, Thinking, Coding, Searching, NeedsYou, Done, Error, Sleeping }

/// <summary>
/// The Nib mascot's sprite data, ported 1:1 from <c>docs/mascot/nib-mascot-spec.html</c> (BODY, TAILS, ITEMS, CODE,
/// laptop(), the seven OUTFITS, ROLES and STATES). Coordinates are in body space; colours are 0xAARRGGBB, 0 = no pixel.
/// Pure data and drawing into a <see cref="PixelCanvas"/>: no WinUI, so the headless dump and self-test can use it.
/// </summary>
public static class MascotData
{
    public static uint Hex(string s) => 0xFF000000u | Convert.ToUInt32(s.TrimStart('#'), 16);

    public static readonly string[] Body =
    {
        "................", "................", "................",
        "......bbbb......", ".....bbbbbb.....", "....bbbbbbbb....", "...bbbbbbbbbb...",
        "...bbhfbbhfbb...", "...bbeebbeebb...", "...bpbbmmbbpb...",
        "..dbbbbbbbbbbd..", "...bbbbbbbbbb...", "...bbbbbbbbbb...",
    };
    /// <summary>Row 13, alternating every 4 ticks.</summary>
    public static readonly string[] Tails = { "...b.bb.bb.bb...", "....bb.bb.bb.b.." };

    public static readonly uint K = Hex("#2C2C2A"), W = Hex("#FFFFFF");
    public static readonly uint Blush = Hex("#F4C0D1");

    public sealed record Item(string[] G, Dictionary<char, uint> M);

    private static Dictionary<char, uint> Map(params (char k, string c)[] e) => e.ToDictionary(p => p.k, p => Hex(p.c));

    public static readonly Item Mag = new(new[] { ".kkk..", "kLwLk.", "kLLLk.", ".kkk..", "....t.", ".....t" },
        new() { ['k'] = Hex("#444441"), ['L'] = Hex("#B5D4F4"), ['w'] = W, ['t'] = Hex("#8C6A3A") });
    public static readonly Item Lantern = new(new[] { ".kk.", "kkkk", "kYYk", "kYYk", "kkkk" }, Map(('k', "#444441")));
    public static readonly Item Wrench = new(new[] { "g.g", "ggg", ".g.", ".g.", ".G." }, Map(('g', "#B4B2A9"), ('G', "#888780")));
    public static readonly Item MapItem = new(new[] { "tBtG", "GrBt", "tGBG", "BtGt" }, Map(('t', "#E8D5A8"), ('B', "#85B7EB"), ('G', "#97C459"), ('r', "#E24B4A")));
    public static readonly Item Pen = new(new[] { "...r", "..r.", ".r..", "k..." }, new() { ['r'] = Hex("#E24B4A"), ['k'] = K });
    public static readonly Item Whisk = new(new[] { ".g.", "g.g", "g.g", ".g.", ".t.", ".t." }, Map(('g', "#D3D1C7"), ('t', "#8C6A3A")));

    /// <summary>The laptop's code lines: indent, length, colour.</summary>
    public static readonly (int Ind, int Len, uint Col)[] Code =
    {
        (0, 3, Hex("#85B7EB")), (1, 4, Hex("#97C459")), (1, 2, Hex("#F4C0D1")), (0, 5, Hex("#FAC775")), (2, 3, Hex("#97C459")),
        (1, 3, Hex("#85B7EB")), (0, 2, Hex("#F4C0D1")), (2, 2, Hex("#FAC775")), (1, 4, Hex("#85B7EB")),
    };

    public sealed record RoleInfo(string Name, string Desc, uint Col0, uint Col1);
    public static readonly RoleInfo[] Roles =
    {
        new("Researcher", "School student: blazer, tie, backpack", Hex("#7F77DD"), Hex("#534AB7")),
        new("Coder", "Headset, hoodie, improved laptop", Hex("#378ADD"), Hex("#185FA5")),
        new("Explorer", "Pith helmet, neckerchief, lantern", Hex("#EF9F27"), Hex("#BA7517")),
        new("Tester", "Hard hat, hi-vis vest, wrench", Hex("#639922"), Hex("#3B6D11")),
        new("Planner", "Aviator cap, scarf, map", Hex("#1D9E75"), Hex("#0F6E56")),
        new("Reviewer", "Beret, specs, bow tie, red pen", Hex("#D4537E"), Hex("#993556")),
        new("General", "Chef hat, apron, whisk", Hex("#D85A30"), Hex("#993C1D")),
    };

    public sealed record StateInfo(string Name, string Desc, uint Col0, uint Col1);
    public static readonly StateInfo[] States =
    {
        new("Idle", "Floats and blinks", Hex("#1D9E75"), Hex("#0F6E56")),
        new("Thinking", "Dots fill up", Hex("#7F77DD"), Hex("#534AB7")),
        new("Coding", "Improved laptop", Hex("#378ADD"), Hex("#185FA5")),
        new("Searching", "Scans with lens", Hex("#D85A30"), Hex("#993C1D")),
        new("Needs you", "Hand up, ? pulses", Hex("#EF9F27"), Hex("#BA7517")),
        new("Done", "Jumps with sparkles", Hex("#639922"), Hex("#3B6D11")),
        new("Error", "Wobbles, red !", Hex("#E24B4A"), Hex("#A32D2D")),
        new("Sleeping", "Eyes closed, Z drifts", Hex("#888780"), Hex("#5F5E5A")),
    };

    // ---- Colours used by the outfits ----
    private static readonly uint Red = Hex("#E24B4A"), RedDark = Hex("#A32D2D"), Navy = Hex("#0C447C"), Gold = Hex("#FAC775"),
        Grey44 = Hex("#444441"), LightBlue = Hex("#85B7EB"), Paper = Hex("#F1EFE8"), Cream = Hex("#E8D5A8"), Tan = Hex("#C9A66B"),
        TanLight = Hex("#D9C08A"), Brown = Hex("#8C6A3A"), Glow = Hex("#FAEEDA"), Orange = Hex("#EF9F27"), SkyLight = Hex("#B5D4F4"),
        Beret = Hex("#534AB7"), BeretDark = Hex("#3C3489"), Plate = Hex("#D3D1C7"), Blue = Hex("#378ADD"), Frame = Hex("#444441"),
        Screen = Hex("#1B2A41"), Key1 = Hex("#888780"), Key2 = Hex("#B4B2A9"), Base = Hex("#5F5E5A"), Bit = Hex("#97C459"),
        HandCoder = Hex("#185FA5");

    /// <summary>Improved laptop. x,y = top-left of the lid in body space.</summary>
    public static void Laptop(PixelCanvas d, int t, int x, int y, uint hand)
    {
        for (int c = x; c <= x + 6; c++) { d.D(c, y, Frame); d.D(c, y + 5, Frame); }
        for (int r = y; r <= y + 5; r++) { d.D(x, r, Frame); d.D(x + 6, r, Frame); }
        for (int r = y + 1; r <= y + 4; r++) for (int c = x + 1; c <= x + 5; c++) d.D(c, r, Screen);
        int off = t / 3; int last = -1;
        for (int r = 0; r < 4; r++)
        {
            var (ind, len, col) = Code[(off + r) % Code.Length];
            for (int j = 0; j < len && ind + j < 5; j++) d.D(x + 1 + ind + j, y + 1 + r, col);
            if (r == 3) last = Math.Min(4, ind + len);
        }
        if (t % 4 < 2 && last >= 0 && last < 5) d.D(x + 1 + last, y + 4, W);
        d.D(x + 3, y + 5, Key1);
        for (int c = x - 1; c <= x + 7; c++) d.D(c, y + 6, (c - x) % 2 == 0 ? Key1 : Key2);
        d.D(x - 1 + (t * 3 % 9), y + 6, W);
        for (int c = x; c <= x + 6; c++) d.D(c, y + 7, Base);
        d.D(x - 1, y + 5 - (t % 2), hand); d.D(x - 2, y + 6 - (t % 2), hand);
        int b = t % 8; if (b < 5) d.D(x + 2 + (t / 8 % 3), y - 1 - b / 2, Bit);
    }

    public static void DrawItem(PixelCanvas d, Item it, int x, int y, char extraKey = '\0', uint extra = 0)
    {
        var rows = it.G;
        for (int yy = 0; yy < rows.Length; yy++)
        {
            string r = rows[yy];
            for (int xx = 0; xx < r.Length; xx++)
            {
                char ch = r[xx];
                if (ch == '.') continue;
                uint c = ch == extraKey ? extra : it.M.TryGetValue(ch, out var v) ? v : 0;
                d.D(x + xx, y + yy, c);
            }
        }
    }

    /// <summary>The role's outfit, drawn over the body (t = sprite tick).</summary>
    public static void Outfit(PixelCanvas d, MascotRole role, int t)
    {
        switch (role)
        {
            case MascotRole.Researcher: // student
                foreach (int y in new[] { 9, 10, 11, 12 }) { d.D(1, y, Red); d.D(2, y, Red); }
                d.D(1, 8, RedDark); d.D(2, 8, RedDark);
                foreach (int y in new[] { 10, 11, 12 }) { d.R(y, 3, 6, Navy); d.R(y, 9, 12, Navy); }
                d.R(10, 7, 8, W); d.D(7, 10, Red); d.D(8, 10, Red); d.R(11, 7, 8, Red); d.R(12, 7, 8, Gold); d.D(5, 11, Gold); d.D(6, 4, Gold);
                break;
            case MascotRole.Coder:
            {
                uint hs = Grey44;
                d.R(2, 5, 10, hs); d.D(4, 3, hs); d.D(11, 3, hs);
                foreach (int y in new[] { 5, 6, 7 }) { d.D(2, y, hs); d.D(3, y, hs); d.D(12, y, hs); d.D(13, y, hs); }
                d.D(2, 6, LightBlue); d.D(13, 6, LightBlue); d.D(12, 8, hs); d.D(11, 9, hs); d.D(10, 9, K);
                foreach (int y in new[] { 10, 11 }) { d.D(6, y, Paper); d.D(9, y, Paper); }
                Laptop(d, t, 14, 7, HandCoder);
                break;
            }
            case MascotRole.Explorer:
            {
                d.R(0, 7, 8, Tan); d.R(1, 5, 10, Cream); d.R(2, 4, 11, x => x % 3 == 0 ? TanLight : Cream); d.R(3, 4, 11, Brown); d.R(4, 2, 13, Tan);
                d.D(12, 1, Red); d.D(12, 2, Red); d.D(13, 1, Red); d.R(10, 4, 11, Red); d.R(11, 6, 9, Red); d.R(12, 7, 8, Red); d.D(7, 10, RedDark); d.D(8, 10, RedDark);
                int f = t / 2 % 3;
                DrawItem(d, Lantern, 14, 8, 'Y', f == 0 ? W : Gold);
                if (f != 1) { d.D(13, 10, Glow); d.D(18, 10, Glow); d.D(16, 7, Glow); }
                break;
            }
            case MascotRole.Tester:
            {
                uint y = Gold, o = Orange;
                d.R(1, 6, 9, y); d.R(2, 5, 10, y); d.D(7, 2, o); d.D(8, 2, o); d.R(3, 4, 11, y); d.D(6, 3, Grey44); d.D(9, 3, Grey44);
                bool on = t / 4 % 2 == 0;
                d.D(7, 3, on ? W : Glow); d.D(8, 3, on ? W : Glow); d.R(4, 3, 12, o); d.R(10, 3, 6, o); d.R(10, 9, 12, o); d.R(11, 3, 12, Paper); d.R(12, 3, 12, o);
                DrawItem(d, Wrench, 14, 9);
                break;
            }
            case MascotRole.Planner:
            {
                uint lb = Brown, st = Grey44;
                d.R(2, 5, 10, lb); d.R(3, 4, 11, st); d.D(5, 3, SkyLight); d.D(6, 3, LightBlue); d.D(9, 3, SkyLight); d.D(10, 3, LightBlue);
                d.R(4, 4, 11, lb);
                foreach (int y in new[] { 4, 5, 6, 7 }) { d.D(3, y, lb); d.D(12, y, lb); }
                d.R(10, 4, 11, W);
                int w = t / 3 % 2;
                d.D(12, 10, W); d.D(13, w != 0 ? 10 : 11, W); d.D(14, w != 0 ? 11 : 10, W); d.D(15, w != 0 ? 10 : 11, W);
                DrawItem(d, MapItem, 0, 11);
                break;
            }
            case MascotRole.Reviewer:
            {
                uint be = Beret;
                d.D(8, 1, be); d.R(2, 5, 10, be); d.R(3, 4, 12, be); d.R(4, 4, 11, BeretDark); d.R(6, 4, 7, K); d.R(6, 8, 11, K);
                foreach (int y in new[] { 7, 8 }) { d.D(4, y, K); d.D(7, y, K); d.D(8, y, K); d.D(11, y, K); }
                d.D(5, 10, Red); d.D(6, 10, Red); d.D(7, 10, RedDark); d.D(8, 10, RedDark); d.D(9, 10, Red); d.D(10, 10, Red); d.D(5, 11, Red); d.D(10, 11, Red);
                DrawItem(d, Pen, 14, 9);
                break;
            }
            case MascotRole.General: // chef
            {
                uint pl = Plate;
                d.D(5, -3, W); d.D(6, -3, W); d.D(9, -3, W); d.D(10, -3, W); d.R(-2, 4, 11, W); d.R(-1, 4, 11, x => x == 6 || x == 9 ? pl : W);
                foreach (int y in new[] { 0, 1, 2 }) d.R(y, 5, 10, x => x == 6 || x == 9 ? pl : W);
                d.R(3, 4, 11, W); d.R(4, 4, 11, Blue); d.R(10, 5, 10, Blue); d.R(11, 4, 11, W); d.R(12, 4, 11, W); d.D(7, 12, pl); d.D(8, 12, pl);
                DrawItem(d, Whisk, 14, 8);
                break;
            }
        }
    }
}

/// <summary>
/// A sprite canvas at one pixel per sprite pixel. <see cref="Abs"/> is the spec's <c>px</c> (skips x&lt;0, y&lt;0 and,
/// like fillRect, anything past the canvas); <see cref="D"/> draws in body space (offset by <see cref="Ox"/>, <see cref="Oy"/>).
/// </summary>
public sealed class PixelCanvas
{
    public readonly int W, H;
    public readonly uint[] Px;
    public int Ox, Oy;

    public PixelCanvas(int w, int h) { W = w; H = h; Px = new uint[w * h]; }

    public void Clear() { Array.Clear(Px); Ox = 0; Oy = 0; }
    public void Abs(int x, int y, uint c) { if (c != 0 && x >= 0 && y >= 0 && x < W && y < H) Px[y * W + x] = c; }
    public void D(int x, int y, uint c) => Abs(x + Ox, y + Oy, c);
    public void R(int y, int a, int b, uint c) { for (int x = a; x <= b; x++) D(x, y, c); }
    public void R(int y, int a, int b, Func<int, uint> c) { for (int x = a; x <= b; x++) D(x, y, c(x)); }

    /// <summary>Rows of characters through a colour map ('.' = nothing), at (x0, y0) in body space or absolute.</summary>
    public void Grid(string[] rows, int x0, int y0, Func<char, uint> map, bool abs = false)
    {
        for (int y = 0; y < rows.Length; y++)
        {
            string r = rows[y];
            for (int x = 0; x < r.Length; x++)
            {
                char ch = r[x];
                if (ch == '.') continue;
                if (abs) Abs(x0 + x, y0 + y, map(ch)); else D(x0 + x, y0 + y, map(ch));
            }
        }
    }
}
