package com.bll4z3.notchlink.link

import android.content.Context
import android.net.nsd.NsdManager
import android.net.nsd.NsdServiceInfo
import android.os.Build
import android.util.Log
import androidx.annotation.RequiresApi
import com.bll4z3.notchlink.protocol.ProtocolInfo
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import java.net.Inet4Address
import java.net.InetAddress
import java.util.concurrent.Executors

/** A PC found over mDNS (protocol.md §3). [host] is an IP address, IPv4 when the PC has one. */
data class DiscoveredPc(
    val serviceName: String,
    val pcId: String?,
    val pcName: String,
    val host: String,
    val port: Int,
    val protocolVersion: Int?,
)

/**
 * Finds Notch Link PCs on the local network with [NsdManager] (`_notchlink._tcp`), resolves each to an address and
 * reads its TXT records (pcId, pcName, v). On Android 17+ this needs ACCESS_LOCAL_NETWORK.
 * Android 14+ uses ServiceInfoCallback (it also follows IP changes); older versions resolve one service at a time.
 */
class PcDiscovery(context: Context) {
    private val nsd = context.getSystemService(NsdManager::class.java)
    private val executor = Executors.newSingleThreadExecutor()
    private val _pcs = MutableStateFlow<List<DiscoveredPc>>(emptyList())
    private val _searching = MutableStateFlow(false)
    private val _error = MutableStateFlow<String?>(null)

    val pcs: StateFlow<List<DiscoveredPc>> = _pcs.asStateFlow()
    val searching: StateFlow<Boolean> = _searching.asStateFlow()
    val error: StateFlow<String?> = _error.asStateFlow()

    private var discoveryListener: NsdManager.DiscoveryListener? = null
    private val infoCallbacks = mutableMapOf<String, NsdManager.ServiceInfoCallback>()
    private val resolveQueue = ArrayDeque<NsdServiceInfo>()
    private var resolving = false

    @Synchronized
    fun start() {
        if (discoveryListener != null) return
        _error.value = null
        val listener = object : NsdManager.DiscoveryListener {
            override fun onDiscoveryStarted(serviceType: String) {
                _searching.value = true
            }

            override fun onDiscoveryStopped(serviceType: String) {
                _searching.value = false
            }

            override fun onStartDiscoveryFailed(serviceType: String, errorCode: Int) {
                Log.w(TAG, "Discovery failed to start: $errorCode")
                _error.value = "Couldn't search the network (error $errorCode)"
                _searching.value = false
                synchronized(this@PcDiscovery) { discoveryListener = null }
            }

            override fun onStopDiscoveryFailed(serviceType: String, errorCode: Int) {
                Log.w(TAG, "Discovery failed to stop: $errorCode")
            }

            override fun onServiceFound(info: NsdServiceInfo) {
                Log.d(TAG, "Found ${info.serviceName}")
                resolve(info)
            }

            override fun onServiceLost(info: NsdServiceInfo) {
                Log.d(TAG, "Lost ${info.serviceName}")
                forget(info.serviceName)
            }
        }
        discoveryListener = listener
        try {
            nsd.discoverServices(ProtocolInfo.SERVICE_TYPE, NsdManager.PROTOCOL_DNS_SD, listener)
        } catch (e: Exception) {
            Log.w(TAG, "discoverServices threw", e)
            _error.value = "Couldn't search the network: ${e.message}"
            discoveryListener = null
        }
    }

    @Synchronized
    fun stop() {
        discoveryListener?.let { runCatching { nsd.stopServiceDiscovery(it) } }
        discoveryListener = null
        if (Build.VERSION.SDK_INT >= 34) {
            infoCallbacks.values.forEach { runCatching { nsd.unregisterServiceInfoCallback(it) } }
        }
        infoCallbacks.clear()
        resolveQueue.clear()
        resolving = false
        _searching.value = false
        _pcs.value = emptyList()
    }

    private fun resolve(info: NsdServiceInfo) {
        if (Build.VERSION.SDK_INT >= 34) watch(info) else enqueueResolve(info)
    }

    @RequiresApi(34)
    @Synchronized
    private fun watch(info: NsdServiceInfo) {
        if (infoCallbacks.containsKey(info.serviceName)) return
        val callback = object : NsdManager.ServiceInfoCallback {
            override fun onServiceInfoCallbackRegistrationFailed(errorCode: Int) {
                Log.w(TAG, "Resolve failed for ${info.serviceName}: $errorCode")
            }

            override fun onServiceUpdated(updated: NsdServiceInfo) {
                publish(updated, updated.hostAddresses)
            }

            override fun onServiceLost() = forget(info.serviceName)
            override fun onServiceInfoCallbackUnregistered() {}
        }
        infoCallbacks[info.serviceName] = callback
        runCatching { nsd.registerServiceInfoCallback(info, executor, callback) }
            .onFailure { Log.w(TAG, "registerServiceInfoCallback threw", it); infoCallbacks.remove(info.serviceName) }
    }

    // ---- Android 8–13: NsdManager resolves one service at a time ----

    @Synchronized
    private fun enqueueResolve(info: NsdServiceInfo) {
        resolveQueue.addLast(info)
        if (!resolving) resolveNext()
    }

    @Suppress("DEPRECATION")
    @Synchronized
    private fun resolveNext() {
        val next = resolveQueue.removeFirstOrNull() ?: run { resolving = false; return }
        resolving = true
        nsd.resolveService(next, object : NsdManager.ResolveListener {
            override fun onResolveFailed(info: NsdServiceInfo, errorCode: Int) {
                Log.w(TAG, "Resolve failed for ${info.serviceName}: $errorCode")
                resolveNext()
            }

            override fun onServiceResolved(info: NsdServiceInfo) {
                publish(info, listOfNotNull(info.host))
                resolveNext()
            }
        })
    }

    private fun publish(info: NsdServiceInfo, addresses: List<InetAddress>) {
        val address = addresses.firstOrNull { it is Inet4Address } ?: addresses.firstOrNull() ?: return
        fun txt(key: String) = info.attributes[key]?.let { String(it, Charsets.UTF_8) }
        val pc = DiscoveredPc(
            serviceName = info.serviceName,
            pcId = txt("pcId"),
            pcName = txt("pcName") ?: info.serviceName,
            host = address.hostAddress ?: return,
            port = info.port.takeIf { it > 0 } ?: ProtocolInfo.PORT,
            protocolVersion = txt("v")?.toIntOrNull(),
        )
        Log.d(TAG, "Resolved $pc")
        _pcs.update { list -> (list.filterNot { it.serviceName == pc.serviceName } + pc).sortedBy { it.pcName.lowercase() } }
    }

    @Synchronized
    private fun forget(serviceName: String) {
        if (Build.VERSION.SDK_INT >= 34) {
            infoCallbacks.remove(serviceName)?.let { runCatching { nsd.unregisterServiceInfoCallback(it) } }
        }
        _pcs.update { list -> list.filterNot { it.serviceName == serviceName } }
    }

    private companion object {
        const val TAG = "NotchLink.Discovery"
    }
}
