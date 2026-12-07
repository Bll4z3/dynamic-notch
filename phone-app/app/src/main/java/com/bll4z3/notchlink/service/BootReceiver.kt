package com.bll4z3.notchlink.service

import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import com.bll4z3.notchlink.NotchLinkApp
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** Starts the background connection after the phone restarts or the app is updated (if paired and turned on). */
class BootReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != Intent.ACTION_BOOT_COMPLETED && intent.action != Intent.ACTION_MY_PACKAGE_REPLACED) return
        val app = context.applicationContext as NotchLinkApp
        val pending = goAsync()
        app.appScope.launch {
            try {
                withTimeoutOrNull(5_000) { app.link.loaded.first { it } } // the pairing is read asynchronously
                LinkService.startIfWanted(app)
            } finally {
                pending.finish()
            }
        }
    }
}
