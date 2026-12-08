package com.bll4z3.notchlink.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.graphics.Color

/** The notch's palette as a Material colour scheme, so Material components (dialogs, menus, snackbars) match. */
private fun notchColors(accent: AccentColors) = darkColorScheme(
    primary = accent.base,
    onPrimary = accent.onAccent,
    primaryContainer = accent.base,
    onPrimaryContainer = accent.onAccent,
    secondary = Notch.PillButton,
    onSecondary = Notch.PillButtonText,
    tertiary = accent.readable,
    background = Notch.Black,
    onBackground = Notch.PrimaryText,
    surface = Notch.Black,
    onSurface = Notch.PrimaryText,
    surfaceVariant = Notch.Tile,
    onSurfaceVariant = Notch.SecondaryText,
    surfaceContainerLowest = Notch.Black,
    surfaceContainerLow = Notch.Card,
    surfaceContainer = Notch.Card,
    surfaceContainerHigh = Notch.Tile,
    surfaceContainerHighest = Notch.QuietPill,
    inverseSurface = Notch.PillButton,
    inverseOnSurface = Notch.PillButtonText,
    outline = Notch.TertiaryText,
    outlineVariant = Notch.TileBorder,
    error = Notch.Danger,
    onError = Color.White,
    errorContainer = Notch.Danger.copy(alpha = 0.16f),
    onErrorContainer = Notch.PrimaryText,
    scrim = Notch.OverlayDim,
)

/** Always dark, like the notch (it's black on every PC theme), in the accent picked in Settings. */
@Composable
fun NotchLinkTheme(content: @Composable () -> Unit) {
    val accent = NotchAccent.colors
    val scheme = remember(accent) { notchColors(accent) }
    MaterialTheme(colorScheme = scheme, typography = Typography, content = content)
}
