package com.bll4z3.notchlink.ui

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.animateContentSize
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.RepeatMode
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloat
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.infiniteRepeatable
import androidx.compose.animation.core.rememberInfiniteTransition
import androidx.compose.animation.core.tween
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsFocusedAsState
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.draw.scale
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.bll4z3.notchlink.R
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.ui.theme.Notch
import com.bll4z3.notchlink.ui.theme.NotchMotion

// Building blocks in the notch's style (PC: Theme.cs, PhonePage.cs). Everything sits on pure black.

/** Shrinks a little while pressed, springing back: the notch's press feedback. */
@Composable
fun Modifier.pressScale(interaction: MutableInteractionSource, pressed: Float = 0.96f): Modifier {
    val isPressed by interaction.collectIsPressedAsState()
    val s by animateFloatAsState(if (isPressed) pressed else 1f, NotchMotion.pop(), label = "press")
    return this.scale(s)
}

/**
 * The accent glow (the notch's halo): a soft radial light at the top of the screen. It fades in while [active] and
 * breathes slowly, like the notch's glow.
 */
@Composable
fun BoxScope.GlowBackdrop(active: Boolean, color: Color = Notch.Accent, height: Dp = 420.dp) {
    val target by animateFloatAsState(if (active) 1f else 0.25f, tween(900, easing = FastOutSlowInEasing), label = "glow")
    val pulse by rememberInfiniteTransition(label = "glow pulse").animateFloat(
        initialValue = 0f, targetValue = 1f,
        animationSpec = infiniteRepeatable(tween(NotchMotion.GlowPulsePeriodMs / 2, easing = FastOutSlowInEasing), RepeatMode.Reverse),
        label = "glow pulse",
    )
    Canvas(Modifier.align(Alignment.TopCenter).fillMaxWidth().height(height)) {
        val alpha = target * (NotchMotion.GlowMaxAlpha - NotchMotion.GlowPulseAlpha * pulse)
        val radius = size.width * (0.75f + 0.04f * pulse)
        drawRect(
            Brush.radialGradient(
                colors = listOf(color.copy(alpha = alpha * 0.55f), color.copy(alpha = alpha * 0.18f), Color.Transparent),
                center = Offset(size.width / 2, -size.height * 0.08f),
                radius = radius,
            ),
        )
    }
}

/** A notch card: near-black with a hairline edge and the large radius. */
@Composable
fun NotchCard(modifier: Modifier = Modifier, padding: Dp = Notch.S4, content: @Composable ColumnScope.() -> Unit) {
    Column(
        modifier
            .clip(RoundedCornerShape(Notch.Radius))
            .background(Notch.Card)
            .border(1.dp, Notch.CardBorder, RoundedCornerShape(Notch.Radius))
            .padding(padding),
        content = content,
    )
}

enum class PillStyle { Primary, Accent, Quiet, Danger }

/** The notch's pill button: white with dark text (Primary), accent, quiet dark, or red for destructive actions. */
@Composable
fun PillButton(
    text: String,
    onClick: () -> Unit,
    modifier: Modifier = Modifier,
    style: PillStyle = PillStyle.Primary,
    enabled: Boolean = true,
    icon: Int? = null,
) {
    val interaction = remember { MutableInteractionSource() }
    val (bg, fg) = when (style) {
        PillStyle.Primary -> Notch.PillButton to Notch.PillButtonText
        PillStyle.Accent -> Notch.Accent to Notch.OnAccent
        PillStyle.Quiet -> Notch.QuietPill to Notch.PrimaryText
        PillStyle.Danger -> Notch.Danger.copy(alpha = 0.16f) to Notch.Danger
    }
    Row(
        modifier
            .pressScale(interaction)
            .graphicsLayer { alpha = if (enabled) 1f else 0.4f }
            .clip(CircleShape)
            .background(bg)
            .clickable(interaction, indication = null, enabled = enabled, role = Role.Button, onClick = onClick)
            .heightIn(min = 46.dp)
            .padding(horizontal = 20.dp, vertical = 12.dp),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally),
    ) {
        if (icon != null) Icon(painterResource(icon), contentDescription = null, tint = fg, modifier = Modifier.size(18.dp))
        Text(text, color = fg, style = MaterialTheme.typography.labelLarge, maxLines = 1)
    }
}

