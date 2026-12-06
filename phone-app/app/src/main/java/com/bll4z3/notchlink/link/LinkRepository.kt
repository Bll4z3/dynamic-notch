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
import com.bll4z3.notchlink.protocol.PairFailReasons
import com.bll4z3.notchlink.protocol.PairRequestPayload
import com.bll4z3.notchlink.protocol.PairResultPayload
import com.bll4z3.notchlink.protocol.PongPayload
import com.bll4z3.notchlink.protocol.ProtocolInfo
import com.bll4z3.notchlink.protocol.UnpairPayload
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.WebSocket
import okhttp3.WebSocketListener
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.SocketTimeoutException
import java.util.concurrent.TimeUnit
import kotlin.random.Random

sealed interface LinkState {
    data object Idle : LinkState
    data class Connecting(val address: String) : LinkState
    /** Pairing with [pcName]: connecting, then ([waitingForUser]) the notch is asking "Allow this phone?". */
    data class Pairing(val pcName: String, val waitingForUser: Boolean = false) : LinkState
    /** Pairing didn't work; [reason] says why. */
    data class PairFailed(val reason: String) : LinkState
    data class Connected(val pcName: String, val pcId: String, val address: String, val protocolVersion: Int) : LinkState
    /**
     * [final]: the PC said not to retry (unpaired, wrong version, refused, replaced). [revoked]: the PC no longer
     * accepts this phone's pairing (unpaired there while this phone was away, or its certificate changed): pair again.
     */
    data class Disconnected(val reason: String, val final: Boolean = false, val revoked: Boolean = false) : LinkState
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
 * The phone's side of Notch Link: pairing (QR link → pair_request → token), then the paired connection: an OkHttp
 * WebSocket to `wss://<pc>:<port>/ws` that trusts only the PC's pinned certificate ([PinnedTls]), hello with the
 * device token, the heartbeat, acks and errors (docs/protocol.md). While [startAutoConnect] is on it keeps reconnecting
 * to the paired PC with the protocol's backoff, trying the address mDNS reports for its pcId, then the last address
 * that worked, then the QR code's addresses. It holds no UI and no Activity, so it can move into a foreground service
 * in Phase 6 (which also adds the offline queue and network-change reconnects).
 */
class LinkRepository(
    private val identity: DeviceIdentity,
    private val store: SecureStore,
    private val discovery: PcDiscovery,
    private val scope: CoroutineScope,
) {
    private val baseClient = OkHttpClient.Builder()
        .connectTimeout(6, TimeUnit.SECONDS)
        .readTimeout(0, TimeUnit.MILLISECONDS) // the protocol's own heartbeat watches the connection
        .pingInterval(0, TimeUnit.MILLISECONDS)
        .build()
    private val clients = mutableMapOf<String, OkHttpClient>()

    private val _state = MutableStateFlow<LinkState>(LinkState.Idle)
    private val _items = MutableStateFlow<List<ChatItem>>(emptyList())
    private val _paired = MutableStateFlow<PairedPc?>(null)
    private val _loaded = MutableStateFlow(false)
    private val _notice = MutableStateFlow<String?>(null)
    val state: StateFlow<LinkState> = _state.asStateFlow()
    val items: StateFlow<List<ChatItem>> = _items.asStateFlow()
    /** The paired PC, or null when this phone isn't paired. */
    val paired: StateFlow<PairedPc?> = _paired.asStateFlow()
    /** False until the pairing record has been read at start-up. */
    val loaded: StateFlow<Boolean> = _loaded.asStateFlow()
    /** A one-off note for the Pair screen, e.g. "The PC unpaired this phone." */
    val notice: StateFlow<String?> = _notice.asStateFlow()

    private val lock = Any()
    private val storeLock = Mutex()
    private var socket: WebSocket? = null
    private var generation = 0
    private var heartbeat: Job? = null
    private var autoJob: Job? = null
    @Volatile private var lastReceived = 0L
    @Volatile private var lastSent = 0L
    @Volatile private var authenticated = false
    private var address = ""
    private var host = ""
    private val seenIds = LinkedHashSet<String>() // de-duplication of incoming messages (protocol.md §9)

    /** What the current connection is for. */
    private sealed interface Mode {
        data class Pair(val link: PairingLink) : Mode
        data class Hello(val pc: PairedPc) : Mode
    }
    private var mode: Mode? = null

    init {
        scope.launch {
            _paired.value = storeLock.withLock { store.load() }
            _loaded.value = true
        }
    }

    // ---- Pairing ----------------------------------------------------------------------------------------------

    /**
     * Pairs with the PC in [link] (from the QR code). Tries [extraHost] first if given (debug: the emulator reaches the PC
     * at 10.0.2.2), then the link's addresses in order, using the first whose certificate matches the link's fingerprint.
     */
    fun pair(link: PairingLink, extraHost: String? = null) {
        if (link.expired) {
            _state.value = LinkState.PairFailed("This pairing code has expired. Make a new one on the PC.")
            return
        }
        stopAutoConnect()
        dropSocket()
        _notice.value = null
        _state.value = LinkState.Pairing(link.pcName)
        val hosts = (listOfNotNull(extraHost?.trim()?.takeIf { it.isNotEmpty() }) + link.ips).distinct()
        scope.launch {
            val failure = openFirst(hosts, link.port, link.fingerprint, Mode.Pair(link))
            if (failure != null) _state.value = LinkState.PairFailed(failure.message)
        }
    }

    /** Forgets the pairing on this phone (and tells the PC, if connected). */
    fun unpair() {
        val pc = _paired.value ?: return
        stopAutoConnect()
        if (_state.value is LinkState.Connected) {
            send(Envelope.create(MessageTypes.UNPAIR, UnpairPayload(deviceId = identity.deviceId, reason = "user")))
        }
        synchronized(lock) {
            generation++
            socket?.close(CloseCodes.NORMAL, "unpaired") // goes out after the unpair message
            socket = null
        }
        heartbeat?.cancel()
        forget("Unpaired from ${pc.pcName}.")
    }

    /** Deletes the stored pairing without telling the PC (it has already dropped this phone). */
    fun forget(notice: String? = null) {
        stopAutoConnect()
        dropSocket()
        _paired.value = null
        _notice.value = notice
        _state.value = LinkState.Idle
        _items.value = emptyList()
        scope.launch { storeLock.withLock { store.clear() } }
    }

    // ---- Paired connection ------------------------------------------------------------------------------------

    /** Keep connected to the paired PC, retrying with backoff (while the app is open; the service takes over in Phase 6). */
    fun startAutoConnect() {
        if (autoJob?.isActive == true) return
        autoJob = scope.launch {
            _loaded.first { it }
            var failures = 0
            while (isActive) {
                val pc = _paired.value ?: return@launch
                when (val s = _state.value) {
                    is LinkState.Connected, is LinkState.Connecting, is LinkState.Pairing -> {
                        // Wait for this connection to end, then go round again.
                        val end = _state.first { it is LinkState.Disconnected || it is LinkState.Idle || it is LinkState.PairFailed }
                        if (end is LinkState.Disconnected && end.final) return@launch
                        if (s is LinkState.Connected) failures = 1 // a dropped connection: first retry after ~1 s
                        continue
                    }
                    is LinkState.Disconnected -> if (s.final) return@launch
                    else -> Unit
                }
                if (failures > 0) delay(backoffMs(failures))
                val failure = openFirst(hostsFor(pc), pc.port, pc.fingerprint, Mode.Hello(pc))
                if (failure != null) {
                    failures++
                    _state.value = LinkState.Disconnected(failure.message, final = failure.revoked, revoked = failure.revoked)
                    if (failure.revoked) return@launch
                } else {
                    // Opened: wait for hello_ok or an error.
                    val result = _state.first { it is LinkState.Connected || it is LinkState.Disconnected }
                    if (result is LinkState.Connected) failures = 0 else failures++
                }
            }
        }
    }

    fun stopAutoConnect() {
        autoJob?.cancel()
        autoJob = null
    }

    /** Connects to the paired PC at an address typed by hand (still pinned and with the token). */
    fun connectManual(host: String, port: Int?) {
        val pc = _paired.value ?: return
        stopAutoConnect()
        dropSocket()
        scope.launch {
            val failure = openFirst(listOf(host), port ?: pc.port, pc.fingerprint, Mode.Hello(pc))
            // A typed address with the wrong certificate is just the wrong address, not a changed PC.
            if (failure != null) _state.value = LinkState.Disconnected(
                if (failure.revoked) "The PC at $host isn't your paired PC." else failure.message,
            )
        }
    }

    /** Reconnect after a final stop (e.g. "replaced"), on the user's request. */
    fun retry() {
        if (_paired.value == null) return
        _state.value = LinkState.Idle
        stopAutoConnect()
        startAutoConnect()
    }

    fun disconnect() {
        stopAutoConnect()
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

    /** mDNS address for this pcId (fresh), then the last address that worked, then the QR code's. */
    private fun hostsFor(pc: PairedPc): List<String> {
        val found = discovery.pcs.value.filter { it.pcId == pc.pcId }.map { it.host }
        return (found + listOfNotNull(pc.lastIp) + pc.ips).distinct()
    }

    /** 1, 2, 4 … 32 s, then 60 s, each ±20% (protocol.md §9). */
    private fun backoffMs(failures: Int): Long {
        val base = if (failures >= 7) 60_000L else 1000L shl (failures - 1)
        return (base * Random.nextDouble(0.8, 1.2)).toLong()
    }

    // ---- Opening a connection ---------------------------------------------------------------------------------

    private class OpenFailure(val message: String, val revoked: Boolean = false)

    /** Marker for "the socket opened" in [openFirst]. */
    private object Opened : Throwable()

    /**
     * Opens a pinned WebSocket to the first host in [hosts] that answers with the right certificate, and sends the
     * first frame for [mode] (pair_request or hello). Null on success; otherwise why every host failed.
     */
    private suspend fun openFirst(hosts: List<String>, port: Int, fingerprint: String, mode: Mode): OpenFailure? {
        val client = synchronized(clients) { clients.getOrPut(fingerprint) { PinnedTls.client(baseClient, fingerprint) } }
        var last: OpenFailure? = null
        var mismatch = false
        for (h in hosts) {
            val opened = CompletableDeferred<Throwable?>()
            val hostPart = if (h.contains(':')) "[$h]" else h // IPv6 literal
            val gen: Int
            synchronized(lock) {
                socket?.cancel()
                generation++
                gen = generation
                address = "$h:$port"
                host = h
                this.mode = mode
                authenticated = false
                seenIds.clear()
            }
            if (mode is Mode.Hello) _state.value = LinkState.Connecting("$h:$port")
            Log.i(TAG, "Connecting to wss://$hostPart:$port/ws (${if (mode is Mode.Pair) "pairing" else "paired"})")
            val ws = client.newWebSocket(Request.Builder().url("wss://$hostPart:$port/ws").build(), Listener(gen, opened))
            synchronized(lock) { if (gen == generation) socket = ws else ws.cancel() }
            // null from withTimeoutOrNull = timed out; Opened = connected; anything else = why it failed.
            val error = when (val r = withTimeoutOrNull(10_000) { opened.await() ?: Opened }) {
                null -> { ws.cancel(); SocketTimeoutException("timeout") }
                Opened -> return null
                else -> r
            }
            if (synchronized(lock) { gen != generation }) return null // superseded (the user did something else)
            if (error.causes().any { it is PinMismatchException }) mismatch = true
            last = OpenFailure(describeFailure(error, null))
        }
        return when {
            mismatch && mode is Mode.Hello -> OpenFailure(
                "Your PC's security certificate has changed (or this isn't your PC). Pair again to keep using it.", revoked = true,
            )
            mismatch -> OpenFailure("The PC at that address isn't the one in the QR code. Make a new code and try again.")
            else -> last ?: OpenFailure("No address to try.")
        }
    }

    private fun dropSocket() {
        synchronized(lock) {
            generation++
            socket?.cancel()
            socket = null
        }
        heartbeat?.cancel()
    }

    private fun send(e: Envelope): Boolean {
        val ws = synchronized(lock) { socket } ?: return false
        val ok = ws.send(e.toJson())
        if (ok) lastSent = System.currentTimeMillis()
        if (e.type != MessageTypes.PING && e.type != MessageTypes.PONG) Log.d(TAG, "→ ${e.type} ${e.id}")
        return ok
    }

    private inner class Listener(private val gen: Int, private val opened: CompletableDeferred<Throwable?>) : WebSocketListener() {
        private fun current() = synchronized(lock) { gen == generation }

        override fun onOpen(webSocket: WebSocket, response: Response) {
            if (!current()) return
            lastReceived = System.currentTimeMillis()
            when (val m = mode) {
                is Mode.Pair -> {
                    send(Envelope.create(MessageTypes.PAIR_REQUEST, PairRequestPayload(
                        code = m.link.code,
                        deviceId = identity.deviceId,
                        deviceName = identity.deviceName,
                        model = identity.model,
                        app = BuildConfig.VERSION_NAME,
                    )))
                    _state.value = LinkState.Pairing(m.link.pcName, waitingForUser = true)
                }
                is Mode.Hello -> sendHello(m.pc.token)
                null -> Unit
            }
            startHeartbeat(gen)
            opened.complete(null)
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
            closed(code, reason)
        }

        override fun onFailure(webSocket: WebSocket, t: Throwable, response: Response?) {
            if (!current()) return
            if (!opened.isCompleted) {
                Log.w(TAG, "Couldn't connect: ${t.javaClass.simpleName}: ${t.message}")
                opened.complete(t)
                return
            }
            Log.w(TAG, "Connection failed", t)
            ended(LinkState.Disconnected(describeFailure(t, response)))
        }
    }

    private fun sendHello(token: String) {
        send(Envelope.create(MessageTypes.HELLO, HelloPayload(
            deviceId = identity.deviceId,
            deviceName = identity.deviceName,
            model = identity.model,
            app = BuildConfig.VERSION_NAME,
            token = token,
        )))
    }

    private fun closed(code: Int, reason: String) {
        val s = _state.value
        when {
            code == CloseCodes.UNPAIRED -> {
                ended(LinkState.Disconnected("The PC unpaired this phone.", final = true))
                if (_paired.value != null) forget("${_paired.value?.pcName ?: "The PC"} unpaired this phone.")
            }
            s is LinkState.Pairing -> ended(LinkState.Disconnected("The PC closed the connection before pairing finished."))
            code == CloseCodes.UNAUTHORIZED && mode is Mode.Hello -> ended(revokedState())
            else -> ended(LinkState.Disconnected(describeClose(code, reason), final = CloseCodes.isFinal(code)))
        }
    }

    private fun revokedState() = LinkState.Disconnected(
        "${_paired.value?.pcName ?: "This PC"} no longer recognises this phone. It was probably unpaired on the PC.",
        final = true, revoked = true,
    )

    private fun ended(state: LinkState) {
        synchronized(lock) { socket = null }
        heartbeat?.cancel()
        authenticated = false
        // Keep a more specific reason (a pairing failure or an error from the PC) over the generic close text.
        _state.update { old -> if (old is LinkState.Disconnected || old is LinkState.PairFailed || old is LinkState.Idle) old else state }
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
                MessageTypes.PAIR_RESULT -> receivePairResult(e.payloadAs())
                MessageTypes.HELLO_OK -> {
                    val ok = e.payloadAs<HelloOkPayload>()
                    authenticated = true
                    _state.value = LinkState.Connected(ok.pcName.ifBlank { "PC" }, ok.pcId, address, ok.v)
                    rememberWorkingHost(ok.pcName)
                }
                MessageTypes.PING -> send(Envelope.create(MessageTypes.PONG, PongPayload(re = e.id)))
                MessageTypes.PONG -> Unit
                MessageTypes.MESSAGE -> receiveMessage(e)
                MessageTypes.ACK -> {
                    val ack = e.payloadAs<AckPayload>()
                    setDelivery(ack.ids, if (ack.state == AckStates.READ) Delivery.Read else Delivery.Delivered)
                }
                MessageTypes.ERROR -> receiveError(e.payloadAs())
                MessageTypes.UNPAIR -> Unit // the PC closes with 4000 right after (handled in closed())
                MessageTypes.STATUS, MessageTypes.FILE_OFFER, MessageTypes.FILE_PROGRESS, MessageTypes.TYPING -> Unit // later phases
                else -> send(Envelope.create(MessageTypes.ERROR, ErrorPayload(re = e.id, code = ErrorCodes.UNKNOWN_TYPE, message = "Unknown type \"${e.type}\"")))
            }
        } catch (ex: Exception) {
            Log.w(TAG, "Bad ${e.type} payload", ex)
            send(Envelope.create(MessageTypes.ERROR, ErrorPayload(re = e.id, code = ErrorCodes.BAD_REQUEST, message = "Bad ${e.type} payload")))
        }
    }

