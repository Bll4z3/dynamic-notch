package com.bll4z3.notchlink.ui.theme

import androidx.compose.animation.core.FiniteAnimationSpec
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import kotlin.math.PI

/**
 * The notch's design tokens, copied from the PC app's `Theme/Theme.cs` so the phone looks like the notch: pure black,
 * near-black cards with a hairline edge, Inter, the accent with a soft glow, white pill buttons and switches.
 * Change a value here and on the PC together.
 */
object Notch {
    // ---- Colours (Theme.cs) ----
    val Black = Color(0xFF000000)
    /** The accent picked in Settings (default Theme.DefaultAccent, pink): see [NotchAccent]. */
    val Accent: Color get() = NotchAccent.colors.base
    /** Text and icons on the accent: black or white, whichever reads better (AccentPalette.OnAccent). */
    val OnAccent: Color get() = NotchAccent.colors.onAccent
    /** The accent made lighter for text on black (Theme.AccentReadable). */
    val AccentReadable: Color get() = NotchAccent.colors.readable
    val PrimaryText = Color(0xFFF5F5F7)
    val SecondaryText = Color(0xFFA1A1A6)
    val TertiaryText = Color(0xFF6E6E73)
    val Card = Color(0xFF101012)
    val CardBorder = Color(0x12FFFFFF)
    val Tile = Color(0xFF1A1A1D)
    val TileBorder = Color(0x16FFFFFF)
    val Input = Color(0xFF161619)
    val InputBorder = Color(0x1CFFFFFF)
    val InputBorderFocused = Color(0x40FFFFFF)
    /** The other side's bubbles (Theme.QuestionCardColor). */
    val Bubble = Color(0x14FFFFFF)
    val Track = Color(0x30FFFFFF)
    val Danger = Color(0xFFFF453A)
    val Success = Color(0xFF30D158)
    val PillButton = Color(0xFFF5F5F7)
    val PillButtonText = Color(0xFF0A0A0C)
    val QuietPill = Color(0xFF1C1C20)
    val SwitchOn = Color(0xFFF5F5F7)
    val SwitchOff = Color(0xFF3A3A3E)
    val SwitchThumbOn = Color(0xFF0A0A0C)
    val SwitchThumbOff = Color(0xFFF5F5F7)
    val OverlayDim = Color(0x73000000)

    // ---- Shape (Theme.DefaultCornerRadius / Small) ----
    val Radius: Dp = 22.dp
    val RadiusSmall: Dp = 11.dp

    // ---- Spacing (Theme.S1…S5) ----
    val S1 = 4.dp
    val S2 = 8.dp
    val S3 = 12.dp
    val S4 = 16.dp
    val S5 = 20.dp
}

/**
 * Every motion value, matching the notch's `Views/PhoneMotion.cs` (springs given there as response + damping are
 * converted with stiffness = (2π / response)²).
 */
object NotchMotion {
    /** A spring from the notch's (response s, damping ratio) pair. */
    fun <T> spring(response: Double, damping: Float): FiniteAnimationSpec<T> =
        spring(dampingRatio = damping, stiffness = ((2 * PI / response) * (2 * PI / response)).toFloat())

    // A bubble arriving: slides in from its own side, rises, grows; light damping (hint of overshoot, no bounce).
    fun <T> arrive(): FiniteAnimationSpec<T> = spring(0.46, 0.8f)
    val ArriveSlideX = 22.dp
    val ArriveRiseY = 10.dp
    const val ArriveStartScale = 0.92f

    // Bursts (the queue after a reconnect).
    const val StaggerMs = 50L
    const val StaggerCapMs = 350L

    // Neighbours gliding to their new place, corners regrouping.
    const val GlideMs = 340
    const val CornerFadeMs = 180
    val GroupedGap = 2.dp
    val GroupGap = 8.dp
    /** Bubble corners (the notch's 14 / 5 / 2, a little larger for phone text). */
    val CornerRound = 18.dp
    val CornerJoined = 6.dp
    val CornerTail = 3.dp

    // Typing bubble.
    fun <T> typingIn(): FiniteAnimationSpec<T> = spring(0.38, 0.86f)
    const val TypingStartScale = 0.7f
    const val TypingOutMs = 160
    const val DotPeriodMs = 1150
    const val DotStaggerMs = 170

    // Pills popping in (the "new message" pill, the send button), and the island header morphing.
    fun <T> pop(): FiniteAnimationSpec<T> = spring(dampingRatio = 0.7f, stiffness = Spring.StiffnessMediumLow)
    fun <T> morph(): FiniteAnimationSpec<T> = spring(dampingRatio = 0.82f, stiffness = 380f)

    // The glow behind the island breathes while connected (Theme.GlowPulse*).
    const val GlowPulsePeriodMs = 4500
    const val GlowMaxAlpha = 0.5f
    const val GlowPulseAlpha = 0.12f

    fun <T> fade(ms: Int = 200): FiniteAnimationSpec<T> = tween(ms)
}
