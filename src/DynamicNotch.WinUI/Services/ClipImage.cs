using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using DynamicNotch.Design;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace DynamicNotch.Services;

/// <summary>
/// A copied image in the clipboard history. Uncompressed it would hold width × height × 4 bytes (about 13 MB for a
/// screenshot, twice once it's on screen), so only a picture big enough for the card and the hover preview stays
/// decoded; the original is kept as lossless PNG bytes, in memory only, for copy back and drag out.
/// </summary>
public sealed class ClipImage : IDisposable
{
    /// <summary>The card's size in DIPs (the picture fills it) and the preview's largest (the picture fits inside it).</summary>
    private const double CardWidth = 250, CardHeight = 106;
    /// <summary>The largest notch size setting; the picture has to stay sharp at it.</summary>
    private const double LargestNotchScale = 1.25;

    private SoftwareBitmap? _original;
    private Task<byte[]>? _png;

    private ClipImage(SoftwareBitmap original, SoftwareBitmap preview, string hash)
    {
        _original = original;
        Preview = preview;
        Hash = hash;
        PixelWidth = original.PixelWidth;
        PixelHeight = original.PixelHeight;
    }

    /// <summary>What the card and the hover preview draw.</summary>
    public SoftwareBitmap Preview { get; }
    /// <summary>The original's size in pixels.</summary>
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    /// <summary>A hash of the original's pixels.</summary>
    public string Hash { get; }

    /// <summary>Decodes a clipboard bitmap off the UI thread (null if it can't be read).</summary>
    public static async Task<ClipImage?> LoadAsync(IRandomAccessStreamReference reference)
    {
        using var stream = await reference.OpenReadAsync();
        return await LoadAsync(stream);
    }

    public static Task<ClipImage?> LoadAsync(IRandomAccessStream stream) => Task.Run(async () =>
    {
        SoftwareBitmap? original = null;
        try
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            original = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            double k = PreviewScale(original.PixelWidth, original.PixelHeight);
            // The transform scales before the orientation is applied, so it takes the stored (unrotated) size.
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * k)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * k)),
                InterpolationMode = BitmapInterpolationMode.Fant,
            };
            var preview = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            return new ClipImage(original, preview, HashPixels(original));
        }
        catch (Exception ex)
        {
            original?.Dispose();
            System.Diagnostics.Debug.WriteLine($"Clipboard image unreadable: {ex.Message}");
            return null;
        }
    });

    /// <summary>How much smaller the preview is: sharp in the card (filled) and the hover preview (fitted), never enlarged.</summary>
    private static double PreviewScale(int w, int h)
    {
        double screen = Math.Max(2, GetDpiForSystem() / 96.0 * LargestNotchScale);
        double fit = Math.Min(Theme.PreviewImageMaxWidth / w, Theme.PreviewImageMaxHeight / h);
        double fill = Math.Max(CardWidth / w, CardHeight / h);
        return Math.Min(1, Math.Max(fit, fill) * screen);
    }

    private static unsafe string HashPixels(SoftwareBitmap bitmap)
    {
        using var buffer = bitmap.LockBuffer(BitmapBufferAccessMode.Read);
        using var reference = buffer.CreateReference();
        WinRT.CastExtensions.As<IMemoryBufferByteAccess>(reference).GetBuffer(out byte* bytes, out _);
        var plane = buffer.GetPlaneDescription(0);
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        for (int y = 0; y < plane.Height; y++)
            md5.AppendData(new ReadOnlySpan<byte>(bytes + plane.StartIndex + y * (long)plane.Stride, plane.Width * 4));
        return Convert.ToHexString(md5.GetHashAndReset());
    }

    /// <summary>The image joins the history: the original is packed into PNG bytes in the background, then let go.</summary>
    public void Keep()
    {
        if (_png != null || _original is not { } original) return;
        _original = null; // the task owns it now
        _png = Task.Run(async () =>
        {
            using (original)
            {
                using var stream = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetSoftwareBitmap(original);
                await encoder.FlushAsync();
                var bytes = new byte[stream.Size];
                stream.Seek(0);
                await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
                CollectSoon();
                return bytes;
            }
        });
    }

    private static int _collects;

    /// <summary>
    /// Decoding and packing a screenshot leaves tens of MB in Windows' own imaging objects, which are only released when the
    /// collector finds their small C# wrappers; with so little C# memory in use that could take hours. One background
    /// collection, a few seconds after the last copied image, lets them go.
    /// </summary>
    private static void CollectSoon()
    {
        int mine = Interlocked.Increment(ref _collects);
        _ = Task.Delay(TimeSpan.FromSeconds(3)).ContinueWith(_ => { if (mine == _collects) GC.Collect(2, GCCollectionMode.Forced, blocking: false); }, TaskScheduler.Default);
    }

    /// <summary>The full-size original as a PNG stream (waits while it's still being packed).</summary>
    public async Task<RandomAccessStreamReference> OriginalAsync()
    {
        Keep();
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync((await _png!).AsBuffer());
        stream.Seek(0);
        return RandomAccessStreamReference.CreateFromStream(stream);
    }

    /// <summary>Frees the pictures at once (the collector can't see how big they are, so it would leave them for a long time).</summary>
    public void Dispose()
    {
        _original?.Dispose();
        _original = null;
        ImageLoader.Release(Preview);
    }

    [ComImport, Guid("5B0D3235-4DBA-4D44-865E-8F1D0E4FD04D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private unsafe interface IMemoryBufferByteAccess { void GetBuffer(out byte* buffer, out uint capacity); }

    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
}
