package com.bll4z3.notchlink.ui.theme

import androidx.compose.material3.Typography
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.Font
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.sp
import com.bll4z3.notchlink.R

/** Inter, the notch's font (bundled from the PC app, OFL: assets/licenses/Inter-LICENSE.txt). */
val Inter = FontFamily(
    Font(R.font.inter_regular, FontWeight.Normal),
    Font(R.font.inter_medium, FontWeight.Medium),
    Font(R.font.inter_semibold, FontWeight.SemiBold),
    Font(R.font.inter_bold, FontWeight.Bold),
)

private fun style(size: Int, line: Int, weight: FontWeight = FontWeight.Normal, tracking: Double = 0.0) = TextStyle(
    fontFamily = Inter,
    fontWeight = weight,
    fontSize = size.sp,
    lineHeight = line.sp,
    letterSpacing = tracking.sp,
)

/** The notch's type scale (caption 11, body 13, title 16 on the PC), sized up for a phone held at arm's length. */
val Typography = Typography(
    displaySmall = style(32, 38, FontWeight.SemiBold, -0.6),
    headlineMedium = style(26, 32, FontWeight.SemiBold, -0.4),
    headlineSmall = style(22, 28, FontWeight.SemiBold, -0.3),
    titleLarge = style(20, 26, FontWeight.SemiBold, -0.2),
    titleMedium = style(17, 22, FontWeight.SemiBold, -0.1),
    titleSmall = style(15, 20, FontWeight.SemiBold),
    bodyLarge = style(16, 22),
    bodyMedium = style(14, 20),
    bodySmall = style(13, 18),
    labelLarge = style(15, 20, FontWeight.SemiBold),
    labelMedium = style(13, 16, FontWeight.Medium),
    labelSmall = style(11, 14, FontWeight.Medium, 0.2),
)