/** A round icon button on a dark tile (the notch's header buttons). */
@Composable
fun TileIconButton(icon: Int, description: String, onClick: () -> Unit, modifier: Modifier = Modifier, size: Dp = 44.dp) {
    val interaction = remember { MutableInteractionSource() }
    Box(
        modifier
            .pressScale(interaction, 0.9f)
            .size(size)
            .clip(CircleShape)
            .background(Notch.Tile)
            .border(1.dp, Notch.TileBorder, CircleShape)
            .clickable(interaction, indication = null, role = Role.Button, onClickLabel = description, onClick = onClick),
        contentAlignment = Alignment.Center,
    ) {
        Icon(painterResource(icon), contentDescription = description, tint = Notch.PrimaryText, modifier = Modifier.size(20.dp))
    }
}

/** The notch's switch: white track with a dark thumb when on, grey with a light thumb when off; the thumb springs. */
@Composable
fun NotchSwitch(checked: Boolean, onCheckedChange: (Boolean) -> Unit, modifier: Modifier = Modifier) {
    val track by animateColorAsState(if (checked) Notch.SwitchOn else Notch.SwitchOff, tween(180), label = "track")
    val thumb by animateColorAsState(if (checked) Notch.SwitchThumbOn else Notch.SwitchThumbOff, tween(180), label = "thumb")
    val x by animateDpAsState(if (checked) 22.dp else 2.dp, NotchMotion.pop(), label = "thumb x")
    Box(
        modifier
            .size(width = 50.dp, height = 30.dp)
            .clip(CircleShape)
            .background(track)
            .clickable(role = Role.Switch, onClickLabel = if (checked) "Turn off" else "Turn on") { onCheckedChange(!checked) },
    ) {
        Box(Modifier.offset(x = x, y = 2.dp).size(26.dp).clip(CircleShape).background(thumb))
    }
}

/** The notch's input: a dark capsule with a hairline edge that brightens on focus. */
@Composable
fun NotchTextField(
    value: String,
    onValueChange: (String) -> Unit,
    placeholder: String,
    modifier: Modifier = Modifier,
    singleLine: Boolean = true,
    maxLines: Int = if (singleLine) 1 else 6,
    keyboardOptions: KeyboardOptions = KeyboardOptions.Default,
    keyboardActions: KeyboardActions = KeyboardActions.Default,
    shape: RoundedCornerShape = RoundedCornerShape(24.dp),
    isError: Boolean = false,
) {
    val interaction = remember { MutableInteractionSource() }
    val focused by interaction.collectIsFocusedAsState()
    val edge by animateColorAsState(
        when {
            isError -> Notch.Danger
            focused -> Notch.InputBorderFocused
            else -> Notch.InputBorder
        },
        tween(180), label = "edge",
    )
    val textStyle = MaterialTheme.typography.bodyLarge.copy(color = Notch.PrimaryText)
    BasicTextField(
        value = value,
        onValueChange = onValueChange,
        singleLine = singleLine,
        maxLines = maxLines,
        textStyle = textStyle,
        cursorBrush = SolidColor(Notch.Accent),
        keyboardOptions = keyboardOptions,
        keyboardActions = keyboardActions,
        interactionSource = interaction,
        modifier = modifier,
        decorationBox = { inner ->
            Box(
                Modifier
                    .clip(shape)
                    .background(Notch.Input)
                    .border(1.dp, edge, shape)
                    .heightIn(min = 48.dp)
                    .padding(horizontal = 18.dp, vertical = 13.dp),
                contentAlignment = Alignment.CenterStart,
            ) {
                if (value.isEmpty()) Text(placeholder, style = textStyle, color = Notch.TertiaryText, maxLines = 1, overflow = TextOverflow.Ellipsis)
                inner()
            }
        },
    )
}

