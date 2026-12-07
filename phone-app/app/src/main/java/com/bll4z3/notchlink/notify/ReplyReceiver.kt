package com.bll4z3.notchlink.notify

import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.os.Build
import androidx.core.app.RemoteInput
import com.bll4z3.notchlink.NotchLinkApp
import kotlinx.coroutines.launch

/**
 * The message notification's actions: an inline reply (sent like any message, so it waits in the offline queue if the
 * PC is away) and Mark as read. Both mark what the notification showed as read and tell the PC.
 */
class ReplyReceiver : BroadcastReceiver() {
    override fun onReceive(context: Context, intent: Intent) {
        val app = context.applicationContext as NotchLinkApp
        val pending = goAsync()
        app.appScope.launch {
            try {
                when (intent.action) {
                    ACTION_REPLY -> {
                        val text = RemoteInput.getResultsFromIntent(intent)?.getCharSequence(KEY_TEXT)?.toString()
                        if (!text.isNullOrBlank()) {
                            val error = app.chat.sendText(text)
                            app.chat.markAllRead(clearNotification = false)
                            if (error == null) app.notifier.onReplied(text) else app.notifier.clear()
                        }
                    }
                    ACTION_MARK_READ -> app.chat.markAllRead()
                }
            } finally {
                pending.finish()
            }
        }
    }

    companion object {
        const val KEY_TEXT = "reply_text"
        private const val ACTION_REPLY = "com.bll4z3.notchlink.REPLY"
        private const val ACTION_MARK_READ = "com.bll4z3.notchlink.MARK_READ"

        fun replyIntent(context: Context): PendingIntent = PendingIntent.getBroadcast(
            context, 1,
            Intent(context, ReplyReceiver::class.java).setAction(ACTION_REPLY),
            // RemoteInput fills the text in, so this one has to be mutable.
            PendingIntent.FLAG_UPDATE_CURRENT or (if (Build.VERSION.SDK_INT >= 31) PendingIntent.FLAG_MUTABLE else 0),
        )

        fun markReadIntent(context: Context): PendingIntent = PendingIntent.getBroadcast(
            context, 2,
            Intent(context, ReplyReceiver::class.java).setAction(ACTION_MARK_READ),
            PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE,
        )
    }
}
