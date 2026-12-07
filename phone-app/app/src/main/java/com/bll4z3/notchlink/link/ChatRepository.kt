package com.bll4z3.notchlink.link

import android.util.Log
import androidx.paging.Pager
import androidx.paging.PagingConfig
import androidx.paging.PagingData
import com.bll4z3.notchlink.data.AppSettings
import com.bll4z3.notchlink.data.ChatDao
import com.bll4z3.notchlink.data.Delivery
import com.bll4z3.notchlink.data.MessageEntity
import com.bll4z3.notchlink.data.OutboxEntity
import com.bll4z3.notchlink.data.RowKinds
import com.bll4z3.notchlink.data.ThreadRow
import com.bll4z3.notchlink.protocol.AckPayload
import com.bll4z3.notchlink.protocol.AckStates
import com.bll4z3.notchlink.protocol.ChatMessagePayload
import com.bll4z3.notchlink.protocol.Envelope
import com.bll4z3.notchlink.protocol.ErrorCodes
import com.bll4z3.notchlink.protocol.ErrorPayload
import com.bll4z3.notchlink.protocol.FileProgressPayload
import com.bll4z3.notchlink.protocol.MessageKinds
import com.bll4z3.notchlink.protocol.MessageTypes
import com.bll4z3.notchlink.protocol.TypingPayload
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** Shows incoming messages while the chat isn't on screen (notify/Notifier.kt). */
interface MessageNotifier {
    suspend fun onMessage(m: MessageEntity)
    fun clear()
}

/**
 * The chat, stored in Room: messages both ways, delivered/read acks, typing, the persistent offline queue and
 * de-duplication (docs/protocol.md §5, §9). Sending never fails: a message is stored and queued at once, and goes out
 * now if connected, otherwise after the next hello_ok, in order, with its original id and ts. It leaves the queue when
 * the PC acks it `delivered`. Incoming messages are acked `delivered` once stored (again for repeats), and `read` when
 * the chat is on screen ([setChatVisible]).
 */