/** Connection label and colour, shared by the island and Settings. */
fun statusOf(state: LinkState): Pair<String, Color> = when (state) {
    is LinkState.Connected -> "Connected" to Notch.Success
    is LinkState.Connecting, LinkState.Idle, is LinkState.Pairing -> "Connecting…" to Notch.SecondaryText
    is LinkState.Disconnected -> if (state.final) "Not connected" to Notch.Danger else "Reconnecting…" to Notch.SecondaryText
    is LinkState.PairFailed -> "Not connected" to Notch.Danger
}

/** A status dot that breathes while the link isn't up (as on the notch's Phone page). */
@Composable
fun StatusDot(color: Color, breathing: Boolean, modifier: Modifier = Modifier, size: Dp = 8.dp) {
    val c by animateColorAsState(color, tween(300), label = "dot")
    val pulse by rememberInfiniteTransition(label = "dot").animateFloat(
        initialValue = 1f, targetValue = 0.35f,
        animationSpec = infiniteRepeatable(tween(900, easing = LinearEasing), RepeatMode.Reverse), label = "dot",
    )
    Box(modifier.size(size).graphicsLayer { alpha = if (breathing) pulse else 1f }.clip(CircleShape).background(c))
}

/**
 * The island: a dark capsule at the top, the phone's version of the notch. It shows the PC's name and the connection,
 * and morphs (width, text) with a spring when the state changes. Tap it for details.
 */
@Composable
fun IslandHeader(pcName: String, state: LinkState, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val (label, color) = statusOf(state)
    val connected = state is LinkState.Connected
    val interaction = remember { MutableInteractionSource() }
    Row(
        modifier
            .pressScale(interaction, 0.97f)
            .clip(CircleShape)
            .background(Notch.Card)
            .border(1.dp, Notch.CardBorder, CircleShape)
            .clickable(interaction, indication = null, onClickLabel = "Connection details", onClick = onClick)
            .animateContentSize(NotchMotion.morph())
            .padding(start = 6.dp, end = 18.dp, top = 6.dp, bottom = 6.dp),
        verticalAlignment = Alignment.CenterVertically,
    ) {
        Box(
            Modifier.size(36.dp).clip(CircleShape).background(if (connected) Notch.Accent.copy(alpha = 0.18f) else Notch.Tile),
            contentAlignment = Alignment.Center,
        ) {
            Icon(
                painterResource(R.drawable.ic_stat_link), contentDescription = null,
                tint = if (connected) Notch.AccentReadable else Notch.SecondaryText, modifier = Modifier.size(18.dp),
            )
        }
        Column(Modifier.padding(start = 10.dp)) {
            Text(pcName, style = MaterialTheme.typography.titleSmall, color = Notch.PrimaryText, maxLines = 1, overflow = TextOverflow.Ellipsis)
            Row(verticalAlignment = Alignment.CenterVertically) {
                StatusDot(color, breathing = !connected, size = 7.dp)
                AnimatedContent(
                    targetState = label,
                    transitionSpec = {
                        (slideInVertically { it / 2 } + fadeIn(tween(180))) togetherWith (slideOutVertically { -it / 2 } + fadeOut(tween(120)))
                    },
                    label = "status",
                ) { text ->
                    Text(text, style = MaterialTheme.typography.labelMedium, color = Notch.SecondaryText, modifier = Modifier.padding(start = 6.dp))
                }
            }
        }
    }
}

/** A section title above a card (the notch's card headers). */
@Composable
fun SectionLabel(text: String, modifier: Modifier = Modifier) {
    Text(
        text.uppercase(),
        style = MaterialTheme.typography.labelSmall.copy(letterSpacing = MaterialTheme.typography.labelSmall.letterSpacing * 4),
        color = Notch.TertiaryText,
        modifier = modifier.padding(start = 6.dp, bottom = 8.dp),
    )
}

/** A thin divider inside cards. */
@Composable
fun CardDivider() {
    Box(Modifier.fillMaxWidth().padding(vertical = 12.dp).height(1.dp).background(Notch.CardBorder))
}

/** Plain text style helper for secondary lines. */
val secondaryText: TextStyle @Composable get() = MaterialTheme.typography.bodySmall.copy(color = Notch.SecondaryText)

