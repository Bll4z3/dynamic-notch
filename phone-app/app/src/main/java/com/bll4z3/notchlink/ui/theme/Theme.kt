package com.bll4z3.notchlink.ui.theme

import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.darkColorScheme
import androidx.compose.runtime.Composable

/** The notch's palette as a Material colour scheme, so Material components (dialogs, menus, snackbars) match. */
private val NotchColors = darkColorScheme(
    primary = Notch.Accent,
    onPrimary = Notch.OnAccent,
    primaryContainer = Notch.Accent,
    onPrimaryContainer = Notch.OnAccent,
    secondary = Notch.PillButton,
    onSecondary = Notch.PillButtonText,
    tertiary = Notch.AccentReadable,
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
    onError = Notch.OnAccent,
    errorContainer = Notch.Danger.copy(alpha = 0.16f),
    onErrorContainer = Notch.PrimaryText,
    scrim = Notch.OverlayDim,
)

/** Always dark, like the notch (it's black on every PC theme). */
@Composable
fun NotchLinkTheme(content: @Composable () -> Unit) {
    MaterialTheme(colorScheme = NotchColors, typography = Typography, content = content)
}
