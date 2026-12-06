package com.bll4z3.notchlink.ui

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import com.bll4z3.notchlink.NotchLinkApp
import com.bll4z3.notchlink.link.PairingLink

/** The screens' view model: a thin layer over the app-wide pairing, discovery and connection (see [NotchLinkApp]). */
class LinkViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as NotchLinkApp

    val state = app.link.state
    val items = app.link.items
    val paired = app.link.paired
    val loaded = app.link.loaded
    val notice = app.link.notice

    val lastManualAddress: String get() = app.identity.lastManualAddress

    /** While the screen is in front: look for the PC on the network and keep connected to it. */
    fun resume() {
        app.discovery.start()
        app.link.startAutoConnect()
    }

    fun pause() {
        app.discovery.stop()
        app.link.stopAutoConnect() // an open connection stays up; retries stop (the service takes over in Phase 6)
    }

    /** A scanned or pasted pairing link. Returns an error message, or null when pairing started. */
    fun pair(text: String?, extraHost: String? = null): String? {
        val link = PairingLink.parse(text).getOrElse { return it.message }
        if (link.expired) return "This pairing code has expired. Make a new one on the PC."
        app.link.pair(link, extraHost)
        return null
    }

    fun unpair() = app.link.unpair()
    fun forget() = app.link.forget()
    fun retry() = app.link.retry()
    fun disconnect() = app.link.disconnect()
    fun send(text: String): Boolean = app.link.sendText(text)

    /** "192.168.1.20", "192.168.1.20:52525" or "[fe80::1]:52525". Returns an error message, or null when it started. */
    fun connectManual(input: String): String? {
        val text = input.trim()
        if (text.isEmpty()) return "Type the PC's IP address (Settings ▸ Notch Link on the PC shows it)."
        val (host, port) = parseAddress(text) ?: return "That doesn't look like an IP address."
        app.identity.lastManualAddress = text
        app.link.connectManual(host, port)
        return null
    }

    private fun parseAddress(text: String): Pair<String, Int?>? {
        val bracketed = Regex("""^\[([0-9a-fA-F:.%a-zA-Z]+)](?::(\d+))?$""").matchEntire(text)
        if (bracketed != null) return bracketed.groupValues[1] to bracketed.groupValues[2].toIntOrNull()
        val parts = text.split(':')
        return when {
            parts.size == 1 -> text.takeIf(::looksLikeHost)?.let { it to null }
            parts.size == 2 -> {
                val port = parts[1].toIntOrNull()?.takeIf { it in 1..65535 } ?: return null
                parts[0].takeIf(::looksLikeHost)?.let { it to port }
            }
            else -> text to null // bare IPv6
        }
    }

    private fun looksLikeHost(s: String) = s.isNotEmpty() && s.all { it.isLetterOrDigit() || it == '.' || it == '-' }
}
