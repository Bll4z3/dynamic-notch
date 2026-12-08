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
import com.bll4z3.notchlink.link.TransferSummary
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
 * `remoteMessaging` (Android 14+: relaying messages between the user's own devices), with a silent, minimum priority
 * notification showing the connection state. While files move (Phase 7) it also declares `dataSync` and its
 * notification shows the transfer's progress with Cancel; Android 15+ allows `dataSync` 6 hours a day, after which it
 * carries on as `remoteMessaging` alone ([onTimeout]). It holds the [com.bll4z3.notchlink.link.ConnectionKeeper], so the
 * reconnect loop, the network monitor and mDNS (only while disconnected) run while it does. No wake locks: the
 * protocol's 25 s heartbeat (and the PC's) keep the socket alive, and a foreground service keeps network access in Doze.
 * It stops itself when the phone is unpaired, the PC refuses it, or "Keep connected in the background" is off and no
 * file is moving.
 */
class LinkService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val app get() = application as NotchLinkApp
    private var lastText: String? = null
    private var transferring = false
    /** Android said dataSync has used up its daily time: files keep moving under remoteMessaging alone. */
    private var dataSyncSpent = false
    private var lastTransferUpdate = 0L

    override fun onBind(intent: Intent?): IBinder? = null

    override fun onCreate() {
        super.onCreate()
        if (!goForeground()) return
        app.keeper.hold(HOLDER)
        scope.launch {
            app.link.state.collect { state ->
                if (transferring) return@collect
                val n = app.notifier.connectionNotification(state)
                val text = n.extras.getCharSequence(android.app.Notification.EXTRA_TITLE)?.toString()
                if (text != lastText) {
                    lastText = text
                    if (app.notifier.canPost()) runCatching { NotificationManagerCompat.from(this@LinkService).notify(Notifier.ID_CONNECTION, n) }
                }
            }
        }
        scope.launch {
            app.transfers.summary.collect { s -> showTransfers(s) }
        }
        scope.launch {
            combine(app.link.paired, app.link.state, app.settings.background, app.transfers.summary) { pc, state, on, moving ->
                pc == null || (state is LinkState.Disconnected && state.final) || (!on && moving == null)
            }.distinctUntilChanged().collect { stop ->
                if (stop && app.link.loaded.value) {
                    Log.i(TAG, "Stopping: not paired, refused, or background connection off with no file moving")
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

    /** Android 15+: the dataSync type's daily time is up. Carry on as remoteMessaging only (the files keep moving). */
    override fun onTimeout(startId: Int, fgsType: Int) {
        Log.w(TAG, "dataSync time used up for today; continuing as remoteMessaging")
        dataSyncSpent = true
        goForeground()
    }

    /** Files moving: the notification shows them (about once a second) and the service declares dataSync. */
    private fun showTransfers(s: TransferSummary?) {
        val was = transferring
        transferring = s != null
        if (s == null) {
            if (was) {
                lastText = null
                goForeground() // back to the connection notification and remoteMessaging alone
            }
            return
        }
        if (!was) {
            goForeground()
            return
        }
        val now = System.currentTimeMillis()
        if (now - lastTransferUpdate < 900) return
        lastTransferUpdate = now
        if (app.notifier.canPost()) runCatching {
            NotificationManagerCompat.from(this).notify(Notifier.ID_CONNECTION, app.notifier.transferNotification(s))
        }
    }

    private fun goForeground(): Boolean {
        val summary = app.transfers.summary.value
        val notification = summary?.let { app.notifier.transferNotification(it) } ?: app.notifier.connectionNotification(app.link.state.value)
        val messaging = if (Build.VERSION.SDK_INT >= 34) ServiceInfo.FOREGROUND_SERVICE_TYPE_REMOTE_MESSAGING else 0
        val withData = if (Build.VERSION.SDK_INT >= 29 && summary != null && !dataSyncSpent) messaging or ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC else messaging
        return try {
            ServiceCompat.startForeground(this, Notifier.ID_CONNECTION, notification, withData)
            true
        } catch (e: Exception) {
            if (withData != messaging) {
                // dataSync not allowed right now (e.g. started from the background, or out of time): keep remoteMessaging.
                Log.w(TAG, "No dataSync type now: ${e.message}")
                try {
                    ServiceCompat.startForeground(this, Notifier.ID_CONNECTION, notification, messaging)
                    return true
                } catch (_: Exception) {
                }
            }
            // E.g. ForegroundServiceStartNotAllowedException: Android didn't allow it right now. The app connects while open.
            Log.w(TAG, "Couldn't go foreground", e)
            stopSelf()
            false
        }
    }

    companion object {
        private const val TAG = "NotchLink.Service"
        private const val HOLDER = "service"

        /**
         * Starts the service if the phone is paired and the background connection is on, or files are moving. Safe to
         * call repeatedly.
         */
        fun startIfWanted(context: Context) {
            val app = context.applicationContext as NotchLinkApp
            if (app.link.paired.value == null) return
            if (!app.settings.background.value && app.transfers.summary.value == null) return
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
