namespace DynamicNotch.Mascots;

/// <summary>
/// Everything that decides a frame's pixels, reduced to a few small numbers: equal keys always paint identical frames, so
/// a frame is drawn once and then reused. <see cref="Phase"/> is the sprite tick modulo the sprite's own period (every
/// tick-driven part of that sprite repeats within it); <see cref="Aux"/> carries the one non-periodic value (the
/// Searching lens's x, from sin(t/3)).
/// </summary>
public readonly record struct MascotFrameKey(byte Sprite, byte W, byte H, sbyte Oy, bool Blink, short Phase, sbyte Aux)
{
    public const byte StateBase = 16;
    public bool IsState => Sprite >= StateBase;
    public MascotRole Role => (MascotRole)Sprite;
    public MascotState State => (MascotState)(Sprite - StateBase);
}

/// <summary>
/// Paints mascot frames exactly as the spec's <c>ghost()</c> and <c>drawState()</c> do, at one pixel per sprite pixel.
/// Pure C# (no WinUI): <see cref="MascotFrameCache"/> uploads the result, the headless dump writes it to PNG.
/// </summary>
public static class MascotPainter
{
    /// <summary>The spec's canvases: 22×20 for the main ghost and the cards, 20×18 for orbiting agents.</summary>
    public const int MainW = 22, MainH = 20, AgentW = 20, AgentH = 18;

    // Periods (ticks) of everything tick-driven in each sprite, blink excluded (it's in the key on its own). The tail
    // repeats every 8; the laptop every 216 (code lines 27, keys 9, bits 24).
    private static int RolePeriod(MascotRole r) => r switch
    {
        MascotRole.Coder => 216,
        MascotRole.Explorer or MascotRole.Planner => 24,
        _ => 8,
    };

    private static int StatePeriod(MascotState s) => s switch
    {
        MascotState.Idle => 40,
        MascotState.Thinking => 24,
        MascotState.Coding => 216,
        MascotState.Error => 16,
        MascotState.Sleeping => 24,
        _ => 8, // Searching (lens x in Aux), Needs you, Done
    };

    private static int Mod(int t, int p) => ((t % p) + p) % p;

    /// <summary>A role sprite's key: <paramref name="oy"/> and <paramref name="blink"/> come from the caller's pattern
    /// (cards bob, orbit agents don't).</summary>
    public static MascotFrameKey RoleKey(MascotRole r, int t, int oy, bool blink, int w, int h) =>
        new((byte)r, (byte)w, (byte)h, (sbyte)oy, blink, (short)Mod(t, RolePeriod(r)), 0);

    /// <summary>A main-ghost state's key (the state decides its own bob and blink, as in drawState).</summary>
    public static MascotFrameKey StateKey(MascotState s, int t, int w = MainW, int h = MainH)
    {
        bool blink = s == MascotState.Sleeping || Mod(t, 28) < 2;
        sbyte aux = s == MascotState.Searching ? (sbyte)(10 + (int)Math.Floor(2 * Math.Sin(t / 3.0) + 0.5)) : (sbyte)0; // JS Math.round
        return new((byte)(MascotFrameKey.StateBase + (int)s), (byte)w, (byte)h, 0, blink, (short)Mod(t, StatePeriod(s)), aux);
    }

    /// <summary>
    /// Every key a sprite can produce on a canvas: each phase of its period, blinking or not, and for roles both bob heights
    /// (the cards bob 3 / 4, the orbit stays at 4); for Searching every lens position. A texture atlas holds them all.
    /// </summary>
    public static IEnumerable<MascotFrameKey> AllKeys(byte sprite, int w, int h)
    {
        if (sprite < MascotFrameKey.StateBase)
        {
            var r = (MascotRole)sprite;
            for (int p = 0; p < RolePeriod(r); p++)
                foreach (sbyte oy in new sbyte[] { 3, 4 })
                    foreach (bool blink in new[] { false, true })
                        yield return new(sprite, (byte)w, (byte)h, oy, blink, (short)p, 0);
            yield break;
        }
        var s = (MascotState)(sprite - MascotFrameKey.StateBase);
        for (int p = 0; p < StatePeriod(s); p++)
            foreach (bool blink in new[] { false, true })
            {
                if (s == MascotState.Searching)
                    for (sbyte x = 8; x <= 12; x++) yield return new(sprite, (byte)w, (byte)h, 0, blink, (short)p, x);
                else yield return new(sprite, (byte)w, (byte)h, 0, blink, (short)p, 0);
            }
    }

    /// <summary>The spec's card pattern (sections 1–2): bob every 6 ticks, blink, phase-shifted by the card's index.</summary>
    public static MascotFrameKey CardRoleKey(MascotRole r, int t, int i) =>
        RoleKey(r, t, (t + i * 3) / 6 % 2 != 0 ? 3 : 4, Mod(t + i * 7, 34) < 2, MainW, MainH);

    /// <summary>The spec's orbit pattern: no sprite bob (the orbit bobs the agent), blink phase-shifted by its number.</summary>
    public static MascotFrameKey OrbitRoleKey(MascotRole r, int t, int i) =>
        RoleKey(r, t, 4, Mod(t + i * 7, 34) < 2, AgentW, AgentH);

