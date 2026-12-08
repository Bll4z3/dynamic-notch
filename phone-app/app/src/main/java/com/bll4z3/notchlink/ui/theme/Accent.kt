package com.bll4z3.notchlink.ui.theme

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.graphics.Color
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt

/** One accent the user can pick: the notch's own presets (`Services/CustomSettings.cs` AccentPresets), same ids. */
data class AccentPreset(val id: String, val name: String, val color: Color)

object AccentPresets {
    val All = listOf(
        AccentPreset("pink", "Pink", Color(0xFFFF375F)),
        AccentPreset("red", "Red", Color(0xFFFF453A)),
        AccentPreset("orange", "Orange", Color(0xFFFF9F0A)),
        AccentPreset("amber", "Amber", Color(0xFFFFD60A)),
        AccentPreset("green", "Green", Color(0xFF30D158)),
        AccentPreset("teal", "Teal", Color(0xFF40C8E0)),
        AccentPreset("blue", "Blue", Color(0xFF0A84FF)),
        AccentPreset("indigo", "Indigo", Color(0xFF5E5CE6)),
        AccentPreset("purple", "Purple", Color(0xFFBF5AF2)),
        AccentPreset("mono", "Mono White", Color(0xFFF5F5F7)),
    )
    const val DEFAULT = "pink"

    fun byId(id: String?): AccentPreset = All.firstOrNull { it.id == id } ?: All.first()
}

/**
 * The colours drawn from one accent, worked out like the notch's `Theme/AccentPalette.cs`: [base] for fills, [readable]
 * lifted until it reads on black (WCAG 4.5:1) for text and icons, [onAccent] black or white for text on the accent.
 */
data class AccentColors(val base: Color, val readable: Color, val onAccent: Color) {
    companion object {
        private val Black = Color(0xFF0A0A0C)
        private val White = Color(0xFFFFFFFF)
        private val Surface = Color(0xFF000000)

        fun from(c: Color): AccentColors {
            val (h, s, l) = toHsl(c)
            var readable = c
            var ll = l
            while (contrast(readable, Surface) < 4.5 && ll < 0.95) {
                readable = fromHsl(h, s, ll)
                ll += 0.03
            }
            val on = if (contrast(Black, c) >= contrast(White, c)) Black else White
            return AccentColors(c, readable, on)
        }

        private fun luminance(c: Color): Double {
            fun ch(v: Float) = if (v <= 0.03928) v / 12.92 else ((v + 0.055) / 1.055).pow(2.4)
            return 0.2126 * ch(c.red) + 0.7152 * ch(c.green) + 0.0722 * ch(c.blue)
        }

        private fun contrast(a: Color, b: Color): Double {
            val la = luminance(a)
            val lb = luminance(b)
            return (max(la, lb) + 0.05) / (min(la, lb) + 0.05)
        }

        private fun toHsl(c: Color): Triple<Double, Double, Double> {
            val r = c.red.toDouble()
            val g = c.green.toDouble()
            val b = c.blue.toDouble()
            val mx = max(r, max(g, b))
            val mn = min(r, min(g, b))
            val l = (mx + mn) / 2
            val d = mx - mn
            if (d < 1e-9) return Triple(0.0, 0.0, l)
            val s = d / (1 - abs(2 * l - 1))
            var h = when (mx) {
                r -> 60 * (((g - b) / d) % 6)
                g -> 60 * ((b - r) / d + 2)
                else -> 60 * ((r - g) / d + 4)
            }
            if (h < 0) h += 360
            return Triple(h, s.coerceIn(0.0, 1.0), l)
        }

        private fun fromHsl(h0: Double, s0: Double, l0: Double): Color {
            val h = ((h0 % 360) + 360) % 360
            val s = s0.coerceIn(0.0, 1.0)
            val l = l0.coerceIn(0.0, 1.0)
            val ch = (1 - abs(2 * l - 1)) * s
            val x = ch * (1 - abs(h / 60 % 2 - 1))
            val m = l - ch / 2
            val (r, g, b) = when {
                h < 60 -> Triple(ch, x, 0.0)
                h < 120 -> Triple(x, ch, 0.0)
                h < 180 -> Triple(0.0, ch, x)
                h < 240 -> Triple(0.0, x, ch)
                h < 300 -> Triple(x, 0.0, ch)
                else -> Triple(ch, 0.0, x)
            }
            fun v(d: Double) = ((d + m).coerceIn(0.0, 1.0) * 255).roundToInt()
            return Color(v(r), v(g), v(b))
        }
    }
}

/**
 * The accent the phone app uses right now (Settings ▸ Accent colour). Snapshot state: every screen reading
 * [Notch.Accent] / [Notch.OnAccent] / [Notch.AccentReadable] recolours as soon as it changes.
 */
object NotchAccent {
    var colors by mutableStateOf(AccentColors.from(AccentPresets.byId(AccentPresets.DEFAULT).color))
        private set
    var presetId by mutableStateOf(AccentPresets.DEFAULT)
        private set

    fun apply(id: String?) {
        val preset = AccentPresets.byId(id)
        presetId = preset.id
        colors = AccentColors.from(preset.color)
    }
}
