package com.bll4z3.notchlink.notify

import android.Manifest
import android.app.Notification
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.os.Build
import androidx.core.app.NotificationChannelCompat
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.app.Person
import androidx.core.app.RemoteInput
import androidx.core.content.ContextCompat
import com.bll4z3.notchlink.MainActivity
import com.bll4z3.notchlink.R
import com.bll4z3.notchlink.data.ChatDao
import com.bll4z3.notchlink.data.MessageEntity
import com.bll4z3.notchlink.data.RowKinds
import com.bll4z3.notchlink.link.LinkRepository
import com.bll4z3.notchlink.link.LinkState
import com.bll4z3.notchlink.link.MessageNotifier
import com.bll4z3.notchlink.data.TransferEntity
import com.bll4z3.notchlink.link.FileTransfers
import com.bll4z3.notchlink.link.TransferNotifier
import com.bll4z3.notchlink.link.TransferSummary

/**
 * Notch Link's notifications: one conversation notification for messages from the PC (MessagingStyle, with an inline
 * Reply and Mark as read, see [ReplyReceiver]) and the small, silent notification the foreground service must show.
 */
class Notifier(
    private val context: Context,
    private val link: LinkRepository,
    private val dao: ChatDao,
) : MessageNotifier, TransferNotifier {
    private val nm = NotificationManagerCompat.from(context)
    private val me = Person.Builder().setName("You").build()

    /** What the message notification shows now: unread messages from the PC, plus replies sent from it. */
    private data class Line(val text: String, val time: Long, val fromMe: Boolean)
    private val lines = mutableListOf<Line>()

    init {
        nm.createNotificationChannelsCompat(listOf(
            NotificationChannelCompat.Builder(CHANNEL_MESSAGES, NotificationManagerCompat.IMPORTANCE_HIGH)
                .setName("Messages from your PC")
                .setDescription("A notification for each message sent from the notch.")
                .build(),
            NotificationChannelCompat.Builder(CHANNEL_CONNECTION, NotificationManagerCompat.IMPORTANCE_MIN)
                .setName("Connection")
                .setDescription("The small notification shown while Notch Link stays connected in the background.")
                .setShowBadge(false)
                .build(),
            NotificationChannelCompat.Builder(CHANNEL_UPDATES, NotificationManagerCompat.IMPORTANCE_DEFAULT)
                .setName("App updates")
                .setDescription("When a new version of Notch Link is ready to download.")
                .build(),
            NotificationChannelCompat.Builder(CHANNEL_TRANSFERS, NotificationManagerCompat.IMPORTANCE_LOW)
                .setName("File transfers")
                .setDescription("Progress while files move to or from your PC, and files received from it.")
                .setShowBadge(false)
                .build(),
        ))
    }

    /** False when Android won't show notifications from this app (permission not granted, or turned off). */
    fun canPost(): Boolean {
        if (Build.VERSION.SDK_INT >= 33 &&
            ContextCompat.checkSelfPermission(context, Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) return false
        return nm.areNotificationsEnabled()
    }

    // ---- Messages ---------------------------------------------------------------------------------------------

    override suspend fun onMessage(m: MessageEntity) {
        // After the app was restarted the list is empty: start from everything still unread (which includes m).
        val seed = if (synchronized(lines) { lines.isEmpty() }) dao.unread() else null
        synchronized(lines) {
            if (seed != null && lines.isEmpty()) seed.forEach { lines += line(it) }
            if (lines.none { it.time == m.sentAt && it.text == describe(m) }) lines += line(m)
        }
        post(alert = true)
    }

    /** A reply sent from the notification: shown in it (so Android stops the spinner), without alerting again. */
    fun onReplied(text: String) {
        synchronized(lines) { lines += Line(text, System.currentTimeMillis(), fromMe = true) }
        post(alert = false)
    }

    override fun clear() {
        synchronized(lines) { lines.clear() }
        nm.cancel(ID_MESSAGES)
    }

    private fun post(alert: Boolean) {
        if (!canPost()) return
        val pcName = link.paired.value?.pcName ?: "Your PC"
        val pc = Person.Builder().setName(pcName).setKey("pc").build()
        val style = NotificationCompat.MessagingStyle(me).setConversationTitle(null)
        val snapshot = synchronized(lines) { lines.takeLast(MAX_LINES) }
        if (snapshot.isEmpty()) return
        snapshot.forEach { style.addMessage(it.text, it.time, if (it.fromMe) null else pc) }

        val reply = NotificationCompat.Action.Builder(R.drawable.ic_reply, "Reply", ReplyReceiver.replyIntent(context))
            .addRemoteInput(RemoteInput.Builder(ReplyReceiver.KEY_TEXT).setLabel("Message $pcName").build())
            .setSemanticAction(NotificationCompat.Action.SEMANTIC_ACTION_REPLY)
            .setShowsUserInterface(false)
            .setAllowGeneratedReplies(true)
            .build()
        val markRead = NotificationCompat.Action.Builder(R.drawable.ic_tick, "Mark as read", ReplyReceiver.markReadIntent(context))
            .setSemanticAction(NotificationCompat.Action.SEMANTIC_ACTION_MARK_AS_READ)
            .setShowsUserInterface(false)
            .build()

        val n = NotificationCompat.Builder(context, CHANNEL_MESSAGES)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setStyle(style)
            .setCategory(NotificationCompat.CATEGORY_MESSAGE)
            .setPriority(NotificationCompat.PRIORITY_HIGH)
            .setContentIntent(openApp())
            .setAutoCancel(true)
            .setOnlyAlertOnce(!alert)
            .setSilent(!alert)
            .addAction(reply)
            .addAction(markRead)
            .build()
        try {
            nm.notify(ID_MESSAGES, n)
        } catch (e: SecurityException) {
            // The permission was taken away between canPost() and here.
        }
    }

    private fun line(m: MessageEntity) = Line(describe(m), m.sentAt, m.fromMe)

    // ---- Foreground service -----------------------------------------------------------------------------------

    /** The service's notification: just the connection state, silent and at the bottom of the shade. */
    fun connectionNotification(state: LinkState): Notification {
        val pcName = link.paired.value?.pcName ?: "your PC"
        val text = when (state) {
            is LinkState.Connected -> "Connected to ${state.pcName}"
            is LinkState.Connecting, LinkState.Idle -> "Connecting to $pcName…"
            is LinkState.Disconnected -> if (state.final) state.reason else "Reconnecting to $pcName…"
            is LinkState.Pairing -> "Pairing…"
            is LinkState.PairFailed -> "Not connected"
        }
        return NotificationCompat.Builder(context, CHANNEL_CONNECTION)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(text)
            .setContentIntent(openApp())
            .setOngoing(true)
            .setSilent(true)
            .setShowWhen(false)
            .setPriority(NotificationCompat.PRIORITY_MIN)
            .setCategory(NotificationCompat.CATEGORY_SERVICE)
            .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_DEFERRED)
            .build()
    }

    // ---- File transfers ---------------------------------------------------------------------------------------

    /** The service's notification while files move: what, how far, and Cancel. */
    fun transferNotification(s: TransferSummary): Notification {
        val title = when {
            s.count > 1 -> "${s.count} files · ${if (s.sending && s.receiving) "sending and receiving" else if (s.sending) "sending" else "receiving"}"
            s.sending -> "Sending ${s.name}"
            else -> "Receiving ${s.name}"
        }
        val percent = if (s.size > 0) (s.bytes * 100 / s.size).toInt().coerceIn(0, 100) else 0
        val sizes = android.text.format.Formatter.formatShortFileSize(context, s.bytes) + " of " +
            android.text.format.Formatter.formatShortFileSize(context, s.size)
        val cancel = NotificationCompat.Action.Builder(R.drawable.ic_close, "Cancel", TransferReceiver.cancelAllIntent(context)).build()
        return NotificationCompat.Builder(context, CHANNEL_TRANSFERS)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle(title)
            .setContentText(sizes)
            .setProgress(100, percent, s.bytes == 0L)
            .setContentIntent(openApp())
            .setOngoing(true)
            .setSilent(true)
            .setOnlyAlertOnce(true)
            .setShowWhen(false)
            .setPriority(NotificationCompat.PRIORITY_LOW)
            .setCategory(NotificationCompat.CATEGORY_PROGRESS)
            .addAction(cancel)
            .build()
    }

    /** A file from the PC was saved: tap opens it. Quiet (the message itself already notified). */
    override fun fileReceived(t: TransferEntity) {
        if (!canPost()) return
        val open = (context.applicationContext as com.bll4z3.notchlink.NotchLinkApp).transfers.openIntent(t)
        val tap = open?.let {
            PendingIntent.getActivity(context, t.fileId.hashCode(), it, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        } ?: openApp()
        val n = NotificationCompat.Builder(context, CHANNEL_TRANSFERS)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("Received ${t.name}")
            .setContentText("Saved to Downloads/${FileTransfers.FOLDER}")
            .setContentIntent(tap)
            .setAutoCancel(true)
            .setSilent(true)
            .setCategory(NotificationCompat.CATEGORY_STATUS)
            .build()
        try {
            nm.notify(ID_RECEIVED, n)
        } catch (e: SecurityException) {
        }
    }

    /** A newer Notch Link is on GitHub: tap opens its APK download in the browser (Android then installs it over this one). */
    fun showUpdate(info: com.bll4z3.notchlink.update.UpdateInfo) {
        if (!canPost()) return
        val view = Intent(Intent.ACTION_VIEW, android.net.Uri.parse(info.downloadUrl)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        val tap = PendingIntent.getActivity(context, ID_UPDATE, view, PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT)
        val n = NotificationCompat.Builder(context, CHANNEL_UPDATES)
            .setSmallIcon(R.drawable.ic_stat_link)
            .setContentTitle("Notch Link ${info.version} is available")
            .setContentText("Tap to download the update. Your chats and pairing stay.")
            .setContentIntent(tap)
            .setAutoCancel(true)
            .setCategory(NotificationCompat.CATEGORY_RECOMMENDATION)
            .build()
        try {
            nm.notify(ID_UPDATE, n)
        } catch (e: SecurityException) {
        }
    }

    private fun openApp(): PendingIntent = PendingIntent.getActivity(
        context, 0,
        Intent(context, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )

    companion object {
        const val CHANNEL_MESSAGES = "messages"
        const val CHANNEL_CONNECTION = "connection"
        const val CHANNEL_TRANSFERS = "transfers"
        const val CHANNEL_UPDATES = "updates"
        const val ID_UPDATE = 4
        const val ID_MESSAGES = 1
        const val ID_CONNECTION = 2
        const val ID_RECEIVED = 3
        private const val MAX_LINES = 25

        /** How a message reads in a notification or a preview. */
        fun describe(m: MessageEntity): String = when (m.kind) {
            RowKinds.TEXT -> m.text.orEmpty()
            RowKinds.LINK -> listOfNotNull(m.text?.takeIf { it.isNotBlank() }, m.title?.takeIf { it.isNotBlank() } ?: m.url)
                .joinToString("\n")
            RowKinds.FILE -> "📎 ${m.fileName ?: "File"}"
            else -> "Unsupported message, update the app"
        }
    }
}