    private fun receivePairResult(r: PairResultPayload) {
        val link = (mode as? Mode.Pair)?.link ?: return
        if (!r.ok || r.token.isNullOrBlank()) {
            _state.value = LinkState.PairFailed(when (r.reason) {
                PairFailReasons.DENIED -> "Pairing was turned down on the PC."
                PairFailReasons.TIMEOUT -> "Nobody answered on the PC in time. Try again and click Allow in the notch."
                PairFailReasons.CODE_EXPIRED -> "This pairing code has expired. Make a new one on the PC."
                PairFailReasons.CODE_INVALID -> "That code isn't valid any more (each code works once). Make a new one on the PC."
                PairFailReasons.RATE_LIMITED -> "Too many tries. Wait a minute, then make a new code on the PC."
                else -> "The PC refused pairing (${r.reason ?: "no reason given"})."
            })
            return
        }
        val pc = PairedPc(
            pcId = r.pcId ?: link.pcId,
            pcName = r.pcName?.takeIf { it.isNotBlank() } ?: link.pcName,
            fingerprint = link.fingerprint,
            port = link.port,
            ips = link.ips,
            lastIp = host,
            token = r.token,
        )
        _paired.value = pc
        _items.value = emptyList()
        scope.launch { storeLock.withLock { store.save(pc) } }
        mode = Mode.Hello(pc)
        sendHello(pc.token) // on the same connection (protocol.md §6)
    }