class ChatRepository(
    private val dao: ChatDao,
    private val link: LinkRepository,
    private val settings: AppSettings,
    private val notifier: MessageNotifier,
    private val scope: CoroutineScope,
    /** File transfers (Phase 7): offers and progress go there; it uses this chat's queue. */
    val transfers: FileTransfers,
) : LinkListener {
    private val _pcTyping = MutableStateFlow(false)
    private val _chatVisible = MutableStateFlow(false)
    /** The PC is typing (shown as a typing bubble). Clears after 6 s without a repeat (protocol.md §5 typing). */
    val pcTyping: StateFlow<Boolean> = _pcTyping.asStateFlow()
    /** The chat thread is on screen: messages are read as they arrive, and no notifications are posted. */
    val chatVisible: StateFlow<Boolean> = _chatVisible.asStateFlow()

    val messageCount: Flow<Int> = dao.count()

    /** Incoming traffic, handled one at a time in arrival order (acks must not overtake the messages they ack). */
    private val inbox = Channel<Envelope>(Channel.UNLIMITED)
    private val flushLock = Mutex()
    private var flushedConnection = -1
    /** Outbox rows already written on [flushedConnection]: not resent on the same connection. */
    private val sentOnConnection = HashSet<Long>()
    private var lastSortAt = 0L
    private var stored = 0
    private var typingTimeout: Job? = null
    @Volatile private var typingActive = false
    @Volatile private var typingSentAt = 0L

    init {
        scope.launch {
            for (e in inbox) {
                try {
                    handle(e)
                } catch (ex: Exception) {
                    Log.w(TAG, "Couldn't handle ${e.type} ${e.id}", ex)
                }
            }
        }
        scope.launch { prune() }
        transfers.host = object : TransferHost {
            override suspend fun flush() = this@ChatRepository.flush()
            override fun nextSortAt() = this@ChatRepository.nextSortAt()
            override fun sendNow(e: Envelope) = this@ChatRepository.sendNow(e)
            override val chatVisible get() = _chatVisible.value
        }
        transfers.start()
    }

    /** The thread, newest first, in pages for scroll-back. */
    fun pages(): Flow<PagingData<ThreadRow>> =
        Pager(PagingConfig(pageSize = 40, prefetchDistance = 20, enablePlaceholders = false)) { dao.pages() }.flow

    // ---- LinkListener -----------------------------------------------------------------------------------------

    override fun onAuthenticated(connection: Int) {
        scope.launch {
            flush()
            transfers.onConnected() // unfinished files carry on (protocol.md §8)
        }
    }

    override fun onEnvelope(e: Envelope) {
        inbox.trySend(e)
    }

    override fun onPaired(pc: PairedPc) {
        scope.launch {
            flushLock.withLock {
                // A different PC starts a fresh thread; re-pairing with the same PC keeps the history.
                if (settings.historyPcId != pc.pcId) {
                    transfers.stopAll()
                    dao.wipe()
                    settings.historyPcId = pc.pcId
                }
            }
        }
    }

    override fun onForgotten() {
        _pcTyping.value = false
        notifier.clear()
        transfers.stopAll()
        // The token is gone: nothing queued can be sent any more. The thread itself stays until a different PC is paired.
        scope.launch { flushLock.withLock { dao.clearOutbox() } }
    }

    // ---- Sending ----------------------------------------------------------------------------------------------

    /** Stores and queues a text message, then sends it if connected. Returns an error to show, or null. */
    suspend fun sendText(raw: String): String? {
        val text = raw.trimEnd() // a stray Enter or space at the end isn't part of the message
        if (text.isBlank()) return null
        if (text.toByteArray(Charsets.UTF_8).size > MAX_TEXT_BYTES) return "That message is too long (64 KB at most)."
        val e = Envelope.create(MessageTypes.MESSAGE, ChatMessagePayload(kind = MessageKinds.TEXT, text = text))
        dao.insertOutgoing(
            MessageEntity(id = e.id, fromMe = true, kind = RowKinds.TEXT, text = text, sentAt = e.ts, sortAt = nextSortAt()),
            OutboxEntity(envelopeId = e.id, type = MessageTypes.MESSAGE, json = e.toJson()),
        )
        typingActive = false // sending a message ends typing on the PC (protocol.md §5)
        flush()
        return null
    }

    /** Sends the queue on the live connection, in order, skipping what already went on this connection. */
    suspend fun flush() = flushLock.withLock {
        val connection = link.liveConnection() ?: return@withLock
        if (connection != flushedConnection) {
            flushedConnection = connection
            sentOnConnection.clear()
        }
        for (o in dao.outbox()) {
            if (o.seq in sentOnConnection) continue
            val e = Envelope.parse(o.json)
            if (e == null) {
                dao.dequeue(o.seq)
                continue
            }
            if (!link.sendOn(connection, e)) return@withLock // dropped: the rest waits for the next hello_ok
            if (o.type == MessageTypes.ACK) {
                dao.dequeue(o.seq) // acks aren't acked: done once written
            } else {
                sentOnConnection += o.seq
                dao.advance(listOf(o.envelopeId), Delivery.SENT)
            }
        }
    }

    /** The composer's text changed: typing on (repeated at most every 3 s) or off when cleared. Never queued. */
    fun composerChanged(text: String) {
        val now = System.currentTimeMillis()
        if (text.isBlank()) {
            if (typingActive) sendNow(typing(false))
            typingActive = false
        } else if (!typingActive || now - typingSentAt >= TYPING_REPEAT_MS) {
            if (sendNow(typing(true))) {
                typingActive = true
                typingSentAt = now
            }
        }
    }

    // ---- Reading ----------------------------------------------------------------------------------------------

    /** The chat came on screen (true) or left it. On screen: everything unread is marked read and the PC told. */
    fun setChatVisible(visible: Boolean) {
        _chatVisible.value = visible
        if (visible) scope.launch { markAllRead() }
        else if (typingActive) {
            sendNow(typing(false))
            typingActive = false
        }
    }

    /** Marks every unread message read, sends (or queues) the `read` ack, and clears the notification. */
    suspend fun markAllRead(clearNotification: Boolean = true) {
        if (clearNotification) notifier.clear()
        val ids = dao.unreadIds()
        if (ids.isEmpty()) return
        dao.markRead(ids)
        sendRead(ids)
    }

    /** Deletes a message here; a file still moving is cancelled first (a received file stays in Downloads). */
    suspend fun delete(id: String) {
        val m = dao.message(id)
        if (m?.kind == RowKinds.FILE && m.fileId != null) transfers.cancel(m.fileId, m.fromMe)
        dao.delete(id)
    }

    /** Deletes the whole thread on this phone (and anything still queued). Seen ids stay, so nothing comes back. */
    suspend fun clearHistory() {
        transfers.cancelAll()
        flushLock.withLock {
            dao.deleteAllMessages()
            dao.clearOutbox()
            dao.clearTransfers()
        }
        notifier.clear()
    }

    // ---- Receiving --------------------------------------------------------------------------------------------

    private suspend fun handle(e: Envelope) {
        when (e.type) {
            MessageTypes.MESSAGE -> receive(e)
            MessageTypes.ACK -> {
                val ack = e.payloadAs<AckPayload>()
                if (ack.ids.isEmpty()) return
                val state = when (ack.state) {
                    AckStates.READ -> Delivery.READ
                    AckStates.DELIVERED -> Delivery.DELIVERED
                    else -> return
                }
                ack.ids.chunked(500).forEach { ids ->
                    dao.advance(ids, state)
                    dao.delivered(ids) // read implies delivered: either way it leaves the queue
                }
            }
            MessageTypes.TYPING -> setPcTyping(e.payloadAs<TypingPayload>().active)
            MessageTypes.FILE_OFFER -> transfers.onOffer(e)
            MessageTypes.FILE_PROGRESS -> transfers.onProgress(e.payloadAs<FileProgressPayload>())
            MessageTypes.ERROR -> Log.w(TAG, "PC refused a file: ${e.payloadAs<ErrorPayload>().message}")
        }
    }

    private suspend fun receive(e: Envelope) {
        val m = try {
            e.payloadAs<ChatMessagePayload>()
        } catch (ex: Exception) {
            sendNow(Envelope.create(MessageTypes.ERROR, ErrorPayload(re = e.id, code = ErrorCodes.BAD_REQUEST, message = "Bad message payload")))
            return
        }
        setPcTyping(false) // a message from the PC ends its typing
        val now = System.currentTimeMillis()
        val row = MessageEntity(
            id = e.id,
            fromMe = false,
            kind = when (m.kind) {
                MessageKinds.TEXT, MessageKinds.LINK, MessageKinds.FILE -> m.kind
                else -> RowKinds.UNSUPPORTED // shown as "update the app", still acked (protocol.md §5)
            },
            text = m.text,
            url = m.url,
            title = m.title,
            fileId = m.fileId,
            fileName = m.name,
            fileSize = m.size,
            mime = m.mime,
            sentAt = e.ts,
            sortAt = nextSortAt(),
        )
        val isNew = dao.storeIncoming(row, now)
        // Acked even when it's a repeat, so the PC can stop resending (protocol.md §9).
        sendNow(Envelope.create(MessageTypes.ACK, AckPayload(state = AckStates.DELIVERED, ids = listOf(e.id))))
        if (!isNew) {
            if (dao.message(e.id)?.readByMe == true) sendRead(listOf(e.id))
            return
        }
        if (_chatVisible.value) {
            dao.markRead(listOf(e.id))
            sendRead(listOf(e.id))
        } else if (settings.notifications.value) {
            notifier.onMessage(row)
        }
        if (++stored % 200 == 0) prune()
    }

    private fun setPcTyping(active: Boolean) {
        typingTimeout?.cancel()
        _pcTyping.value = active
        if (active) typingTimeout = scope.launch {
            delay(TYPING_TIMEOUT_MS)
            _pcTyping.value = false
        }
    }

    // ---- Helpers ----------------------------------------------------------------------------------------------

    /** `read` acks: sent now, or queued if offline (protocol.md §9: acks that couldn't be sent wait in the queue). */
    private suspend fun sendRead(ids: List<String>) {
        for (batch in ids.chunked(500)) {
            val e = Envelope.create(MessageTypes.ACK, AckPayload(state = AckStates.READ, ids = batch))
            if (!sendNow(e)) dao.enqueue(OutboxEntity(envelopeId = e.id, type = MessageTypes.ACK, json = e.toJson()))
        }
    }

    fun sendNow(e: Envelope): Boolean {
        val connection = link.liveConnection() ?: return false
        return link.sendOn(connection, e)
    }

    private fun typing(active: Boolean) = Envelope.create(MessageTypes.TYPING, TypingPayload(active))

    /** This phone's clock, but never at or before the previous row, so the order is stable within a session. */
    @Synchronized
    fun nextSortAt(): Long {
        lastSortAt = maxOf(System.currentTimeMillis(), lastSortAt + 1)
        return lastSortAt
    }

    private suspend fun prune() {
        runCatching { dao.prune(System.currentTimeMillis() - SEEN_KEEP_MS) }
    }

    private companion object {
        const val TAG = "NotchLink.Chat"
        const val MAX_TEXT_BYTES = 64 * 1024
        const val TYPING_REPEAT_MS = 3_000L
        const val TYPING_TIMEOUT_MS = 6_000L
        const val SEEN_KEEP_MS = 7L * 24 * 60 * 60 * 1000
    }
}
