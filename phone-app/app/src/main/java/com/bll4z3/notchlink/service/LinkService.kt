package com.bll4z3.notchlink.service

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.IBinder
import android.util.Log
import androidx.core.app.NotificationManagerCompat
import androidx.core.app.ServiceCompat
import androidx.core.content.ContextCompat
import com.bll4z3.notchlink.NotchLinkApp
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.notify.Notifier
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.launch

/**
 * Keeps the link to the paired PC up while the app is in the background: a foreground service of type
 * `remoteMessaging` (Android 14+: relaying text messages between the user's own devices), with a silent, minimum
 * priority notification showing the connection state. It holds the [com.bll4z3.notchlink.link.ConnectionKeeper], so the
 * reconnect loop, the network monitor and mDNS (only while disconnected) run while it does. No wake locks: the
 * protocol's 25 s heartbeat (and the PC's) keep the socket alive, and a foreground service keeps network access in Doze.
 * It stops itself when the phone is unpaired, the PC refuses it, or "Keep connected in the background" is turned off.
 */
class LinkService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val app get() = application as NotchLinkApp
    private var lastText: String? = null

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        if (!goForeground()) return
        app.keeper.hold(HOLDER)
        scope.launch {
            app.link.state.collect { state ->
                val n = app.notifier.connectionNotification(state)
                val text = n.extras.getCharSequence(android.app.Notification.EXTRA_TITLE)?.toString()
                if (text != lastText) {
                    lastText = text
                    if (app.notifier.canPost()) runCatching { NotificationManagerCompat.from(this@LinkService).notify(Notifier.ID_CONNECTION, n) }
                }
            }
        }
        scope.launch {
            combine(app.link.paired, app.link.state, app.settings.background) { pc, state, on ->
                pc == null || !on || (state is LinkState.Disconnected && state.final)
            }.distinctUntilChanged().collect { stop ->
                if (stop && app.link.loaded.value) {
                    Log.i(TAG, "Stopping: not paired, refused, or background connection turned off")
                    stopSelf()
                }
            }
        }
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        // Every startForegroundService() needs a startForeground() answer.
        goForeground()
        return START_STICKY
    }

    override fun onDestroy() {
        scope.cancel()
        app.keeper.release(HOLDER)
        super.onDestroy()
    }

    private fun goForeground(): Boolean = try {
        val type = if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_REMOTE_MESSAGING else 0
        ServiceCompat.startForeground(this, Notifier.ID_CONNECTION, app.notifier.connectionNotification(app.link.state.value), type)
        true
    } catch (e: Exception) {
        // E.g. ForegroundServiceStartNotAllowedException: Android didn't allow it right now. The app connects while open.
        Log.w(TAG, "Couldn't go foreground", e)
        stopSelf()
        false
    }

    companion object {
        private const val TAG = "NotchLink.Service"
        private const val HOLDER = "service"

        /** Starts the service if the phone is paired and the background connection is on. Safe to call repeatedly. */
        fun startIfWanted(context: Context) {
            val app = context.applicationContext as NotchLinkApp
            if (app.link.paired.value == null || !app.settings.background.value) return
            try {
                ContextCompat.startForegroundService(context, Intent(context, LinkService::class.java))
            } catch (e: Exception) {
                // Background-start restrictions (Android 12+): it starts next time the app is opened.
                Log.w(TAG, "Couldn't start the service", e)
            }
        }

        fun stop(context: Context) {
            context.stopService(Intent(context, LinkService::class.java))
        }
    }
}
