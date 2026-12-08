package com.bll4z3.notchlink

import android.app.Application
import com.bll4z3.notchlink.data.AppSettings
import com.bll4z3.notchlink.data.ChatDatabase
import com.bll4z3.notchlink.link.ChatRepository
import com.bll4z3.notchlink.link.ConnectionKeeper
import com.bll4z3.notchlink.link.DeviceIdentity
import com.bll4z3.notchlink.link.FileTransfers
import com.bll4z3.notchlink.service.LinkService
import com.bll4z3.notchlink.ui.theme.NotchAccent
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.launch
import com.bll4z3.notchlink.link.LinkRepository
import com.bll4z3.notchlink.link.NetworkMonitor
import com.bll4z3.notchlink.link.PcDiscovery
import com.bll4z3.notchlink.link.SecureStore
import com.bll4z3.notchlink.notify.Notifier
import com.bll4z3.notchlink.update.UpdateChecker
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob

/**
 * Holds the app-wide Notch Link objects, so the connection outlives the screen (rotation, leaving the app); the
 * foreground service ([com.bll4z3.notchlink.service.LinkService]) keeps them working in the background.
 */
class NotchLinkApp : Application() {
    val appScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    val identity by lazy { DeviceIdentity(this) }
    val settings by lazy { AppSettings(this) }
    val discovery by lazy { PcDiscovery(this) }
    val store by lazy { SecureStore(this) }
    val database by lazy { ChatDatabase.open(this) }
    val link by lazy { LinkRepository(identity, store, discovery, appScope) }
    val notifier by lazy { Notifier(this, link, database.chat()) }
    val transfers by lazy { FileTransfers(this, database.chat(), link, appScope).also { it.notifier = notifier } }
    val chat by lazy { ChatRepository(database.chat(), link, settings, notifier, appScope, transfers).also { link.listener = it } }
    val keeper by lazy { ConnectionKeeper(link, discovery, NetworkMonitor(this, link), appScope) }
    val updates by lazy { UpdateChecker(settings, appScope) { notifier.showUpdate(it) } }

    override fun onCreate() {
        super.onCreate()
        NotchAccent.apply(settings.accentPreset) // before the first screen draws
        chat // wires itself up as the link's listener before anything connects
        updates.start() // the daily check for a newer Notch Link (Settings ▸ Updates)
        // Files moving keep the service (and so the connection) up, even with "Keep connected in the background" off.
        appScope.launch {
            transfers.summary.map { it != null }.distinctUntilChanged().collect { moving ->
                if (moving) LinkService.startIfWanted(this@NotchLinkApp)
            }
        }
    }
}