    /** Saves the address that just worked (and a renamed PC), so the next connection tries it first. */
    private fun rememberWorkingHost(pcName: String) {
        val pc = _paired.value ?: return
        val updated = pc.copy(lastIp = host, pcName = pcName.ifBlank { pc.pcName })
        if (updated == pc) return
        _paired.value = updated
        scope.launch { storeLock.withLock { store.save(updated) } }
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
        if (err.code == ErrorCodes.UNAUTHORIZED && mode is Mode.Hello && !authenticated) {
            _state.value = revokedState()
            return
        }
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
                // While the notch asks the user to allow this phone (up to 60 s), the PC sends nothing: allow a bit more.
                val deadAfter = if (authenticated) ProtocolInfo.DEAD_AFTER_MS else 75_000L
                if (now - lastReceived > deadAfter) {
                    Log.w(TAG, "Nothing from the PC for ${deadAfter / 1000} s, giving up")
                    synchronized(lock) { if (gen == generation) { socket?.cancel(); socket = null; generation++ } }
                    _state.value = LinkState.Disconnected("Lost the PC: no answer for ${deadAfter / 1000} seconds.")
                    return@launch
                }
                // Pings only once connected: before hello_ok only hello / pair_request may be sent (protocol.md §5).
                if (authenticated && now - lastSent >= ProtocolInfo.HEARTBEAT_MS) send(Envelope.create(MessageTypes.PING, EmptyPayload()))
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
        t.causes().any { it is PinMismatchException } -> "The PC at that address isn't your paired PC."
        response != null -> "The PC answered but isn't a Notch Link server (HTTP ${response.code})."
        t is SocketTimeoutException -> "The PC didn't answer. Same Wi-Fi? Is its network set to Private and Notch Link allowed through the firewall?"
        t is ConnectException -> "Connection refused. Is Notch Link turned on in the notch's Settings?"
        t is NoRouteToHostException -> "Can't reach that address from this network."
        t is javax.net.ssl.SSLException -> "Couldn't set up an encrypted connection: ${t.message ?: "TLS error"}"
        t is java.io.EOFException || t.message?.contains("reset", ignoreCase = true) == true ->
            "Lost the connection to the PC (the notch closed, or the network dropped)."
        t.message?.contains("EPERM") == true -> "Android blocked local network access. Allow Nearby devices for Notch Link."
        else -> "Connection failed: ${t.message ?: t.javaClass.simpleName}"
    }

    private fun Throwable.causes(): Sequence<Throwable> = generateSequence(this) { it.cause.takeIf { c -> c !== it } }

    private companion object {
        const val TAG = "NotchLink.Link"
    }
}
