package com.bll4z3.notchlink.ui

import android.graphics.BitmapFactory
import android.net.Uri
import android.text.format.Formatter
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.bll4z3.notchlink.R
import com.bll4z3.notchlink.data.MessageEntity
import com.bll4z3.notchlink.data.TransferEntity
import com.bll4z3.notchlink.data.TransferStates
import com.bll4z3.notchlink.link.MediaPreviews
import com.bll4z3.notchlink.protocol.FileFailReasons
import com.bll4z3.notchlink.ui.theme.Notch
import com.bll4z3.notchlink.ui.theme.NotchMotion
import androidx.compose.animation.togetherWith
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** What a file bubble can do (Phase 7): open the finished file, cancel a moving one, send a failed one of mine again. */
class FileActions(
    val open: (TransferEntity) -> Unit,
    val cancel: (TransferEntity) -> Unit,
    val sendAgain: (TransferEntity) -> Unit,
    val previewUri: (TransferEntity) -> Uri?,
)

/**
 * The inside of a file bubble, like the notch's: a picture for images and videos (the preview from the offer, or the
 * system thumbnail), with a play mark and the length on videos; then the name, a status line ("Preparing…",
 * "12 MB of 1.1 GB", "Failed · …"), and while the file moves a round progress track (the notch's LevelTrack) and a
 * cancel button. A failed or cancelled file of mine offers "Send again". Tapping the bubble opens a finished file.
 */
@Composable
fun FileBody(m: MessageEntity, t: TransferEntity?, liveBytes: Long?, color: Color, actions: FileActions, modifier: Modifier) {
    val context = LocalContext.current
    val size = t?.size ?: m.fileSize ?: 0
    val bytes = liveBytes ?: t?.bytes ?: 0
    val state = t?.state
    val active = t?.active == true
    fun fmt(n: Long) = Formatter.formatShortFileSize(context, n)
    val status = when (state) {
        null -> m.fileSize?.let(::fmt) ?: ""
        TransferStates.PREPARING -> "Preparing…"
        TransferStates.OFFERED -> "Waiting for the PC"
        TransferStates.TRANSFERRING -> if (bytes > 0) "${fmt(bytes)} of ${fmt(size)}" else if (t.fromMe) "Starting…" else "Receiving…"
        TransferStates.DONE -> fmt(size)
        TransferStates.FAILED -> "Failed · " + when (t.reason) {
            FileFailReasons.HASH_MISMATCH -> "damaged on the way"
            FileFailReasons.NO_SPACE -> "not enough space"
            FileFailReasons.EXPIRED -> "expired"
            else -> "couldn't read or save it"
        }
        TransferStates.CANCELLED -> "Cancelled"
        else -> fmt(size)
    }

    // The picture: the offer's preview, else (Android 10+) the system thumbnail of the file once it's here.
    val preview: ImageBitmap? by produceState<ImageBitmap?>(null, t?.fileId, t?.thumb?.size, state) {
        if (t == null || !MediaPreviews.isMedia(t.mime)) return@produceState
        value = withContext(Dispatchers.IO) {
            t.thumb?.let { runCatching { BitmapFactory.decodeByteArray(it, 0, it.size)?.asImageBitmap() }.getOrNull() }
                ?: actions.previewUri(t)?.let { uri -> MediaPreviews.systemThumbnail(context, uri)?.asImageBitmap() }
        }
    }

    Column(modifier) {
        preview?.let { img ->
            // The picture develops in: a quick fade with a slight settle in size.
            val appear = remember(t?.fileId) { androidx.compose.animation.core.Animatable(0f) }
            androidx.compose.runtime.LaunchedEffect(img) { appear.animateTo(1f, tween(280)) }
            val w = (t?.width ?: img.width).toFloat()
            val h = (t?.height ?: img.height).toFloat()
            val ratio = (w / h).coerceIn(0.5f, 2f)
            Box(
                Modifier
                    .graphicsLayer { alpha = appear.value; val k = 0.96f + 0.04f * appear.value; scaleX = k; scaleY = k }
                    .padding(bottom = Notch.S2)
                    .width(if (ratio >= 1f) 240.dp else (220 * ratio).dp.coerceAtLeast(120.dp))
                    .aspectRatio(ratio)
                    .clip(RoundedCornerShape(10.dp))
                    .background(color.copy(alpha = 0.12f)),
            ) {
                Image(img, contentDescription = m.fileName, contentScale = ContentScale.Crop, modifier = Modifier.fillMaxWidth().fillMaxHeight())
                if (t?.mime?.startsWith("video/") == true) {
                    Box(
                        Modifier.align(Alignment.Center).size(42.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.55f)),
                        contentAlignment = Alignment.Center,
                    ) {
                        Icon(painterResource(R.drawable.ic_play), contentDescription = "Video", tint = Color.White, modifier = Modifier.size(24.dp))
                    }
                    t.durationMs?.let { ms ->
                        Text(
                            duration(ms), style = MaterialTheme.typography.labelSmall, color = Color.White,
                            modifier = Modifier.align(Alignment.BottomStart).padding(6.dp)
                                .clip(RoundedCornerShape(6.dp)).background(Color.Black.copy(alpha = 0.6f)).padding(horizontal = 5.dp, vertical = 1.dp),
                        )
                    }
                }
            }
        }
        Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            if (preview == null) {
                Box(Modifier.size(36.dp).clip(RoundedCornerShape(10.dp)).background(color.copy(alpha = 0.14f)), contentAlignment = Alignment.Center) {
                    val icon = if (m.mime?.startsWith("image/") == true) R.drawable.ic_image else R.drawable.ic_file
                    Icon(painterResource(icon), contentDescription = null, tint = color, modifier = Modifier.size(20.dp))
                }
            }
            Column(Modifier.weight(1f, fill = false)) {
                val ended = state == TransferStates.FAILED || state == TransferStates.CANCELLED
                Text(
                    m.fileName ?: "File", style = MaterialTheme.typography.titleSmall,
                    color = if (ended) color.copy(alpha = 0.7f) else color, maxLines = 2, overflow = TextOverflow.Ellipsis,
                )
                // A new state eases in (the line rises and fades); progress ticks just update the numbers.
                androidx.compose.animation.AnimatedContent(
                    targetState = state,
                    transitionSpec = {
                        (fadeIn(tween(200)) + androidx.compose.animation.slideInVertically(tween(220)) { it / 2 }) togetherWith fadeOut(tween(110))
                    },
                    label = "status",
                ) { _ ->
                    Text(status, style = MaterialTheme.typography.bodySmall, color = color.copy(alpha = 0.75f), maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
            }
            AnimatedVisibility(
                active && t != null,
                enter = androidx.compose.animation.scaleIn(NotchMotion.pop(), initialScale = 0.5f) + fadeIn(tween(120)),
                exit = androidx.compose.animation.scaleOut(tween(140), targetScale = 0.6f) + fadeOut(tween(120)),
            ) {
                if (t == null) return@AnimatedVisibility
                Box(
                    Modifier.size(28.dp).clip(CircleShape).background(Color.Black.copy(alpha = 0.16f))
                        .clickable(remember { MutableInteractionSource() }, indication = null, role = Role.Button, onClickLabel = "Cancel") { actions.cancel(t) },
                    contentAlignment = Alignment.Center,
                ) {
                    Icon(painterResource(R.drawable.ic_close), contentDescription = "Cancel", tint = color, modifier = Modifier.size(15.dp))
                }
            }
        }
        AnimatedVisibility(active, enter = fadeIn(tween(160)) + expandVertically(tween(200)), exit = fadeOut(tween(140)) + shrinkVertically(tween(180))) {
            val known = state == TransferStates.TRANSFERRING && bytes > 0 && size > 0
            ProgressTrack(if (known) bytes.toFloat() / size else null, color, Modifier.padding(top = Notch.S2).fillMaxWidth())
        }
        AnimatedVisibility(
            t != null && t.fromMe && (state == TransferStates.FAILED || state == TransferStates.CANCELLED) && t.sourceUri != null,
            enter = fadeIn(tween(180)) + expandVertically(tween(220)) + androidx.compose.animation.scaleIn(NotchMotion.pop(), initialScale = 0.85f),
            exit = fadeOut(tween(120)) + shrinkVertically(tween(160)),
        ) {
            if (t == null) return@AnimatedVisibility
            Text(
                "Send again", style = MaterialTheme.typography.labelLarge, color = color,
                modifier = Modifier.padding(top = Notch.S2).clip(CircleShape).background(color.copy(alpha = 0.16f))
                    .clickable(role = Role.Button) { actions.sendAgain(t) }.padding(horizontal = 12.dp, vertical = 6.dp),
            )
        }
    }
}

