using DynamicNotch.Services.Palette;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace DynamicNotch.NotchLink;

/// <summary>A file_offer preview: a small JPEG plus the original size (and length, for a video).</summary>
public sealed record FilePreview(byte[] Jpeg, int? Width, int? Height, long? DurationMs);

/// <summary>
/// Makes and reads the small JPEG previews that travel in file_offer (protocol.md §5: longest side ≤ 256 px, ≤ 32 KiB).
/// Images are decoded (EXIF orientation respected), videos give the shell's thumbnail frame. Never throws: no preview
/// is fine.
/// </summary>
public static class FilePreviews
{
    public const int MaxSide = 256, MaxBytes = 32 * 1024;

    public static bool IsMedia(string? mime) =>
        mime != null && (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) || mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase));

    public static async Task<FilePreview?> CreateAsync(string path, string? mime)
    {
        if (!IsMedia(mime)) return null;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            SoftwareBitmap? bitmap;
            int? width = null, height = null;
            long? duration = null;
            if (mime!.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            {
                var props = await file.Properties.GetVideoPropertiesAsync();
                if (props.Width > 0 && props.Height > 0)
                {
                    bool turned = props.Orientation is Windows.Storage.FileProperties.VideoOrientation.Rotate90 or Windows.Storage.FileProperties.VideoOrientation.Rotate270;
                    width = (int)(turned ? props.Height : props.Width);
                    height = (int)(turned ? props.Width : props.Height);
                }
                if (props.Duration > TimeSpan.Zero) duration = (long)props.Duration.TotalMilliseconds;
                bitmap = await ShellImage.LoadAsync(path, MaxSide, thumbnail: true);
            }
            else
            {
                using var stream = await file.OpenReadAsync();
                var decoder = await BitmapDecoder.CreateAsync(stream);
                width = (int)decoder.OrientedPixelWidth;
                height = (int)decoder.OrientedPixelHeight;
                var transform = new BitmapTransform { InterpolationMode = BitmapInterpolationMode.Fant };
                double k = Math.Min(1, (double)MaxSide / Math.Max(width.Value, height.Value));
                if (k < 1)
                {
                    transform.ScaledWidth = (uint)Math.Max(1, Math.Round(width.Value * k));
                    transform.ScaledHeight = (uint)Math.Max(1, Math.Round(height.Value * k));
                    // ScaledWidth/Height apply before the orientation turn: swap them for a 90° image.
                    if (decoder.OrientedPixelWidth != decoder.PixelWidth) (transform.ScaledWidth, transform.ScaledHeight) = (transform.ScaledHeight, transform.ScaledWidth);
                }
                bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                    ExifOrientationMode.RespectExifOrientation, ColorManagementMode.ColorManageToSRgb);
            }
            if (bitmap == null) return null;
            width ??= bitmap.PixelWidth;
            height ??= bitmap.PixelHeight;
            var jpeg = await EncodeAsync(bitmap);
            return jpeg == null ? null : new FilePreview(jpeg, width, height, duration);
        }
        catch (Exception ex)
        {
            NotchLinkLog.Warn($"No preview for {Path.GetFileName(path)}: {ex.Message}");
            return null;
        }
    }

    /// <summary>JPEG at falling quality (then smaller) until it fits in 32 KiB.</summary>
    private static async Task<byte[]?> EncodeAsync(SoftwareBitmap bitmap)
    {
        // JPEG has no alpha: flatten onto black (transparent PNGs look like they do in a dark chat).
        using var opaque = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        foreach (var (quality, scale) in new[] { (0.8f, 1.0), (0.65f, 1.0), (0.5f, 1.0), (0.5f, 0.75), (0.4f, 0.5) })
        {
            using var ms = new InMemoryRandomAccessStream();
            var props = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(quality, Windows.Foundation.PropertyType.Single) } };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, ms, props);
            encoder.SetSoftwareBitmap(opaque);
            double side = Math.Max(opaque.PixelWidth, opaque.PixelHeight);
            double k = Math.Min(1, MaxSide / side) * scale;
            if (k < 1)
            {
                encoder.BitmapTransform.ScaledWidth = (uint)Math.Max(1, Math.Round(opaque.PixelWidth * k));
                encoder.BitmapTransform.ScaledHeight = (uint)Math.Max(1, Math.Round(opaque.PixelHeight * k));
                encoder.BitmapTransform.InterpolationMode = BitmapInterpolationMode.Fant;
            }
            await encoder.FlushAsync();
            if (ms.Size > MaxBytes) continue;
            var bytes = new byte[ms.Size];
            ms.Seek(0);
            using var reader = new DataReader(ms.GetInputStreamAt(0));
            await reader.LoadAsync((uint)ms.Size);
            reader.ReadBytes(bytes);
            return bytes;
        }
        return null;
    }

    /// <summary>A received preview (base64), checked: valid base64, ≤ 32 KiB, starts like a JPEG. Null otherwise.</summary>
    public static byte[]? FromBase64(string? b64)
    {
        if (string.IsNullOrEmpty(b64) || b64.Length > MaxBytes * 4 / 3 + 8) return null;
        try
        {
            var bytes = Convert.FromBase64String(b64);
            return bytes.Length is > 3 and <= MaxBytes && bytes[0] == 0xFF && bytes[1] == 0xD8 ? bytes : null;
        }
        catch (FormatException) { return null; }
    }

    /// <summary>Decodes a stored preview for the bubble. Null if it won't decode.</summary>
    public static async Task<SoftwareBitmap?> DecodeAsync(byte[]? jpeg)
    {
        if (jpeg is not { Length: > 0 }) return null;
        try
        {
            using var ms = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ms.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(jpeg);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            ms.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(ms);
            return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        }
        catch { return null; }
    }
}
