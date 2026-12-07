package com.bll4z3.notchlink.link

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.ImageDecoder
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.os.Build
import android.util.Log
import android.util.Size
import com.bll4z3.notchlink.protocol.FileHttp
import java.io.ByteArrayOutputStream
import kotlin.math.max
import kotlin.math.roundToInt

/** A file_offer preview: a small JPEG, plus the original's size (and length, for a video). */
class MediaPreview(val jpeg: ByteArray, val width: Int?, val height: Int?, val durationMs: Long?)

/**
 * The small JPEG previews that travel in file_offer (protocol.md §5: longest side ≤ 256 px, ≤ 32 KiB). Images are
 * decoded small (EXIF orientation respected on Android 9+), videos give a frame. Never throws: no preview is fine.
 */
object MediaPreviews {
    private const val TAG = "NotchLink.Preview"

    fun isMedia(mime: String?) = mime != null && (mime.startsWith("image/") || mime.startsWith("video/"))

    fun create(context: Context, uri: Uri, mime: String?): MediaPreview? {
        if (!isMedia(mime)) return null
        return try {
            if (mime!!.startsWith("video/")) video(context, uri) else image(context, uri)
        } catch (e: Exception) {
            Log.w(TAG, "No preview for $uri: ${e.message}")
            null
        } catch (e: OutOfMemoryError) {
            null
        }
    }

    private fun image(context: Context, uri: Uri): MediaPreview? {
        val side = FileHttp.THUMB_SIDE
        if (Build.VERSION.SDK_INT >= 28) {
            var w = 0
            var h = 0
            val bmp = ImageDecoder.decodeBitmap(ImageDecoder.createSource(context.contentResolver, uri)) { decoder, info, _ ->
                w = info.size.width
                h = info.size.height
                val k = minOf(1.0, side.toDouble() / max(w, h))
                decoder.setTargetSize(max(1, (w * k).roundToInt()), max(1, (h * k).roundToInt()))
                decoder.allocator = ImageDecoder.ALLOCATOR_SOFTWARE
            }
            return encode(bmp)?.let { MediaPreview(it, w, h, null) }
        }
        val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, bounds) }
        if (bounds.outWidth <= 0) return null
        var sample = 1
        while (max(bounds.outWidth, bounds.outHeight) / (sample * 2) >= side) sample *= 2
        val bmp = context.contentResolver.openInputStream(uri)?.use {
            BitmapFactory.decodeStream(it, null, BitmapFactory.Options().apply { inSampleSize = sample })
        } ?: return null
        return encode(bmp)?.let { MediaPreview(it, bounds.outWidth, bounds.outHeight, null) }
    }

    private fun video(context: Context, uri: Uri): MediaPreview? {
        val r = MediaMetadataRetriever()
        try {
            r.setDataSource(context, uri)
            var w = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_VIDEO_WIDTH)?.toIntOrNull()
            var h = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_VIDEO_HEIGHT)?.toIntOrNull()
            val rotation = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_VIDEO_ROTATION)?.toIntOrNull() ?: 0
            if (rotation == 90 || rotation == 270) { val t = w; w = h; h = t }
            val duration = r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)?.toLongOrNull()
            val side = FileHttp.THUMB_SIDE
            val frame = if (Build.VERSION.SDK_INT >= 27) {
                r.getScaledFrameAtTime(1_000_000, MediaMetadataRetriever.OPTION_CLOSEST_SYNC, side, side)
            } else {
                r.getFrameAtTime(1_000_000, MediaMetadataRetriever.OPTION_CLOSEST_SYNC)
            } ?: return null
            return encode(frame)?.let { MediaPreview(it, w, h, duration) }
        } finally {
            runCatching { r.release() }
        }
    }

    /** JPEG at falling quality (then smaller) until it fits in 32 KiB. */
    private fun encode(source: Bitmap): ByteArray? {
        val side = FileHttp.THUMB_SIDE
        val k0 = minOf(1.0, side.toDouble() / max(source.width, source.height))
        for ((quality, scale) in listOf(80 to 1.0, 65 to 1.0, 50 to 1.0, 50 to 0.75, 40 to 0.5)) {
            val k = k0 * scale
            val bmp = if (k < 1.0) Bitmap.createScaledBitmap(source, max(1, (source.width * k).roundToInt()), max(1, (source.height * k).roundToInt()), true) else source
            val out = ByteArrayOutputStream()
            bmp.compress(Bitmap.CompressFormat.JPEG, quality, out)
            if (bmp !== source) bmp.recycle()
            if (out.size() <= FileHttp.THUMB_MAX_BYTES) return out.toByteArray()
        }
        return null
    }

    /** A received preview (base64), checked: valid, ≤ 32 KiB, starts like a JPEG. Null otherwise. */
    fun fromBase64(b64: String?): ByteArray? {
        if (b64.isNullOrEmpty() || b64.length > FileHttp.THUMB_MAX_BYTES * 4 / 3 + 8) return null
        return try {
            val bytes = android.util.Base64.decode(b64, android.util.Base64.DEFAULT)
            if (bytes.size in 4..FileHttp.THUMB_MAX_BYTES && bytes[0] == 0xFF.toByte() && bytes[1] == 0xD8.toByte()) bytes else null
        } catch (e: IllegalArgumentException) {
            null
        }
    }

    fun toBase64(jpeg: ByteArray?): String? = jpeg?.let { android.util.Base64.encodeToString(it, android.util.Base64.NO_WRAP) }

    /** The system thumbnail of a saved or picked file (Android 10+), when there's no preview. */
    fun systemThumbnail(context: Context, uri: Uri): Bitmap? =
        if (Build.VERSION.SDK_INT >= 29) runCatching { context.contentResolver.loadThumbnail(uri, Size(512, 512), null) }.getOrNull() else null
}
