package com.bll4z3.notchlink.protocol

import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.decodeFromJsonElement
import kotlinx.serialization.json.encodeToJsonElement
import kotlinx.serialization.json.jsonObject
import java.util.UUID

// The Notch Link protocol, exactly as docs/protocol.md defines it. Change the doc first, then this file and the PC's
// Services/NotchLink/Protocol. Field names are the JSON names (camelCase).

object ProtocolInfo {
    /** Highest and lowest protocol versions this app speaks (protocol.md §10). */
    const val VERSION = 1
    const val MIN_VERSION = 1
    const val PORT = 52525
    /** NsdManager wants the type without ".local". */
    const val SERVICE_TYPE = "_notchlink._tcp"
    const val MAX_FRAME_BYTES = 1024 * 1024
    const val HEARTBEAT_MS = 25_000L
    const val DEAD_AFTER_MS = 60_000L
}

object MessageTypes {
    const val HELLO = "hello"
    const val HELLO_OK = "hello_ok"
    const val PAIR_REQUEST = "pair_request"
    const val PAIR_RESULT = "pair_result"
    const val MESSAGE = "message"
    const val ACK = "ack"
    const val STATUS = "status"
    const val PING = "ping"
    const val PONG = "pong"
    const val ERROR = "error"
    const val FILE_OFFER = "file_offer"
    const val FILE_PROGRESS = "file_progress"
    const val UNPAIR = "unpair"
    const val TYPING = "typing"
}

object MessageKinds {
    const val TEXT = "text"
    const val LINK = "link"
    const val FILE = "file"
}

object AckStates {
    const val DELIVERED = "delivered"
    const val READ = "read"
}

object FileStates {
    const val ACCEPTED = "accepted"
    const val TRANSFERRING = "transferring"
    const val DONE = "done"
    const val FAILED = "failed"
    const val CANCELLED = "cancelled"
}

object FileFailReasons {
    const val HASH_MISMATCH = "hash_mismatch"
    const val NO_SPACE = "no_space"
    const val IO_ERROR = "io_error"
    const val EXPIRED = "expired"
}

/** File bytes over HTTPS (protocol.md §8). */
object FileHttp {
    /** `PUT` / `HEAD` answer with how many bytes the PC has. */
    const val OFFSET_HEADER = "Notchlink-Offset"
    /** An offer not finished within this long expires. */
    const val EXPIRY_MS = 24L * 60 * 60 * 1000
    /** A file_offer preview: longest side, and most bytes (decoded). */
    const val THUMB_SIDE = 256
    const val THUMB_MAX_BYTES = 32 * 1024
}

object ErrorCodes {
    const val BAD_REQUEST = "bad_request"
    const val UNKNOWN_TYPE = "unknown_type"
    const val UNSUPPORTED_VERSION = "unsupported_version"
    const val UNAUTHORIZED = "unauthorized"
    const val HANDSHAKE_TIMEOUT = "handshake_timeout"
    const val FILE_NOT_FOUND = "file_not_found"
    const val FILE_REJECTED = "file_rejected"
    const val INTERNAL = "internal"
}

object PairFailReasons {
    const val CODE_INVALID = "pair_code_invalid"
    const val CODE_EXPIRED = "pair_code_expired"
    const val DENIED = "pair_denied"
    const val TIMEOUT = "pair_timeout"
    const val RATE_LIMITED = "rate_limited"
}

/** WebSocket close codes (protocol.md §11). */
object CloseCodes {
    const val NORMAL = 1000
    const val GOING_AWAY = 1001
    const val UNPAIRED = 4000
    const val UNSUPPORTED_VERSION = 4001
    const val BAD_REQUEST = 4002
    const val UNAUTHORIZED = 4003
    const val TIMEOUT = 4008
    const val REPLACED = 4009

    /** After these the phone stops and tells the user instead of reconnecting. */
    fun isFinal(code: Int) = code == UNPAIRED || code == UNSUPPORTED_VERSION || code == UNAUTHORIZED || code == REPLACED
}

/** camelCase as written, unknown fields ignored, nulls left out (protocol.md §4). */
val ProtocolJson = Json {
    ignoreUnknownKeys = true
    explicitNulls = false
    encodeDefaults = true
}