/**
 * A PC and a phone with dots travelling between them (like the notch's phone illustration): a soft accent halo
 * behind, and while [active] the dots run left to right in the accent.
 */
@Composable
fun LinkIllustration(active: Boolean, modifier: Modifier = Modifier) {
    val transition = rememberInfiniteTransition(label = "link")
    val t by transition.animateFloat(0f, 1f, infiniteRepeatable(tween(1400, easing = LinearEasing)), label = "link t")
    val halo by animateFloatAsState(if (active) 1f else 0.3f, tween(600), label = "halo")
    Box(modifier.size(width = 220.dp, height = 120.dp), contentAlignment = Alignment.Center) {
        Canvas(Modifier.matchParentSize()) {
            drawCircle(
                Brush.radialGradient(
                    listOf(Notch.Accent.copy(alpha = 0.28f * halo), Color.Transparent),
                    center = center, radius = size.minDimension * 0.9f,
                ),
                radius = size.minDimension * 0.9f,
            )
        }
        Row(verticalAlignment = Alignment.CenterVertically) {
            // The PC: a screen on a base.
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Box(
                    Modifier.size(width = 72.dp, height = 48.dp).clip(RoundedCornerShape(8.dp)).background(Notch.Tile)
                        .border(1.dp, Notch.TileBorder, RoundedCornerShape(8.dp)).padding(6.dp),
                ) {
                    // The notch at the top of the PC's screen.
                    Box(Modifier.align(Alignment.TopCenter).size(width = 26.dp, height = 6.dp).clip(CircleShape).background(Notch.Black))
                }
                Box(Modifier.padding(top = 3.dp).size(width = 86.dp, height = 5.dp).clip(CircleShape).background(Notch.Tile))
            }
            Row(Modifier.padding(horizontal = 14.dp), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                repeat(4) { i ->
                    val phase = ((t * 4f) - i).let { ((it % 4f) + 4f) % 4f }
                    val lit = if (active) (1f - (phase.coerceAtMost(1.5f) / 1.5f)).coerceIn(0f, 1f) else 0f
                    val dotColor by animateColorAsState(if (active) Notch.Accent else Notch.TertiaryText, tween(300), label = "dot c")
                    Box(Modifier.size(6.dp).graphicsLayer { alpha = 0.3f + 0.7f * lit; scaleX = 1f + 0.3f * lit; scaleY = 1f + 0.3f * lit }.clip(CircleShape).background(dotColor))
                }
            }
            // The phone, with a little accent message on its screen.
            Box(
                Modifier.size(width = 34.dp, height = 60.dp).clip(RoundedCornerShape(9.dp)).background(Notch.Tile)
                    .border(1.dp, Notch.TileBorder, RoundedCornerShape(9.dp)).padding(5.dp),
            ) {
                Box(Modifier.align(Alignment.TopCenter).size(width = 10.dp, height = 3.dp).clip(CircleShape).background(Notch.Black))
                Column(Modifier.align(Alignment.BottomStart), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                    Box(Modifier.size(width = 16.dp, height = 5.dp).clip(CircleShape).background(Notch.Bubble))
                    Box(Modifier.align(Alignment.End).size(width = 14.dp, height = 5.dp).clip(CircleShape).background(if (active) Notch.Accent else Notch.Bubble))
                }
            }
        }
    }
}


/** A fixed gap. */
@Composable
fun Gap(size: Dp) = Box(Modifier.size(size))

/** Fades content out towards the top edge over [height], so a scrolling list melts into the glow behind it. */
fun Modifier.fadeTopEdge(height: Dp = 28.dp): Modifier = this
    .graphicsLayer { compositingStrategy = androidx.compose.ui.graphics.CompositingStrategy.Offscreen }
    .drawWithContent {
        drawContent()
        val h = height.toPx()
        drawRect(
            Brush.verticalGradient(listOf(Color.Transparent, Color.Black), startY = 0f, endY = h),
            size = androidx.compose.ui.geometry.Size(size.width, h),
            blendMode = androidx.compose.ui.graphics.BlendMode.DstIn,
        )
    }