/**
 * A fully round progress track (the notch's LevelTrack): [fraction] 0..1 springs along; null = not known yet, a band
 * that sweeps across.
 */
@Composable
private fun ProgressTrack(fraction: Float?, color: Color, modifier: Modifier) {
    val shown by animateFloatAsState(fraction ?: 0f, tween(260), label = "progress")
    val sweep by rememberInfiniteTransition(label = "sweep").animateFloat(
        initialValue = -0.4f, targetValue = 1f,
        animationSpec = infiniteRepeatable(tween(1100)), label = "sweep x",
    )
    Box(modifier.height(4.dp).clip(CircleShape).background(color.copy(alpha = 0.22f))) {
        if (fraction != null) {
            Box(Modifier.fillMaxHeight().fillMaxWidth(shown.coerceIn(0f, 1f)).clip(CircleShape).background(color))
        } else {
            androidx.compose.foundation.layout.BoxWithConstraints(Modifier.fillMaxWidth().fillMaxHeight()) {
                val w = constraints.maxWidth.toFloat()
                Box(
                    Modifier.fillMaxHeight().width(maxWidth * 0.4f)
                        .graphicsLayer { translationX = sweep * w }
                        .clip(CircleShape).background(color),
                )
            }
        }
    }
}

private fun duration(ms: Long): String {
    val s = ms / 1000
    return if (s >= 3600) "%d:%02d:%02d".format(s / 3600, s / 60 % 60, s % 60) else "%d:%02d".format(s / 60, s % 60)
}
