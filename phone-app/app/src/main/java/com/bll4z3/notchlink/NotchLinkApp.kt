package com.bll4z3.notchlink

import android.app.Application
import com.bll4z3.notchlink.link.DeviceIdentity
import com.bll4z3.notchlink.link.LinkRepository
import com.bll4z3.notchlink.link.PcDiscovery
import com.bll4z3.notchlink.link.SecureStore
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob

/**
 * Holds the app-wide Notch Link objects, so the connection outlives the screen (rotation, leaving the app). In Phase 6
 * a foreground service takes over [link] so it also survives the app being in the background.
 */
class NotchLinkApp : Application() {
    val appScope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    val identity by lazy { DeviceIdentity(this) }
    val discovery by lazy { PcDiscovery(this) }
    val store by lazy { SecureStore(this) }
    val link by lazy { LinkRepository(identity, store, discovery, appScope) }
}
