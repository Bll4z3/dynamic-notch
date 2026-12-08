package com.bll4z3.notchlink.ui

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntRect
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Popup
import androidx.compose.ui.window.PopupPositionProvider
import androidx.compose.ui.window.PopupProperties
import com.bll4z3.notchlink.ui.theme.Notch
import com.bll4z3.notchlink.ui.theme.NotchMotion
import kotlinx.coroutines.delay

/** One row of a [NotchMenu]. */
class NotchMenuItem(val label: String, val icon: Int? = null, val danger: Boolean = false, val onClick: () -> Unit)

/**
 * The notch's context menu: a dark rounded card that springs open from the corner nearest what was pressed (a hint of
 * overshoot), its rows sliding in one after another, and that shrinks and fades away when closed. Used for a bubble's
 * long-press (Copy, Open, Cancel, Delete) and the + button's choices. [alignEnd] lines it up with the anchor's right edge
 * (my bubbles); [preferAbove] opens it above the anchor when there's room (the message bar at the bottom).
 */
@Composable
fun NotchMenu(
    expanded: Boolean,
    onDismiss: () -> Unit,
    items: List<NotchMenuItem>,
    alignEnd: Boolean = false,
    preferAbove: Boolean = false,
) {
    val state = remember { MutableTransitionState(false) }
    state.targetState = expanded
    if (!state.currentState && !state.targetState) return
    val gap = with(LocalDensity.current) { 6.dp.roundToPx() }
    val origin = TransformOrigin(if (alignEnd) 1f else 0f, if (preferAbove) 1f else 0f)
    Popup(
        popupPositionProvider = remember(alignEnd, preferAbove, gap) { MenuPosition(alignEnd, preferAbove, gap) },
        onDismissRequest = onDismiss,
        properties = PopupProperties(focusable = true),
    ) {
        AnimatedVisibility(
            visibleState = state,
            enter = scaleIn(NotchMotion.spring(0.34, 0.72f), initialScale = 0.82f, transformOrigin = origin) + fadeIn(tween(110)),
            exit = scaleOut(tween(130), targetScale = 0.9f, transformOrigin = origin) + fadeOut(tween(120)),
        ) {
            val shape = RoundedCornerShape(Notch.RadiusSmall + 5.dp)
            Column(
                Modifier
                    .padding(4.dp) // room for the shadow
                    .shadow(18.dp, shape, ambientColor = Color.Black, spotColor = Color.Black)
                    .clip(shape)
                    .background(Notch.Tile)
                    .border(1.dp, Notch.TileBorder, shape)
                    .width(IntrinsicSize.Max)
                    .widthIn(min = 176.dp)
                    .padding(vertical = 6.dp),
            ) {
                items.forEachIndexed { i, item -> MenuRow(item, i, onDismiss) }
            }
        }
    }
}

@Composable
private fun MenuRow(item: NotchMenuItem, index: Int, onDismiss: () -> Unit) {
    // Rows slide in from the side the menu opened on, one after another (the notch's stagger, a little quicker).
    val p = remember { Animatable(0f) }
    LaunchedEffect(Unit) {
        delay(25L + index * 30L)
        p.animateTo(1f, NotchMotion.arrive())
    }
    val interaction = remember { MutableInteractionSource() }
    val pressed by interaction.collectIsPressedAsState()
    val wash by animateFloatAsState(if (pressed) 1f else 0f, tween(if (pressed) 60 else 220), label = "row press")
    val color = if (item.danger) Notch.Danger else Notch.PrimaryText
    Row(
        Modifier
            .fillMaxWidth()
            .height(46.dp)
            .graphicsLayer { alpha = p.value.coerceIn(0f, 1f); translationY = (1 - p.value) * -6.dp.toPx() }
            .padding(horizontal = 6.dp)
            .clip(RoundedCornerShape(Notch.RadiusSmall))
            .background(Color.White.copy(alpha = 0.08f * wash))
            .clickable(interaction, indication = null, role = Role.Button) {
                onDismiss()
                item.onClick()
            }
            .padding(horizontal = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        item.icon?.let {
            Icon(painterResource(it), contentDescription = null, tint = color.copy(alpha = 0.9f), modifier = Modifier.size(18.dp))
        }
        Text(
            item.label, style = MaterialTheme.typography.bodyLarge, color = color,
            modifier = Modifier.padding(start = if (item.icon != null) 12.dp else 0.dp),
        )
    }
}

/** Under the anchor (or over it with [preferAbove]), lined up with its start or end, flipped when there's no room. */
private class MenuPosition(private val alignEnd: Boolean, private val preferAbove: Boolean, private val gap: Int) : PopupPositionProvider {
    override fun calculatePosition(anchorBounds: IntRect, windowSize: IntSize, layoutDirection: LayoutDirection, popupContentSize: IntSize): IntOffset {
        val x = (if (alignEnd) anchorBounds.right - popupContentSize.width else anchorBounds.left)
            .coerceIn(0, maxOf(0, windowSize.width - popupContentSize.width))
        val above = anchorBounds.top - gap - popupContentSize.height
        val below = anchorBounds.bottom + gap
        val fitsAbove = above >= 0
        val fitsBelow = below + popupContentSize.height <= windowSize.height
        val y = when {
            preferAbove && fitsAbove -> above
            !preferAbove && fitsBelow -> below
            fitsAbove -> above
            else -> below.coerceAtMost(maxOf(0, windowSize.height - popupContentSize.height))
        }
        return IntOffset(x, y)
    }
}
