package com.bll4z3.notchlink.link

import android.content.Context
import android.net.ConnectivityManager
import android.net.Network
import android.net.NetworkCapabilities
import android.util.Log

/**
 * Follows Android's default network and tells [LinkRepository.onNetworkChanged] when it appears, switches (e.g. back
 * on home Wi-Fi) or goes away, so the link retries at once instead of waiting out the backoff (protocol.md §9).
 * "Home Wi-Fi" isn't looked up by name (that needs the location permission): any Wi-Fi or Ethernet network counts, and
 * the pinned certificate decides whether the PC is really there.
 */
class NetworkMonitor(context: Context, private val link: LinkRepository) {
    private val cm = context.getSystemService(ConnectivityManager::class.java)
    private var callback: ConnectivityManager.NetworkCallback? = null
    private var current: Network? = null
    private var currentLocal = false

    @Synchronized
    fun start() {
        if (callback != null) return
        val cb = object : ConnectivityManager.NetworkCallback() {
            override fun onCapabilitiesChanged(network: Network, caps: NetworkCapabilities) {
                val local = caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) ||
                    caps.hasTransport(NetworkCapabilities.TRANSPORT_ETHERNET)
                val changed = synchronized(this@NetworkMonitor) {
                    val c = network != current || local != currentLocal
                    current = network
                    currentLocal = local
                    c
                }
                if (changed) {
                    Log.i(TAG, "Network: ${if (local) "Wi-Fi/Ethernet" else "other"} ($network)")
                    link.onNetworkChanged(available = true, local = local)
                }
            }

            override fun onLost(network: Network) {
                val wasCurrent = synchronized(this@NetworkMonitor) {
                    (network == current).also { if (it) current = null }
                }
                if (wasCurrent) {
                    Log.i(TAG, "Network lost ($network)")
                    link.onNetworkChanged(available = false, local = false)
                }
            }
        }
        callback = cb
        // The default-network callback calls onCapabilitiesChanged right away for the current network, if any.
        runCatching { cm.registerDefaultNetworkCallback(cb) }
            .onFailure { Log.w(TAG, "registerDefaultNetworkCallback failed", it); callback = null }
        if (cm.activeNetwork == null) link.onNetworkChanged(available = false, local = false)
    }

    @Synchronized
    fun stop() {
        callback?.let { runCatching { cm.unregisterNetworkCallback(it) } }
        callback = null
        current = null
    }

    private companion object {
        const val TAG = "NotchLink.Network"
    }
}
