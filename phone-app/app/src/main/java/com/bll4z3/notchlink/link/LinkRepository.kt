package com.bll4z3.notchlink.link

import android.util.Log
import com.bll4z3.notchlink.BuildConfig
import com.bll4z3.notchlink.protocol.AckPayload
import com.bll4z3.notchlink.protocol.AckStates
import com.bll4z3.notchlink.protocol.ChatMessagePayload
import com.bll4z3.notchlink.protocol.CloseCodes
import com.bll4z3.notchlink.protocol.EmptyPayload
import com.bll4z3.notchlink.protocol.Envelope
import com.bll4z3.notchlink.protocol.ErrorCodes
import com.bll4z3.notchlink.protocol.ErrorPayload
import com.bll4z3.notchlink.protocol.HelloOkPayload
import com.bll4z3.notchlink.protocol.HelloPayload
import com.bll4z3.notchlink.protocol.MessageKinds
import com.bll4z3.notchlink.protocol.MessageTypes
import com.bll4z3.notchlink.protocol.PongPayload
import com.bll4z3.notchlink.protocol.ProtocolInfo
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.SocketTimeoutException
import java.util.concurrent.TimeUnit

sealed interface LinkState {
    data object Idle : LinkState
    data class Connecting(val address: String) : LinkState
    data class Connected(val pcName: String, val pcId: String, val address: String, val protocolVersion: Int) : LinkState
    /** [final]: the PC said not to retry (unpaired, wrong version, refused, replaced). */
    data class Disconnected(val reason: String, val final: Boolean = false) : LinkState
}

enum class Delivery { Sending, Sent, Delivered, Read, Failed }

/** One line in the thread: a message either way, or a system note ([system]). */
data class ChatItem(
    val id: String,
    val fromMe: Boolean,
    val text: String,
    val time: Long,
    val delivery: Delivery = Delivery.Sent,
    val system: Boolean = false,
)

/**
 * The phone's side of one Notch Link connection: an OkHttp WebSocket to `ws://<pc>:52525/ws` (debug builds only until
 * Phase 4), the hello handshake, the heartbeat (ping after 25 s quiet, give up after 60 s silent), acks and errors,
 * as in docs/protocol.md. It holds no UI and no Activity, so it can move into a foreground service in Phase 6.
 * Reconnecting with backoff and the offline queue come in Phase 6 too: for now a drop just reports why.
 */
