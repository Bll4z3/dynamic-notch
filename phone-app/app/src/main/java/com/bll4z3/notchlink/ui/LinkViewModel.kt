package com.bll4z3.notchlink.ui

import android.app.Application
import androidx.lifecycle.AndroidViewModel
import com.bll4z3.notchlink.NotchLinkApp
import com.bll4z3.notchlink.link.DiscoveredPc
import com.bll4z3.notchlink.protocol.ProtocolInfo

/** The debug screen's view model: a thin layer over the app-wide discovery and connection (see [NotchLinkApp]). */
class LinkViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as NotchLinkApp

    val state = app.link.state
    val items = app.link.items
    val pcs = app.discovery.pcs
    val searching = app.discovery.searching
    val discoveryError = app.discovery.error

    val lastManualAddress: String get() = app.identity.lastManualAddress

    fun startDiscovery() = app.discovery.start()
    fun stopDiscovery() = app.discovery.stop()

    fun connect(pc: DiscoveredPc) = app.link.connect(pc.host, pc.port)

    /** "192.168.1.20", "192.168.1.20:52525" or "[fe80::1]:52525". Returns an error message, or null when it started. */
    fun connectManual(input: String): String? {
        val text = input.trim()
        if (text.isEmpty()) return "Type the PC's IP address (Settings ▸ Notch Link on the PC shows it)."
        val (host, port) = parseAddress(text) ?: return "That doesn't look like an IP address."
        app.identity.lastManualAddress = text
        app.link.connect(host, port)
        return null
    }

    fun disconnect() = app.link.disconnect()
    fun send(text: String): Boolean = app.link.sendText(text)

    private fun parseAddress(text: String): Pair<String, Int>? {
        val bracketed = Regex("""^\[([0-9a-fA-F:.%a-zA-Z]+)](?::(\d+))?$""").matchEntire(text)
        if (bracketed != null) return bracketed.groupValues[1] to (bracketed.groupValues[2].toIntOrNull() ?: ProtocolInfo.PORT)
        val parts = text.split(':')
        return when {
            parts.size == 1 -> text.takeIf(::looksLikeHost)?.let { it to ProtocolInfo.PORT }
            parts.size == 2 -> {
                val port = parts[1].toIntOrNull()?.takeIf { it in 1..65535 } ?: return null
                parts[0].takeIf(::looksLikeHost)?.let { it to port }
            }
            else -> text to ProtocolInfo.PORT // bare IPv6
        }
    }

    private fun looksLikeHost(s: String) = s.isNotEmpty() && s.all { it.isLetterOrDigit() || it == '.' || it == '-' }
}
