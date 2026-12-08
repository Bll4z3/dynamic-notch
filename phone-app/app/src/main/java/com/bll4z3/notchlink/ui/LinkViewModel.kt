package com.bll4z3.notchlink.ui

import android.app.Application
import android.content.ActivityNotFoundException
import android.net.Uri
import androidx.lifecycle.AndroidViewModel
import com.bll4z3.notchlink.data.TransferEntity
import com.bll4z3.notchlink.ui.theme.NotchAccent
import androidx.lifecycle.viewModelScope
import androidx.paging.cachedIn
import com.bll4z3.notchlink.NotchLinkApp
import com.bll4z3.notchlink.link.PairingLink
import com.bll4z3.notchlink.service.LinkService
import kotlinx.coroutines.launch

/** The screens' view model: a thin layer over the app-wide pairing, connection and chat (see [NotchLinkApp]). */
class LinkViewModel(application: Application) : AndroidViewModel(application) {
    private val app = application as NotchLinkApp

    val state = app.link.state
    val paired = app.link.paired
    val loaded = app.link.loaded
    val notice = app.link.notice
    val pcTyping = app.chat.pcTyping
    val messageCount = app.chat.messageCount
    val background = app.settings.background
    val notifications = app.settings.notifications
    val updateState = app.updates.state
    val autoCheckUpdates = app.settings.autoCheckUpdates
    fun setAutoCheckUpdates(on: Boolean) = app.settings.setAutoCheckUpdates(on)
    fun checkForUpdates() { viewModelScope.launch { app.updates.check(manual = true) } }

    /** The thread, newest first, paged for scroll-back. */
    val messages = app.chat.pages().cachedIn(viewModelScope)

    val lastManualAddress: String get() = app.identity.lastManualAddress
    val canPostNotifications: Boolean get() = app.notifier.canPost()
    var askedNotificationPermission: Boolean
        get() = app.settings.askedNotificationPermission
        set(value) { app.settings.askedNotificationPermission = value }

    /** The app is on screen: keep connected (and start the background service, if it's wanted). */
    fun resume() {
        app.keeper.hold(HOLDER)
        LinkService.startIfWanted(app)
    }

    /** Just paired, or the pairing finished loading: start the background service if it's wanted. */
    fun pairedChanged() = LinkService.startIfWanted(app)

    fun pause() {
        app.keeper.release(HOLDER) // the service, if running, keeps the link up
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
    fun disconnect() = app.link.disconnect()

    fun retry() {
        app.link.retry()
        LinkService.startIfWanted(app)
    }

    /** Sends (or queues) a message. [onError] gets a reason if it couldn't even be stored (e.g. too long). */
    fun send(text: String, onError: (String) -> Unit) {
        viewModelScope.launch { app.chat.sendText(text)?.let(onError) }
    }

    fun composerChanged(text: String) = app.chat.composerChanged(text)
    fun setChatVisible(visible: Boolean) = app.chat.setChatVisible(visible)
    fun delete(id: String) { viewModelScope.launch { app.chat.delete(id) } }
    fun clearHistory() { viewModelScope.launch { app.chat.clearHistory() } }

    fun setBackground(on: Boolean) {
        app.settings.setBackground(on)
        // Off: the service stops by itself once no file is moving.
        if (on) LinkService.startIfWanted(app) else if (app.transfers.summary.value == null) LinkService.stop(app)
    }

    /** Picks the app's accent colour (a preset id) and keeps it. Every screen recolours at once. */
    fun setAccent(id: String) {
        app.settings.accentPreset = id
        NotchAccent.apply(id)
    }

    // ---- Files (Phase 7) ----

    /** Live progress of moving files (FileTransfers.key → bytes), shown over the stored checkpoint. */
    val transferLive = app.transfers.live

    var askedStoragePermission: Boolean
        get() = app.settings.askedStoragePermission
        set(value) { app.settings.askedStoragePermission = value }

    /** Sends picked files (photos, videos, anything). [onDone] gets how many could be read. */
    fun sendFiles(uris: List<Uri>, onDone: (Int) -> Unit = {}) {
        if (uris.isEmpty()) return
        viewModelScope.launch { onDone(app.transfers.send(uris)) }
    }

    /** Offers a failed or cancelled file of mine again (a new transfer). False if it can't be read any more. */
    fun sendAgain(t: TransferEntity, onDone: (Int) -> Unit) {
        val uri = t.sourceUri?.let(Uri::parse) ?: return onDone(0)
        sendFiles(listOf(uri), onDone)
    }

    fun cancelTransfer(t: TransferEntity) {
        viewModelScope.launch { app.transfers.cancel(t.fileId, t.fromMe) }
    }

    /** Opens a finished file in another app. Returns an error to show, or null. */
    fun openFile(t: TransferEntity): String? {
        val intent = app.transfers.openIntent(t) ?: return "The file isn't on this phone any more."
        return try {
            app.startActivity(intent)
            null
        } catch (e: ActivityNotFoundException) {
            "No app on this phone opens this kind of file."
        } catch (e: SecurityException) {
            "Notch Link can't open this file any more."
        }
    }

    fun previewUri(t: TransferEntity): Uri? = app.transfers.previewUri(t)

    fun setNotifications(on: Boolean) {
        app.settings.setNotifications(on)
        if (!on) app.notifier.clear()
    }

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

    private companion object {
        const val HOLDER = "ui"
    }
}