class LinkRepository(
    private val identity: DeviceIdentity,
    private val scope: CoroutineScope,
) {
    private val client = OkHttpClient.Builder()
        .connectTimeout(6, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.MILLISECONDS) // the protocol's own heartbeat watches the connection
        .pingInterval(0, TimeUnit.MILLISECONDS)
        .build()

    private val _state = MutableStateFlow<LinkState>(LinkState.Idle)
    private val _items = MutableStateFlow<List<ChatItem>>(emptyList())
    val state: StateFlow<LinkState> = _state.asStateFlow()
    val items: StateFlow<List<ChatItem>> = _items.asStateFlow()

    private val lock = Any()
    private var socket: WebSocket? = null
    private var generation = 0
    private var heartbeat: Job? = null
    @Volatile private var lastReceived = 0L
    @Volatile private var lastSent = 0L
    private var address = ""
    private val seenIds = LinkedHashSet<String>() // de-duplication of incoming messages (protocol.md §9)

    /** Connects to the PC at [host]:[port], replacing any current connection. */
    fun connect(host: String, port: Int = ProtocolInfo.PORT) {
        if (!BuildConfig.DEBUG) {
            // Plain ws:// is for debug builds only (protocol.md §2); release builds wait for pairing + TLS (Phase 4).
            _state.value = LinkState.Disconnected("Release builds need pairing and encryption (coming in Phase 4).", final = true)
            return
        }
        val hostPart = if (host.contains(':')) "[$host]" else host // IPv6 literal
        val url = "ws://$hostPart:$port/ws"
        val gen: Int
        synchronized(lock) {
            socket?.cancel()
            generation++
            gen = generation
            address = "$host:$port"
            seenIds.clear()
        }
        _state.value = LinkState.Connecting(address)
        Log.i(TAG, "Connecting to $url")
        val ws = client.newWebSocket(Request.Builder().url(url).build(), Listener(gen))
        synchronized(lock) { if (gen == generation) socket = ws else ws.cancel() }
    }

    fun disconnect() {
        synchronized(lock) {
            generation++
            socket?.close(CloseCodes.NORMAL, "bye")
            socket = null
        }
        heartbeat?.cancel()
        _state.value = LinkState.Idle
    }

    /** Sends a text message. False if not connected (the offline queue arrives in Phase 6). */
    fun sendText(text: String): Boolean {
        if (_state.value !is LinkState.Connected || text.isBlank()) return false
        val e = Envelope.create(MessageTypes.MESSAGE, ChatMessagePayload(kind = MessageKinds.TEXT, text = text))
        _items.update { it + ChatItem(e.id, fromMe = true, text = text, time = e.ts, delivery = Delivery.Sending) }
        val ok = send(e)
        setDelivery(listOf(e.id), if (ok) Delivery.Sent else Delivery.Failed)
        return ok
    }

    private fun send(e: Envelope): Boolean {
        val ws = synchronized(lock) { socket } ?: return false
        val ok = ws.send(e.toJson())
        if (ok) lastSent = System.currentTimeMillis()
        if (e.type != MessageTypes.PING && e.type != MessageTypes.PONG) Log.d(TAG, "→ ${e.type} ${e.id}")
        return ok
    }

    private inner class Listener(private val gen: Int) : WebSocketListener() {
        private fun current() = synchronized(lock) { gen == generation }

        override fun onOpen(webSocket: WebSocket, response: Response) {
            if (!current()) return
            lastReceived = System.currentTimeMillis()
            send(Envelope.create(MessageTypes.HELLO, HelloPayload(
                deviceId = identity.deviceId,
                deviceName = identity.deviceName,
                model = identity.model,
                app = BuildConfig.VERSION_NAME,
            )))
            startHeartbeat(gen)
        }

        override fun onMessage(webSocket: WebSocket, text: String) {
            if (!current()) return
            lastReceived = System.currentTimeMillis()
            handle(text)
        }

        override fun onClosing(webSocket: WebSocket, code: Int, reason: String) {
            webSocket.close(code, null) // answer the PC's close frame
        }

        override fun onClosed(webSocket: WebSocket, code: Int, reason: String) {
            if (!current()) return
            Log.i(TAG, "Closed $code $reason")
            ended(LinkState.Disconnected(describeClose(code, reason), final = CloseCodes.isFinal(code)))
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
            if (!current()) return
            Log.w(TAG, "Connection failed", t)
            ended(LinkState.Disconnected(describeFailure(t, response)))
        }
    }

    private fun ended(state: LinkState.Disconnected) {
        synchronized(lock) { socket = null }
        heartbeat?.cancel()
        // Keep a more specific reason (an error message from the PC) over the generic close text.
        _state.update { old -> if (old is LinkState.Disconnected) old else state }
    }

    private fun handle(text: String) {
        val e = Envelope.parse(text)
        if (e == null) {
            Log.w(TAG, "Ignoring a malformed frame (${text.length} chars)")
            return
        }
        if (e.type != MessageTypes.PING && e.type != MessageTypes.PONG) Log.d(TAG, "← ${e.type} ${e.id}")
        try {
            when (e.type) {
                MessageTypes.HELLO_OK -> {
                    val ok = e.payloadAs<HelloOkPayload>()
                    _state.value = LinkState.Connected(ok.pcName.ifBlank { "PC" }, ok.pcId, address, ok.v)
                }
                MessageTypes.PING -> send(Envelope.create(MessageTypes.PONG, PongPayload(re = e.id)))
                MessageTypes.PONG -> Unit
                MessageTypes.MESSAGE -> receiveMessage(e)
                MessageTypes.ACK -> {
                    val ack = e.payloadAs<AckPayload>()
                    setDelivery(ack.ids, if (ack.state == AckStates.READ) Delivery.Read else Delivery.Delivered)
                }
                MessageTypes.ERROR -> receiveError(e.payloadAs())
                MessageTypes.UNPAIR -> note("The PC unpaired this phone.")
                MessageTypes.STATUS, MessageTypes.FILE_OFFER, MessageTypes.FILE_PROGRESS -> Unit // later phases
                else -> send(Envelope.create(MessageTypes.ERROR, ErrorPayload(re = e.id, code = ErrorCodes.UNKNOWN_TYPE, message = "Unknown type \"${e.type}\"")))
            }
        } catch (ex: Exception) {
            Log.w(TAG, "Bad ${e.type} payload", ex)
            send(Envelope.create(MessageTypes.ERROR, ErrorPayload(re = e.id, code = ErrorCodes.BAD_REQUEST, message = "Bad ${e.type} payload")))
        }
    }

    private fun receiveMessage(e: Envelope) {
        val m = e.payloadAs<ChatMessagePayload>()
        val isNew = synchronized(lock) {
            seenIds.add(e.id).also { if (seenIds.size > 5000) seenIds.remove(seenIds.first()) }
        }
        if (isNew) {
            val shown = when (m.kind) {
                MessageKinds.TEXT -> m.text.orEmpty()
                MessageKinds.LINK -> listOfNotNull(m.text, m.url).joinToString("\n")
                MessageKinds.FILE -> "📎 ${m.name ?: "file"} (files arrive in a later version)"
                else -> "Unsupported message, update the app"
            }
            _items.update { it + ChatItem(e.id, fromMe = false, text = shown, time = e.ts) }
        }
        // Acked even when it's a repeat, so the PC can stop resending (protocol.md §9).
        send(Envelope.create(MessageTypes.ACK, AckPayload(state = AckStates.DELIVERED, ids = listOf(e.id))))
    }

    private fun receiveError(err: ErrorPayload) {
        val text = when (err.code) {
            ErrorCodes.UNSUPPORTED_VERSION -> {
                val newer = (err.supported?.max ?: 0) > ProtocolInfo.VERSION
                if (newer) "Update Notch Link on your phone: this PC needs a newer version."
                else "Update Dynamic Notch on your PC: it's older than this app."
            }
            ErrorCodes.UNAUTHORIZED -> "The PC refused the connection: ${err.message ?: "not allowed"}"
            ErrorCodes.HANDSHAKE_TIMEOUT -> "The PC gave up waiting for this phone."
            else -> "PC error (${err.code}): ${err.message ?: ""}".trimEnd(' ', ':')
        }
        note(text)
        if (err.fatal) _state.value = LinkState.Disconnected(text, final = err.code == ErrorCodes.UNSUPPORTED_VERSION || err.code == ErrorCodes.UNAUTHORIZED)
    }

    private fun startHeartbeat(gen: Int) {
        heartbeat?.cancel()
        heartbeat = scope.launch {
            while (isActive) {
                delay(1_000)
                if (synchronized(lock) { gen != generation }) return@launch
                val now = System.currentTimeMillis()
                if (now - lastReceived > ProtocolInfo.DEAD_AFTER_MS) {
                    Log.w(TAG, "Nothing from the PC for 60 s, giving up")
                    synchronized(lock) { if (gen == generation) { socket?.cancel(); socket = null; generation++ } }
                    _state.value = LinkState.Disconnected("Lost the PC: no answer for 60 seconds.")
                    return@launch
                }
                if (now - lastSent >= ProtocolInfo.HEARTBEAT_MS) send(Envelope.create(MessageTypes.PING, EmptyPayload()))
            }
        }
    }

    private fun setDelivery(ids: List<String>, delivery: Delivery) {
        val set = ids.toSet()
        _items.update { list ->
            // Only ever moves forward: Sending → Sent → Delivered → Read (Failed only replaces Sending).
            list.map { item ->
                if (item.fromMe && item.id in set && item.delivery.ordinal < delivery.ordinal) item.copy(delivery = delivery) else item
            }
        }
    }

    private fun note(text: String) {
        _items.update { it + ChatItem(id = "note-${System.nanoTime()}", fromMe = false, text = text, time = System.currentTimeMillis(), system = true) }
    }

    private fun describeClose(code: Int, reason: String): String = when (code) {
        CloseCodes.NORMAL -> "Disconnected."
        CloseCodes.GOING_AWAY -> "Notch Link was turned off on the PC."
        CloseCodes.UNPAIRED -> "Unpaired from the PC."
        CloseCodes.UNSUPPORTED_VERSION -> "This PC needs a different app version."
        CloseCodes.UNAUTHORIZED -> "The PC refused the connection."
        CloseCodes.TIMEOUT -> "The connection timed out."
        CloseCodes.REPLACED -> "This phone connected again from somewhere else."
        else -> "Disconnected ($code${if (reason.isNotBlank()) " $reason" else ""})."
    }

    private fun describeFailure(t: Throwable, response: Response?): String = when {
        response != null -> "The PC answered but isn't a Notch Link server (HTTP ${response.code})."
        t is SocketTimeoutException -> "The PC didn't answer. Same Wi-Fi? Is its network set to Private and Notch Link allowed through the firewall?"
        t is ConnectException -> "Connection refused. Is Notch Link turned on in the notch's Settings?"
        t is NoRouteToHostException -> "Can't reach that address from this network."
        t is java.io.EOFException || t.message?.contains("reset", ignoreCase = true) == true ->
            "Lost the connection to the PC (the notch closed, or the network dropped)."
        t.message?.contains("CLEARTEXT", ignoreCase = true) == true -> "Plain connections are blocked in this build."
        t.message?.contains("EPERM") == true -> "Android blocked local network access. Allow Nearby devices for Notch Link."
        else -> "Connection failed: ${t.message ?: t.javaClass.simpleName}"
    }

    private companion object {
        const val TAG = "NotchLink.Link"
    }
}
