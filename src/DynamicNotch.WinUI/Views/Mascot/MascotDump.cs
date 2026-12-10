using System.IO;
using System.IO.Compression;
using System.Text;

namespace DynamicNotch.Mascots;

/// <summary>
/// Dev (<c>--mascot-dump &lt;folder&gt;</c>, headless): writes <c>mascot-hashes.txt</c>, one FNV-1a hash of each frame's
/// RGBA bytes at one pixel per sprite pixel for t = 0…431 (every role on the 22×20 card canvas plain and bobbed + blinking,
/// every role on the 20×18 orbit canvas, every state), and <c>mascot-sheet.png</c> (frames 0–15 of each, ×4) to look at.
/// <c>scripts/mascot-spec-hashes.js</c> computes the same hashes from the spec's own drawing code in a browser, so the
/// two lists must be identical.
/// </summary>
public static class MascotDump
{
    public const int Frames = 432;

    public static void Run(string[] args)
    {
        int at = Array.FindIndex(args, a => a.Equals("--mascot-dump", StringComparison.OrdinalIgnoreCase));
        string dir = at + 1 < args.Length ? args[at + 1] : Environment.CurrentDirectory;
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "mascot-hashes.txt"), Hashes());
        WriteSheet(Path.Combine(dir, "mascot-sheet.png"));
        Console.WriteLine($"Wrote {Path.Combine(dir, "mascot-hashes.txt")} and mascot-sheet.png");
    }

    public static string Hashes()
    {
        var sb = new StringBuilder();
        var big = new PixelCanvas(MascotPainter.MainW, MascotPainter.MainH);
        var small = new PixelCanvas(MascotPainter.AgentW, MascotPainter.AgentH);
        for (int i = 0; i < 7; i++)
            for (int t = 0; t < Frames; t++)
            {
                var r = (MascotRole)i;
                MascotPainter.Paint(MascotPainter.RoleKey(r, t, 4, false, 22, 20), big);
                sb.Append("role ").Append(i).Append(' ').Append(t).Append(' ').Append(Hash(big)).Append('\n');
                MascotPainter.Paint(MascotPainter.RoleKey(r, t, 3, true, 22, 20), big);
                sb.Append("rolebl ").Append(i).Append(' ').Append(t).Append(' ').Append(Hash(big)).Append('\n');
                MascotPainter.Paint(MascotPainter.RoleKey(r, t, 4, false, 20, 18), small);
                sb.Append("agent ").Append(i).Append(' ').Append(t).Append(' ').Append(Hash(small)).Append('\n');
            }
        for (int i = 0; i < 8; i++)
            for (int t = 0; t < Frames; t++)
            {
                MascotPainter.Paint(MascotPainter.StateKey((MascotState)i, t), big);
                sb.Append("state ").Append(i).Append(' ').Append(t).Append(' ').Append(Hash(big)).Append('\n');
            }
        return sb.ToString();
    }

    /// <summary>FNV-1a (32-bit) over the canvas as RGBA bytes, the order a browser's getImageData returns.</summary>
    public static string Hash(PixelCanvas c)
    {
        uint h = 2166136261;
        foreach (uint p in c.Px)
        {
            byte a = (byte)(p >> 24);
            byte r = a == 0 ? (byte)0 : (byte)(p >> 16), g = a == 0 ? (byte)0 : (byte)(p >> 8), b = a == 0 ? (byte)0 : (byte)p;
            foreach (byte x in new[] { r, g, b, a }) { h ^= x; h *= 16777619; }
        }
        return h.ToString("x8");
    }

    private static void WriteSheet(string path)
    {
        const int scale = 4, cols = 16;
        int cw = MascotPainter.MainW * scale, ch = MascotPainter.MainH * scale;
        int rows = 22, width = cols * cw, height = rows * ch;
        var rgba = new byte[width * height * 4];
        for (int i = 0; i < rgba.Length; i += 4) { rgba[i] = 0x1E; rgba[i + 1] = 0x1E; rgba[i + 2] = 0x1E; rgba[i + 3] = 255; }
        var big = new PixelCanvas(MascotPainter.MainW, MascotPainter.MainH);
        var small = new PixelCanvas(MascotPainter.AgentW, MascotPainter.AgentH);
        for (int row = 0; row < rows; row++)
            for (int t = 0; t < cols; t++)
            {
                PixelCanvas c;
                if (row < 7) { MascotPainter.Paint(MascotPainter.CardRoleKey((MascotRole)row, t, row), big); c = big; }
                else if (row < 15) { MascotPainter.Paint(MascotPainter.StateKey((MascotState)(row - 7), t), big); c = big; }
                else { MascotPainter.Paint(MascotPainter.OrbitRoleKey((MascotRole)(row - 15), t, row - 15), small); c = small; }
                for (int y = 0; y < c.H * scale; y++)
                    for (int x = 0; x < c.W * scale; x++)
                    {
                        uint p = c.Px[(y / scale) * c.W + x / scale];
                        if (p == 0) continue;
                        int o = ((row * ch + y) * width + t * cw + x) * 4;
                        rgba[o] = (byte)(p >> 16); rgba[o + 1] = (byte)(p >> 8); rgba[o + 2] = (byte)p; rgba[o + 3] = 255;
                    }
            }
        File.WriteAllBytes(path, Png(rgba, width, height));
    }

    /// <summary>A minimal RGBA PNG encoder (filter 0, zlib).</summary>
    public static byte[] Png(byte[] rgba, int w, int h)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var ihdr = new byte[13];
        Be(ihdr, 0, (uint)w); Be(ihdr, 4, (uint)h);
        ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
        Chunk(ms, "IHDR", ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Optimal, leaveOpen: true))
                for (int y = 0; y < h; y++) { z.WriteByte(0); z.Write(rgba, y * w * 4, w * 4); }
            Chunk(ms, "IDAT", raw.ToArray());
        }
        Chunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void Be(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        Be(len, 0, (uint)data.Length);
        s.Write(len);
        var td = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type).CopyTo(td, 0);
        data.CopyTo(td, 4);
        s.Write(td);
        var crc = new byte[4];
        Be(crc, 0, Crc(td));
        s.Write(crc);
    }

    private static uint[]? _crcTable;

    private static uint Crc(byte[] data)
    {
        if (_crcTable == null)
        {
            _crcTable = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                uint c = n;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                _crcTable[n] = c;
            }
        }
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data) crc = _crcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFF;
    }
}
