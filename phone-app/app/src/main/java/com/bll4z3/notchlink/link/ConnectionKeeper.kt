package com.bll4z3.notchlink.link

import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.launch

/**
 * Decides when the phone keeps connected to its PC: while anyone holds it (the app on screen, or
 * [com.bll4z3.notchlink.service.LinkService] in the background). While held it runs the reconnect loop and the network
 * monitor, and searches with mDNS only while not connected (searching costs battery and isn't needed once connected).
 */
class ConnectionKeeper(
    private val link: LinkRepository,
    private val discovery: PcDiscovery,
    private val network: NetworkMonitor,
    private val scope: CoroutineScope,
) {
    private val holders = mutableSetOf<String>()
    private var watcher: Job? = null

    @Synchronized
    fun hold(who: String) {
        holders += who
        if (holders.size > 1) {
            link.startAutoConnect() // e.g. retry after a final stop the user just cleared
            return
        }
        network.start()
        link.startAutoConnect()
        watcher = scope.launch {
            // Just paired (or paired again): the loop ended when there was no pairing, so start it again.
            launch { link.paired.collect { pc -> if (pc != null) link.startAutoConnect() } }
            combine(link.state, link.paired) { state, pc -> pc != null && state !is LinkState.Connected }
                .distinctUntilChanged()
                .collect { search -> if (search) discovery.start() else discovery.stop() }
        }
    }

    @Synchronized
    fun release(who: String) {
        if (!holders.remove(who) || holders.isNotEmpty()) return
        watcher?.cancel()
        watcher = null
        discovery.stop()
        network.stop()
        link.stopAutoConnect() // an open connection stays up; it just isn't retried any more
    }
}