    /// <summary>Clears <paramref name="c"/> (which must be <c>key.W × key.H</c>) and paints the frame.</summary>
    public static void Paint(in MascotFrameKey key, PixelCanvas c)
    {
        c.Clear();
        int t = key.Phase;
        if (!key.IsState)
        {
            var role = MascotData.Roles[(int)key.Role];
            Ghost(c, role.Col0, role.Col1, key.Oy, 0, key.Blink, t);
            MascotData.Outfit(c, key.Role, t);
            return;
        }
        var st = MascotData.States[(int)key.State];
        uint c0 = st.Col0, c1 = st.Col1;
        bool bl = key.Blink;
        switch (key.State)
        {
            case MascotState.Idle:
                Ghost(c, c0, c1, t / 5 % 2 != 0 ? 3 : 4, 0, bl, t);
                return;
            case MascotState.Thinking:
            {
                Ghost(c, c0, c1, 4, 0, bl, t);
                int n = t / 3 % 4;
                for (int k = 0; k < 3; k++) if (n > k) c.Abs(14 + k * 2, 1, c0);
                return;
            }
            case MascotState.Coding:
                Ghost(c, c0, c1, t % 4 < 2 ? 3 : 2, 0, bl, t);
                MascotData.Laptop(c, t, 13, 7, c1);
                return;
            case MascotState.Searching:
                Ghost(c, c0, c1, 4, 0, bl, t);
                MascotData.DrawItem(c, MascotData.Mag, key.Aux, 9);
                return;
            case MascotState.NeedsYou:
                Ghost(c, c0, c1, 4, 0, bl, t);
                c.Abs(14, 13, c1); c.Abs(15, 12, c1); c.Abs(15, 11, c1);
                if (t / 4 % 2 == 0) c.Grid(Question, 15, 0, _ => QuestionColor, abs: true);
                return;
            case MascotState.Done:
            {
                Ghost(c, c0, c1, DoneOy[t % 8], 0, bl, t);
                for (int k = 0; k < Sparkles.Length; k++) if ((t + k) % 4 == 0) c.Abs(Sparkles[k].X, Sparkles[k].Y, SparkleColor);
                return;
            }
            case MascotState.Error:
                Ghost(c, c0, c1, 4, t / 8 % 2 == 0 ? Wobble[t % 4] : 0, bl, t);
                foreach (int y in Bang) c.Abs(17, y, BangColor);
                return;
            case MascotState.Sleeping:
                Ghost(c, c0, c1, 4, 0, true, t);
                c.Grid(Zed, 15, 3 - (t / 4 % 3), _ => ZedColor, abs: true);
                return;
        }
    }

    private static readonly string[] Question = { ".kk.", "k..k", "..k.", "....", "..k." };
    private static readonly uint QuestionColor = MascotData.Hex("#BA7517");
    private static readonly int[] DoneOy = { 4, 3, 2, 2, 3, 4, 4, 4 };
    private static readonly (int X, int Y)[] Sparkles = { (1, 3), (17, 1), (0, 11), (18, 10), (16, 5) };
    private static readonly uint SparkleColor = MascotData.Hex("#EF9F27");
    private static readonly int[] Wobble = { 0, 1, 0, -1 };
    private static readonly int[] Bang = { 1, 2, 3, 5 };
    private static readonly uint BangColor = MascotData.Hex("#E24B4A");
    private static readonly string[] Zed = { "kkk", ".k.", "kkk" };
    private static readonly uint ZedColor = MascotData.Hex("#888780");

    /// <summary>The spec's ghost(): body (b, d, p, m, e, f, h) and the tail for this tick, at (ox, oy).</summary>
    private static void Ghost(PixelCanvas c, uint col0, uint col1, int oy, int ox, bool blink, int t)
    {
        c.Ox = ox;
        c.Oy = oy;
        uint Map(char ch) => ch switch
        {
            'b' => col0,
            'd' => col1,
            'p' => MascotData.Blush,
            'm' or 'e' => MascotData.K,
            'f' => blink ? col0 : MascotData.K,
            'h' => blink ? col0 : MascotData.W,
            _ => 0,
        };
        c.Grid(MascotData.Body, 0, 0, Map);
        c.Grid(t / 4 % 2 == 0 ? TailA : TailB, 0, 13, Map);
    }

    private static readonly string[] TailA = { MascotData.Tails[0] }, TailB = { MascotData.Tails[1] };

    /// <summary>The frame as premultiplied BGRA bytes (all sprite colours are opaque).</summary>
    public static void ToBgra(PixelCanvas c, byte[] bytes)
    {
        for (int i = 0; i < c.Px.Length; i++)
        {
            uint p = c.Px[i];
            int o = i * 4;
            bytes[o] = (byte)p; bytes[o + 1] = (byte)(p >> 8); bytes[o + 2] = (byte)(p >> 16); bytes[o + 3] = (byte)(p >> 24);
        }
    }
}
