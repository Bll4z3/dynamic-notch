package com.bll4z3.notchlink.notify

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import com.bll4z3.notchlink.NotchLinkApp
import kotlinx.coroutines.launch

/** The transfer notification's Cancel: stops every file moving, on both sides. */
class TransferReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        if (intent.action != ACTION_CANCEL_ALL) return
        val app = context.applicationContext as NotchLinkApp
        val pending = goAsync()
        app.appScope.launch {
            try {
                app.transfers.cancelAll()
            } finally {
                pending.finish()
            }
        }
    }

    companion object {
        private const val ACTION_CANCEL_ALL = "com.bll4z3.notchlink.CANCEL_TRANSFERS"

        fun cancelAllIntent(context: Context): PendingIntent = PendingIntent.getBroadcast(
            context, 7,
            Intent(context, TransferReceiver::class.java).setAction(ACTION_CANCEL_ALL),
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
        )
    }
}