/** The wrapper around every message: `{ "v", "type", "id", "ts", "payload" }`. */
@Serializable
data class Envelope(
    val v: Int,
    val type: String,
    val id: String,
    val ts: Long,
    val payload: JsonObject,
) {
    inline fun <reified T> payloadAs(): T = ProtocolJson.decodeFromJsonElement(payload)

    fun toJson(): String = ProtocolJson.encodeToString(serializer(), this)

    companion object {
        /** A new envelope from this side, with a fresh id and the current time. */
        inline fun <reified T> create(type: String, payload: T): Envelope = Envelope(
            v = ProtocolInfo.VERSION,
            type = type,
            id = UUID.randomUUID().toString(),
            ts = System.currentTimeMillis(),
            payload = ProtocolJson.encodeToJsonElement(payload).jsonObject,
        )

        /** An envelope with a given id and ts: a queued item keeps both however often it's resent (protocol.md §9). */
        inline fun <reified T> withId(type: String, payload: T, id: String, ts: Long): Envelope = Envelope(
            v = ProtocolInfo.VERSION,
            type = type,
            id = id,
            ts = ts,
            payload = ProtocolJson.encodeToJsonElement(payload).jsonObject,
        )

        /** Parses one frame; null if it isn't a well-formed envelope. */
        fun parse(json: String): Envelope? = try {
            ProtocolJson.decodeFromString(serializer(), json).takeIf { it.v >= 1 && it.type.isNotBlank() && it.id.isNotBlank() }
        } catch (e: Exception) {
            null
        }
    }
}

@Serializable
data class HelloPayload(
    val minV: Int = ProtocolInfo.MIN_VERSION,
    val deviceId: String,
    val deviceName: String,
    val model: String? = null,
    val platform: String? = "android",
    val app: String? = null,
    /** Required from Phase 4 on. */
    val token: String? = null,
)

@Serializable
data class HelloOkPayload(
    val re: String = "",
    val v: Int = 1,
    val pcId: String = "",
    val pcName: String = "",
    val app: String? = null,
    val heartbeatSec: Int = 25,
)

@Serializable
data class PairRequestPayload(
    val code: String,
    val deviceId: String,
    val deviceName: String,
    val model: String? = null,
    val platform: String? = "android",
    val app: String? = null,
)

@Serializable
data class PairResultPayload(
    val re: String = "",
    val ok: Boolean = false,
    val token: String? = null,
    val pcId: String? = null,
    val pcName: String? = null,
    val reason: String? = null,
)

/** A chat item: kind text (text), link (url, title, text) or file (fileId, name, size, mime). */
@Serializable
data class ChatMessagePayload(
    val kind: String,
    val text: String? = null,
    val url: String? = null,
    val title: String? = null,
    val fileId: String? = null,
    val name: String? = null,
    val size: Long? = null,
    val mime: String? = null,
)

@Serializable
data class AckPayload(
    val state: String,
    val ids: List<String>,
)

@Serializable
data class StatusPayload(
    val battery: Int? = null,
    val charging: Boolean? = null,
)

@Serializable
class EmptyPayload

@Serializable
data class PongPayload(val re: String = "")

@Serializable
data class VersionRange(val min: Int, val max: Int)

@Serializable
data class ErrorPayload(
    val re: String? = null,
    val code: String = "",
    val message: String? = null,
    val fatal: Boolean = false,
    /** Only with unsupported_version: the range the other side speaks. */
    val supported: VersionRange? = null,
)

@Serializable
data class FileOfferPayload(
    val fileId: String,
    val name: String,
    val size: Long,
    val mime: String? = null,
    val sha256: String? = null,
    /** Optional base64 JPEG preview (images and videos): longest side ≤ 256 px, ≤ 32 KiB decoded. */
    val thumb: String? = null,
    val width: Int? = null,
    val height: Int? = null,
    val durationMs: Long? = null,
)

@Serializable
data class FileProgressPayload(
    val fileId: String,
    val state: String,
    val bytes: Long? = null,
    val size: Long? = null,
    val reason: String? = null,
)

@Serializable
data class UnpairPayload(
    val deviceId: String,
    val reason: String? = null,
)

/** The user is typing in the chat (true) or stopped (false). Optional, never queued or acked (protocol.md §5). */
@Serializable
data class TypingPayload(
    val active: Boolean,
)
