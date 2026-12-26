using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using DynamicNotch.Design;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DynamicNotch.Services;

/// <summary>
/// Dev: <c>DynamicNotch.exe --clip-selftest [--out report.txt]</c> checks that a copied image comes back from the history
/// exactly as it was copied, and that the smaller picture kept for drawing is sharp enough. Headless, never touches the
/// clipboard; exit code 1 if any check fails.
/// </summary>
internal static class ClipImageSelfTest
{
    public static void Run(string[] args)
    {
        int outIdx = Array.FindIndex(args, a => a.Equals("--out", StringComparison.OrdinalIgnoreCase));
        string outPath = outIdx >= 0 && outIdx + 1 < args.Length ? args[outIdx + 1] : Path.Combine(Path.GetTempPath(), "clip-selftest.txt");
        var sb = new StringBuilder();
        int failed = 0;
        void Check(string name, bool ok, string detail = "")
        {
            if (!ok) failed++;
            sb.AppendLine($"{(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "  (" + detail + ")" : "")}");
        }
        try { Task.Run(() => RunAsync(Check)).GetAwaiter().GetResult(); }
        catch (Exception ex) { Check("no exception", false, ex.ToString()); }
        sb.AppendLine(failed == 0 ? "ALL PASSED" : $"{failed} FAILED");
        File.WriteAllText(outPath, sb.ToString());
        Environment.ExitCode = failed == 0 ? 0 : 1;
    }

    private static async Task RunAsync(Action<string, bool, string> check)
    {
        foreach (var (w, h) in new[] { (2256, 1504), (500, 3000), (3000, 200), (40, 30), (1, 1) })
        {
            string size = $"{w}x{h}";
            var pixels = Pixels(w, h, seed: 1);
            using var image = await LoadAsync(pixels, w, h);
            if (image == null) { check($"{size} loads", false, ""); continue; }
            check($"{size} keeps its size", image.PixelWidth == w && image.PixelHeight == h, "");

            // Filled into the card and fitted into the preview, the picture must never be enlarged (unless the original is).
            double k = (double)image.Preview.PixelWidth / w;
            double need = Math.Min(1, Math.Max(Math.Min(Theme.PreviewImageMaxWidth / w, Theme.PreviewImageMaxHeight / h), Math.Max(250.0 / w, 106.0 / h)));
            check($"{size} picture is sharp enough", k >= need * 0.98, $"{image.Preview.PixelWidth}x{image.Preview.PixelHeight}");

            image.Keep();
            check($"{size} comes back identical", (await DecodeAsync(await image.OriginalAsync(), w, h)).AsSpan().SequenceEqual(pixels), "");
            check($"{size} comes back twice", (await DecodeAsync(await image.OriginalAsync(), w, h)).AsSpan().SequenceEqual(pixels), "");
        }

        using var a = await LoadAsync(Pixels(64, 64, 1), 64, 64);
        using var same = await LoadAsync(Pixels(64, 64, 1), 64, 64);
        using var other = await LoadAsync(Pixels(64, 64, 2), 64, 64);
        check("same pixels, same hash", a!.Hash == same!.Hash, "");
        check("different pixels, different hash", a.Hash != other!.Hash, "");
        using var junk = new InMemoryRandomAccessStream();
        await junk.WriteAsync(new byte[] { 1, 2, 3 }.AsBuffer());
        junk.Seek(0);
        check("unreadable data gives nothing", await ClipImage.LoadAsync(junk) == null, "");
    }

    /// <summary>Noise with every alpha level (the colour of see-through pixels must survive too).</summary>
    private static byte[] Pixels(int w, int h, int seed)
    {
        var px = new byte[w * h * 4];
        new Random(seed).NextBytes(px);
        return px;
    }

    private static async Task<ClipImage?> LoadAsync(byte[] pixels, int w, int h)
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)w, (uint)h, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        return await ClipImage.LoadAsync(stream);
    }

    private static async Task<byte[]> DecodeAsync(IRandomAccessStreamReference reference, int w, int h)
    {
        using var stream = await reference.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight);
        if (bitmap.PixelWidth != w || bitmap.PixelHeight != h) return Array.Empty<byte>();
        var px = new byte[w * h * 4];
        bitmap.CopyToBuffer(px.AsBuffer());
        return px;
    }
}
