package com.bll4z3.notchlink.link

import android.Manifest
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.media.MediaScannerConnection
import android.net.Uri
import android.os.Build
import android.os.Environment
import android.os.ParcelFileDescriptor
import android.os.StatFs
import android.provider.MediaStore
import android.provider.OpenableColumns
import android.util.Log
import android.webkit.MimeTypeMap
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import com.bll4z3.notchlink.data.ChatDao
import com.bll4z3.notchlink.data.MessageEntity
import com.bll4z3.notchlink.data.OutboxEntity
import com.bll4z3.notchlink.data.RowKinds
import com.bll4z3.notchlink.data.TransferEntity
import com.bll4z3.notchlink.data.TransferStates
import com.bll4z3.notchlink.protocol.AckPayload
import com.bll4z3.notchlink.protocol.AckStates
import com.bll4z3.notchlink.protocol.ChatMessagePayload
import com.bll4z3.notchlink.protocol.Envelope
import com.bll4z3.notchlink.protocol.ErrorCodes
import com.bll4z3.notchlink.protocol.ErrorPayload
import com.bll4z3.notchlink.protocol.FileFailReasons
import com.bll4z3.notchlink.protocol.FileHttp
import com.bll4z3.notchlink.protocol.FileOfferPayload
import com.bll4z3.notchlink.protocol.FileProgressPayload
import com.bll4z3.notchlink.protocol.FileStates
import com.bll4z3.notchlink.protocol.MessageKinds
import com.bll4z3.notchlink.protocol.MessageTypes
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext
import okhttp3.Call
import okhttp3.MediaType.Companion.toMediaTypeOrNull
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import okio.BufferedSink
import java.io.File
import java.io.FileInputStream
import java.io.FileNotFoundException
import java.io.FileOutputStream
import java.io.IOException
import java.io.InputStream
import java.security.MessageDigest
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

/** What the chat lends the transfers: the queue, the thread's order and a way to send right now. */
interface TransferHost {
    suspend fun flush()
    fun nextSortAt(): Long
    fun sendNow(e: Envelope): Boolean
    val chatVisible: Boolean
}

/** Shows a received file in a notification (tap opens it). */
interface TransferNotifier {
    fun fileReceived(t: TransferEntity)
}

/** For the foreground service's notification: what's moving right now. */
data class TransferSummary(val count: Int, val name: String, val sending: Boolean, val receiving: Boolean, val bytes: Long, val size: Long)

/**
 * Notch Link file transfer on the phone (docs/protocol.md §8). The phone makes every HTTP request: it uploads its own
 * files (offer, then `PUT /files/{id}?offset=N` once the PC accepts, `HEAD` to find where to carry on after a drop) and
 * downloads the PC's (`GET` with `Range`), always over the pinned TLS connection with the device token. Files stream
 * through a small buffer, never whole into memory. The PC's files are saved to Downloads/Notch Link (MediaStore,
 * pending until the SHA-256 matches; Android 8–9 write the file directly). Every transfer is a row in Room, so it
 * survives the app being killed: unfinished ones resume after the next hello_ok. At most two move at a time.
 */
class FileTransfers(
    private val context: Context,
    private val dao: ChatDao,
    private val link: LinkRepository,
    private val scope: CoroutineScope,
) {
    lateinit var host: TransferHost
    var notifier: TransferNotifier? = null

    private val _live = MutableStateFlow<Map<String, Long>>(emptyMap())
    /** Live progress of moving files: key (see [key]) → bytes. The thread shows this over the stored checkpoint. */
    val live: StateFlow<Map<String, Long>> = _live.asStateFlow()

    private val _summary = MutableStateFlow<TransferSummary?>(null)
    /** What's moving (null when nothing): the service shows it and stays up for it. */
    val summary: StateFlow<TransferSummary?> = _summary.asStateFlow()

    private val jobs = ConcurrentHashMap<String, Job>()
    private val calls = ConcurrentHashMap<String, Call>()
    /** Transfers in flight (preparing, or a job running), for [summary]. */
    private val tracked = ConcurrentHashMap<String, TransferEntity>()
    private val slots = Semaphore(MAX_PARALLEL)
    private var ticker: Job? = null

    /** Once [host] is set: expires old offers (24 h). */
    fun start() {
        scope.launch { runCatching { expire() } }
    }

    // ---- Sending (phone → PC) ---------------------------------------------------------------------------------

    /** Sends picked files: each shows at once, is hashed and previewed, then offered (now or after the next hello). */
    suspend fun send(uris: List<Uri>): Int {
        var n = 0
        for (uri in uris) if (queue(uri)) n++
        return n
    }

    private suspend fun queue(uri: Uri): Boolean = withContext(Dispatchers.IO) {
        val cr = context.contentResolver
        runCatching { cr.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) } // keeps working after a restart
        var name: String? = null
        var size = -1L
        runCatching {
            cr.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE), null, null, null)?.use { c ->
                if (c.moveToFirst()) {
                    name = c.getString(0)
                    if (!c.isNull(1)) size = c.getLong(1)
                }
            }
        }
        if (size < 0) size = runCatching { cr.openFileDescriptor(uri, "r")?.use { it.statSize } }.getOrNull() ?: -1
        if (size < 0) {
            Log.w(TAG, "Can't read $uri")
            return@withContext false
        }
        val fileName = name?.takeIf { it.isNotBlank() } ?: uri.lastPathSegment ?: "file"
        val mime = cr.getType(uri)
            ?: MimeTypeMap.getSingleton().getMimeTypeFromExtension(fileName.substringAfterLast('.', "").lowercase())
            ?: "application/octet-stream"
        val now = System.currentTimeMillis()
        val t = TransferEntity(
            fileId = UUID.randomUUID().toString(), fromMe = true, offerId = UUID.randomUUID().toString(), offerTs = now,
            name = fileName, size = size, mime = mime, sourceUri = uri.toString(), state = TransferStates.PREPARING, createdAt = now,
        )
        val m = MessageEntity(
            id = UUID.randomUUID().toString(), fromMe = true, kind = RowKinds.FILE, fileId = t.fileId, fileName = fileName,
            fileSize = size, mime = mime, sentAt = now, sortAt = host.nextSortAt(),
        )
        dao.insertOutgoingFile(m, t)
        track(t)
        scope.launch(Dispatchers.IO) { prepare(m, t) }
        true
    }

    /** Hashes the file and makes its preview, then queues the offer and the message, in that order, and sends them. */
    private suspend fun prepare(m: MessageEntity, t0: TransferEntity) {
        val k = key(t0)
        try {
            val uri = Uri.parse(t0.sourceUri)
            val sha = sha256(openSource(uri))
            val preview = MediaPreviews.create(context, uri, t0.mime)
            val cur = dao.transfer(t0.fileId, true)
            if (cur == null || cur.state != TransferStates.PREPARING) return
            val t = cur.copy(
                sha256 = sha, thumb = preview?.jpeg, width = preview?.width, height = preview?.height,
                durationMs = preview?.durationMs, state = TransferStates.OFFERED,
            )
            val offer = Envelope.withId(MessageTypes.FILE_OFFER, FileOfferPayload(
                fileId = t.fileId, name = t.name, size = t.size, mime = t.mime, sha256 = sha,
                thumb = MediaPreviews.toBase64(t.thumb), width = t.width, height = t.height, durationMs = t.durationMs,
            ), t.offerId, t.offerTs)
            val message = Envelope.withId(MessageTypes.MESSAGE, ChatMessagePayload(
                kind = MessageKinds.FILE, fileId = t.fileId, name = t.name, size = t.size, mime = t.mime,
            ), m.id, m.sentAt)
            dao.offerReady(
                t,
                OutboxEntity(envelopeId = t.offerId, type = MessageTypes.FILE_OFFER, json = offer.toJson()),
                OutboxEntity(envelopeId = m.id, type = MessageTypes.MESSAGE, json = message.toJson()),
            )
            Log.i(TAG, "Prepared ${t.name} (${t.size} bytes)")
            untrack(k)
            host.flush()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            Log.w(TAG, "Couldn't prepare ${t0.name}", e)
            dao.transfer(t0.fileId, true)?.let { end(it, TransferStates.FAILED, FileFailReasons.IO_ERROR, tellPc = false) }
        }
    }

    // ---- Receiving (PC → phone) -------------------------------------------------------------------------------

    /** A file_offer from the PC: stored, acked delivered, accepted (or refused when the phone is full), then downloaded. */
    suspend fun onOffer(e: Envelope) {
        val f = runCatching { e.payloadAs<FileOfferPayload>() }.getOrNull()
        if (f == null || !safeId(f.fileId) || f.size < 0) {
            host.sendNow(Envelope.create(MessageTypes.ERROR, ErrorPayload(re = e.id, code = ErrorCodes.BAD_REQUEST, message = "Bad file_offer")))
            return
        }
        val existing = dao.incomingOffer(e.id) ?: dao.transfer(f.fileId, false)
        if (existing != null) {
            ack(e.id)
            when (existing.state) {
                TransferStates.TRANSFERRING -> { host.sendNow(progress(existing, FileStates.ACCEPTED, partialLength(existing))); startDownload(existing) }
                TransferStates.DONE -> host.sendNow(progress(existing, FileStates.DONE, existing.size))
                TransferStates.FAILED -> host.sendNow(progress(existing, FileStates.FAILED, existing.bytes, existing.reason ?: FileFailReasons.IO_ERROR))
                TransferStates.CANCELLED -> host.sendNow(progress(existing, FileStates.CANCELLED, existing.bytes))
            }
            return
        }
        var t = TransferEntity(
            fileId = f.fileId, fromMe = false, offerId = e.id, offerTs = e.ts, name = safeName(f.name), size = f.size,
            mime = f.mime, sha256 = f.sha256?.lowercase(), thumb = MediaPreviews.fromBase64(f.thumb),
            width = f.width?.takeIf { it in 1..99_999 }, height = f.height?.takeIf { it in 1..99_999 },
            durationMs = f.durationMs?.takeIf { it > 0 }, state = TransferStates.TRANSFERRING, createdAt = System.currentTimeMillis(),
        )
        val roomy = hasSpaceFor(f.size)
        if (!roomy) t = t.copy(state = TransferStates.FAILED, reason = FileFailReasons.NO_SPACE)
        dao.insertTransfer(t)
        ack(e.id)
        if (!roomy) {
            Log.w(TAG, "Refused ${t.name}: not enough space")
            host.sendNow(Envelope.create(MessageTypes.ERROR, ErrorPayload(re = e.id, code = ErrorCodes.FILE_REJECTED, message = "Not enough space on the phone")))
            host.sendNow(progress(t, FileStates.FAILED, 0, FileFailReasons.NO_SPACE))
            return
        }
        Log.i(TAG, "Accepting ${t.name} (${t.size} bytes)")
        host.sendNow(progress(t, FileStates.ACCEPTED, 0))
        startDownload(t)
    }

    // ---- Progress from the PC ---------------------------------------------------------------------------------

    /** file_progress from the PC: for my files the PC is the receiver; for its files it can only give up. */
    suspend fun onProgress(p: FileProgressPayload) {
        val mine = dao.transfer(p.fileId, true)
        val t = if (p.state == FileStates.FAILED || p.state == FileStates.CANCELLED) mine ?: dao.transfer(p.fileId, false) else mine
        if (t == null || !t.active) return
        when (p.state) {
            FileStates.ACCEPTED -> {
                if (t.state == TransferStates.PREPARING) return
                val bytes = (p.bytes ?: 0).coerceIn(0, t.size)
                val nt = t.copy(state = TransferStates.TRANSFERRING, bytes = bytes)
                if (nt != t) dao.updateTransfer(nt)
                setLive(nt, bytes)
                startUpload(nt, bytes)
            }
            FileStates.TRANSFERRING -> setLive(t, (p.bytes ?: 0).coerceIn(0, t.size)) // what the PC has stored
            FileStates.DONE -> {
                dao.updateTransfer(t.copy(state = TransferStates.DONE, bytes = t.size, reason = null))
                stopJob(key(t))
                clearLive(t)
                Log.i(TAG, "${t.name} arrived on the PC")
            }
            FileStates.FAILED -> end(t, TransferStates.FAILED, p.reason ?: FileFailReasons.IO_ERROR, tellPc = false)
            FileStates.CANCELLED -> end(t, TransferStates.CANCELLED, null, tellPc = false)
        }
    }

    // ---- Connection -------------------------------------------------------------------------------------------

    /**
     * hello_ok: unfinished transfers carry on. My uploads ask HEAD where to resume; downloads go on with Range from what's
     * saved, after re-sending accepted (protocol.md §8). Files whose prepare was interrupted are prepared again.
     */
    suspend fun onConnected() {
        expire()
        for (t in dao.activeTransfers()) {
            when {
                t.fromMe && t.state == TransferStates.PREPARING && !tracked.containsKey(key(t)) -> {
                    val m = dao.messageForFile(t.fileId, true) ?: continue
                    track(t)
                    scope.launch(Dispatchers.IO) { prepare(m, t) }
                }
                t.fromMe && t.state == TransferStates.TRANSFERRING -> startUpload(t, null)
                !t.fromMe && t.state == TransferStates.TRANSFERRING -> {
                    host.sendNow(progress(t, FileStates.ACCEPTED, partialLength(t)))
                    startDownload(t)
                }
            }
        }
    }

    /** Unpaired: nothing can move any more. Running transfers stop where they are. */
    fun stopAll() {
        for (k in jobs.keys.toList()) stopJob(k)
        tracked.clear()
        _live.value = emptyMap()
        updateSummary()
    }

    // ---- Cancel / open ----------------------------------------------------------------------------------------

    /** The user cancelled (either direction): both sides drop it. Partial downloads are deleted. */
    suspend fun cancel(fileId: String, fromMe: Boolean) {
        val t = dao.transfer(fileId, fromMe) ?: return
        if (t.active) end(t, TransferStates.CANCELLED, null, tellPc = true)
    }

    /** Cancels everything moving (the notification's Cancel). */
    suspend fun cancelAll() {
        for (t in dao.activeTransfers()) end(t, TransferStates.CANCELLED, null, tellPc = true)
    }

    /** An intent that opens the file (mine: the picked file; the PC's: the saved copy), or null if there's nothing to open. */
    fun openIntent(t: TransferEntity): Intent? {
        val where = (if (t.fromMe) t.sourceUri else t.destUri.takeIf { t.state == TransferStates.DONE }) ?: return null
        val uri = if (where.startsWith("/")) {
            runCatching { FileProvider.getUriForFile(context, "${context.packageName}.files", File(where)) }.getOrNull() ?: return null
        } else Uri.parse(where)
        return Intent(Intent.ACTION_VIEW)
            .setDataAndType(uri, t.mime ?: "*/*")
            .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_ACTIVITY_NEW_TASK)
    }

    /** The URI a thumbnail can be loaded from (Android 10+), when the offer had no preview. */
    fun previewUri(t: TransferEntity): Uri? {
        val where = (if (t.fromMe) t.sourceUri else t.destUri.takeIf { t.state == TransferStates.DONE }) ?: return null
        return if (where.startsWith("/")) Uri.fromFile(File(where)) else Uri.parse(where)
    }

    // ---- Upload -----------------------------------------------------------------------------------------------

    private fun startUpload(t: TransferEntity, from: Long?) {
        val k = key(t)
        if (jobs[k]?.isActive == true) return // already moving: a repeated accepted changes nothing
        track(t)
        val job = scope.launch(Dispatchers.IO) { slots.withPermit { upload(t.fileId, from) } }
        jobs[k] = job
        job.invokeOnCompletion { jobs.remove(k, job); untrack(k) }
    }

    private suspend fun upload(fileId: String, from: Long?) {
        var offset = from
        var failures = 0
        while (currentCoroutineContext().isActive) {
            val t = dao.transfer(fileId, true) ?: return
            if (t.state != TransferStates.TRANSFERRING) return
            val base = link.liveBaseUrl() ?: return // resumes after the next hello_ok
            val client = link.fileClient() ?: return
            val token = link.token() ?: return
            val k = key(t)
            val uri = Uri.parse(t.sourceUri)
            try {
                openSource(uri).close() // still readable? (a revoked permission or a deleted file fails here, for good)
            } catch (e: Exception) {
                Log.w(TAG, "${t.name} can't be read any more", e)
                end(t, TransferStates.FAILED, FileFailReasons.IO_ERROR, tellPc = true)
                return
            }
            try {
                if (offset == null) {
                    exec(k, client, request("$base/files/$fileId", token).head().build()).use { r ->
                        when (r.code) {
                            200 -> offset = r.header(FileHttp.OFFSET_HEADER)?.toLongOrNull() ?: 0
                            410 -> { end(t, TransferStates.CANCELLED, null, tellPc = false); return }
                            404 -> { end(t, TransferStates.FAILED, FileFailReasons.IO_ERROR, tellPc = false); return }
                            401 -> return
                            else -> throw IOException("HEAD ${r.code}")
                        }
                    }
                }
                val start = offset!!.coerceIn(0, t.size)
                Log.i(TAG, "Uploading ${t.name} from byte $start")
                val body = SourceBody(uri, start, t.size, t.mime) { pos -> setLive(t, pos) }
                exec(k, client, request("$base/files/$fileId?offset=$start", token).put(body).build()).use { r ->
                    when (r.code) {
                        204 -> { setLive(t, t.size); return } // all bytes are with the PC: its done (after the hash) ends it
                        409 -> { offset = r.header(FileHttp.OFFSET_HEADER)?.toLongOrNull(); return@use }
                        410 -> { end(t, TransferStates.CANCELLED, null, tellPc = false); return }
                        404, 413 -> { end(t, TransferStates.FAILED, FileFailReasons.IO_ERROR, tellPc = true); return }
                        507 -> { end(t, TransferStates.FAILED, FileFailReasons.NO_SPACE, tellPc = false); return }
                        401 -> return
                        else -> throw IOException("PUT ${r.code}")
                    }
                }
                failures = 0
            } catch (e: CancellationException) {
                throw e
            } catch (e: IOException) {
                currentCoroutineContext().ensureActive()
                failures++
                offset = null // ask HEAD where the PC got to
                Log.i(TAG, "Upload of ${t.name} interrupted (${e.message}); retry $failures")
                checkpoint(t)
                if (failures >= MAX_FAILURES) {
                    end(t, TransferStates.FAILED, FileFailReasons.IO_ERROR, tellPc = true)
                    return
                }
                delay(backoffMs(failures))
            }
        }
    }

    /** The picked file as a request body, from [from] to the end, read in small pieces. */
    private inner class SourceBody(
        private val uri: Uri,
        private val from: Long,
        private val size: Long,
        private val mime: String?,
        private val onProgress: (Long) -> Unit,
    ) : RequestBody() {
        override fun contentType() = (mime ?: "application/octet-stream").toMediaTypeOrNull()
        override fun contentLength() = size - from
        override fun writeTo(sink: BufferedSink) {
            openSourceAt(uri, from).use { input ->
                val buf = ByteArray(BUFFER)
                var pos = from
                var lastReport = 0L
                while (pos < size) {
                    val n = input.read(buf, 0, minOf(BUFFER.toLong(), size - pos).toInt())
                    if (n < 0) throw IOException("The file got shorter while it was sent")
                    sink.write(buf, 0, n)
                    pos += n
                    val now = System.currentTimeMillis()
                    if (now - lastReport >= UI_MS) { lastReport = now; onProgress(pos) }
                }
            }
        }
    }

    // ---- Download ---------------------------------------------------------------------------------------------

    private fun startDownload(t: TransferEntity) {
        val k = key(t)
        if (jobs[k]?.isActive == true) return
        track(t)
        val job = scope.launch(Dispatchers.IO) { slots.withPermit { download(t.fileId) } }
        jobs[k] = job
        job.invokeOnCompletion { jobs.remove(k, job); untrack(k) }
    }

    private suspend fun download(fileId: String) {
        var failures = 0
        while (currentCoroutineContext().isActive) {
            var t = dao.transfer(fileId, false) ?: return
            if (t.state != TransferStates.TRANSFERRING) return
            val base = link.liveBaseUrl() ?: return
            val client = link.fileClient() ?: return
            val token = link.token() ?: return
            val k = key(t)
            try {
                val sink = openSink(t)
                t = sink.transfer
                sink.use {
                    var have = sink.have.coerceAtMost(t.size)
                    if (have >= t.size) {
                        finishDownload(t, null)
                        return
                    }
                    val req = request("$base/files/$fileId", token).get()
                    if (have > 0) req.header("Range", "bytes=$have-")
                    Log.i(TAG, "Downloading ${t.name} from byte $have")
                    exec(k, client, req.build()).use { r ->
                        when (r.code) {
                            200 -> if (have > 0) { sink.channel.truncate(0); sink.channel.position(0); have = 0 }
                            206 -> Unit
                            416 -> { finishDownload(t, null); return }
                            410 -> { end(t, TransferStates.CANCELLED, null, tellPc = false); return }
                            404 -> { end(t, TransferStates.FAILED, FileFailReasons.IO_ERROR, tellPc = true); return }
                            401 -> return
                            else -> throw IOException("GET ${r.code}")
                        }
                        val digest = if (have == 0L) MessageDigest.getInstance("SHA-256") else null
                        val input = r.body.byteStream()
                        val buf = ByteArray(BUFFER)
                        var pos = have
                        var lastUi = 0L
                        var lastWire = 0L
                        while (pos < t.size) {
                            val n = input.read(buf)
                            if (n < 0) break
                            val take = minOf(n.toLong(), t.size - pos).toInt()
                            sink.write(buf, take)
                            digest?.update(buf, 0, take)
                            pos += take
                            val now = System.currentTimeMillis()
                            if (now - lastUi >= UI_MS) { lastUi = now; setLive(t, pos) }
                            if (now - lastWire >= WIRE_MS) { lastWire = now; host.sendNow(progress(t, FileStates.TRANSFERRING, pos)) }
                        }
                        sink.flush()
                        if (pos < t.size) throw IOException("The download ended early at $pos")
                        host.sendNow(progress(t, FileStates.TRANSFERRING, pos))
                        finishDownload(t, digest)
                        return
                    }
                }
            } catch (e: CancellationException) {
                throw e
            } catch (e: IOException) {
                currentCoroutineContext().ensureActive()
                failures++
                Log.i(TAG, "Download of ${t.name} interrupted (${e.message}); retry $failures")
                checkpoint(t, partialLength(t))
                if (failures >= MAX_FAILURES) {
                    end(t, TransferStates.FAILED, FileFailReasons.IO_ERROR, tellPc = true)
                    return
                }
                delay(backoffMs(failures))
            }
        }
    }

    /** All bytes saved: check the SHA-256, make the file visible (or delete it on a mismatch), tell the PC. */
    private suspend fun finishDownload(t: TransferEntity, digest: MessageDigest?) {
        val hash = digest?.let { hex(it.digest()) } ?: t.sha256?.let { sha256(openSaved(t)) }
        if (t.sha256 != null && hash != t.sha256) {
            Log.w(TAG, "${t.name}: SHA-256 doesn't match, deleting it")
            end(t, TransferStates.FAILED, FileFailReasons.HASH_MISMATCH, tellPc = true)
            return
        }
        val dest = t.destUri ?: throw IOException("No file")
        val final = if (dest.startsWith("/")) {
            val part = File(dest)
            val target = uniqueFile(part.parentFile!!, t.name)
            if (!part.renameTo(target)) throw IOException("Couldn't rename $part")
            MediaScannerConnection.scanFile(context, arrayOf(target.path), t.mime?.let { arrayOf(it) }, null)
            target.path
        } else {
            val values = ContentValues().apply { put(MediaStore.MediaColumns.IS_PENDING, 0) }
            context.contentResolver.update(Uri.parse(dest), values, null, null)
            dest
        }
        val done = t.copy(state = TransferStates.DONE, bytes = t.size, destUri = final, reason = null)
        dao.updateTransfer(done)
        clearLive(t)
        host.sendNow(progress(t, FileStates.DONE, t.size))
        Log.i(TAG, "Saved ${t.name}")
        if (!host.chatVisible) notifier?.fileReceived(done)
    }

    /** Where the PC's file is being written, opened at its end, with how much is there. */
    private inner class Sink(val transfer: TransferEntity, private val pfd: ParcelFileDescriptor?, private val out: FileOutputStream, val have: Long) : AutoCloseable {
        val channel get() = out.channel
        fun write(buf: ByteArray, n: Int) = out.write(buf, 0, n)
        fun flush() { out.flush(); runCatching { out.fd.sync() } }
        override fun close() { runCatching { out.close() }; runCatching { pfd?.close() } }
    }

    private suspend fun openSink(t0: TransferEntity): Sink {
        var t = t0
        if (useMediaStore()) {
            val cr = context.contentResolver
            var uri = t.destUri?.takeIf { !it.startsWith("/") }?.let(Uri::parse)
            var pfd = uri?.let { u -> try { cr.openFileDescriptor(u, "rw") } catch (e: FileNotFoundException) { null } }
            if (pfd == null) {
                val values = ContentValues().apply {
                    put(MediaStore.MediaColumns.DISPLAY_NAME, t.name)
                    put(MediaStore.MediaColumns.MIME_TYPE, t.mime ?: "application/octet-stream")
                    put(MediaStore.MediaColumns.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/" + FOLDER)
                    put(MediaStore.MediaColumns.IS_PENDING, 1)
                }
                uri = cr.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values) ?: throw IOException("MediaStore refused the file")
                t = t.copy(destUri = uri.toString(), bytes = 0)
                dao.updateTransfer(t)
                pfd = cr.openFileDescriptor(uri, "rw") ?: throw IOException("Can't open $uri")
            }
            val have = pfd.statSize.coerceAtLeast(0)
            val out = FileOutputStream(pfd.fileDescriptor)
            out.channel.position(have)
            return Sink(t, pfd, out, have)
        }
        val file = t.destUri?.takeIf { it.startsWith("/") }?.let(::File) ?: run {
            val dir = legacyFolder().apply { mkdirs() }
            File(dir, ".${t.fileId}.part").also { f ->
                t = t.copy(destUri = f.path, bytes = 0)
                dao.updateTransfer(t)
            }
        }
        file.parentFile?.mkdirs()
        val out = FileOutputStream(file, true)
        return Sink(t, null, out, file.length())
    }

    /** Android 10+: MediaStore Downloads. Android 8–9: the file itself, in Download/Notch Link with the storage permission, else the app's own Downloads folder. */
    private fun useMediaStore() = Build.VERSION.SDK_INT >= 29

    @Suppress("DEPRECATION")
    private fun legacyFolder(): File {
        val canWrite = ContextCompat.checkSelfPermission(context, Manifest.permission.WRITE_EXTERNAL_STORAGE) == PackageManager.PERMISSION_GRANTED
        val root = if (canWrite) Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS)
        else context.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS) ?: context.filesDir
        return File(root, FOLDER)
    }

    private fun uniqueFile(dir: File, name: String): File {
        val stem = name.substringBeforeLast('.', name)
        val ext = name.substringAfterLast('.', "").let { if (it.isEmpty() || it == name) "" else ".$it" }
        var i = 1
        while (true) {
            val f = File(dir, if (i == 1) name else "$stem ($i)$ext")
            if (!f.exists()) return f
            i++
        }
    }

    private fun openSaved(t: TransferEntity): InputStream {
        val dest = t.destUri ?: throw IOException("No file")
        return if (dest.startsWith("/")) FileInputStream(dest)
        else context.contentResolver.openInputStream(Uri.parse(dest)) ?: throw IOException("Can't read $dest")
    }

    private fun partialLength(t: TransferEntity): Long {
        val dest = t.destUri ?: return 0
        return try {
            if (dest.startsWith("/")) File(dest).length()
            else context.contentResolver.openFileDescriptor(Uri.parse(dest), "r")?.use { it.statSize.coerceAtLeast(0) } ?: 0
        } catch (e: Exception) {
            0
        }
    }

    private fun deletePartial(t: TransferEntity) {
        val dest = t.destUri ?: return
        runCatching {
            if (dest.startsWith("/")) File(dest).delete()
            else context.contentResolver.delete(Uri.parse(dest), null, null)
        }
    }

    // ---- Plumbing ---------------------------------------------------------------------------------------------

    /** Ends a transfer: stops its requests, deletes a partial download, takes an unsent offer out of the queue. */
    private suspend fun end(t: TransferEntity, state: String, reason: String?, tellPc: Boolean) {
        // Storage first, the job last: this may run inside the job being stopped, and nothing suspends after that.
        dao.updateTransfer(t.copy(state = state, reason = reason, bytes = _live.value[key(t)] ?: t.bytes))
        if (t.fromMe) {
            dao.unqueue(t.offerId)
            dao.messageForFile(t.fileId, true)?.let { if (state == TransferStates.CANCELLED && it.delivery == 0) dao.unqueue(it.id) }
        }
        if (!t.fromMe && t.state != TransferStates.DONE) deletePartial(t)
        clearLive(t)
        untrack(key(t))
        if (tellPc) host.sendNow(progress(t, if (state == TransferStates.CANCELLED) FileStates.CANCELLED else FileStates.FAILED, t.bytes, reason))
        Log.i(TAG, "${t.name}: $state${reason?.let { " ($it)" } ?: ""}")
        stopJob(key(t))
    }

    private fun stopJob(k: String) {
        calls.remove(k)?.cancel()
        jobs.remove(k)?.cancel()
    }

    /** Runs a call that [stopJob] can cut off. */
    private fun exec(k: String, client: OkHttpClient, req: Request): Response {
        val call = client.newCall(req)
        calls[k] = call
        try {
            return call.execute()
        } finally {
            calls.remove(k, call)
        }
    }

    private fun request(url: String, token: String) = Request.Builder().url(url).header("Authorization", "Bearer $token")

    private fun openSource(uri: Uri): InputStream =
        context.contentResolver.openInputStream(uri) ?: throw FileNotFoundException("Can't open $uri")

    /** The picked file from byte [from]: seeks when it's a real file, skips otherwise. */
    private fun openSourceAt(uri: Uri, from: Long): InputStream {
        val pfd = runCatching { context.contentResolver.openFileDescriptor(uri, "r") }.getOrNull()
        if (pfd != null) {
            val stream = ParcelFileDescriptor.AutoCloseInputStream(pfd)
            val seeked = runCatching { stream.channel.position(from); true }.getOrDefault(false)
            if (seeked) return stream
            stream.close()
        }
        val input = openSource(uri)
        var left = from
        while (left > 0) {
            val skipped = input.skip(left)
            if (skipped <= 0) { if (input.read() < 0) throw IOException("The file is shorter than before"); left-- } else left -= skipped
        }
        return input
    }

    private fun sha256(input: InputStream): String = input.use {
        val md = MessageDigest.getInstance("SHA-256")
        val buf = ByteArray(1024 * 1024)
        while (true) {
            val n = it.read(buf)
            if (n < 0) break
            md.update(buf, 0, n)
        }
        hex(md.digest())
    }

    private fun hex(bytes: ByteArray) = bytes.joinToString("") { "%02x".format(it) }

    private fun ack(id: String) = host.sendNow(Envelope.create(MessageTypes.ACK, AckPayload(state = AckStates.DELIVERED, ids = listOf(id))))

    private fun progress(t: TransferEntity, state: String, bytes: Long, reason: String? = null) =
        Envelope.create(MessageTypes.FILE_PROGRESS, FileProgressPayload(fileId = t.fileId, state = state, bytes = bytes, size = t.size, reason = reason))

    private suspend fun checkpoint(t: TransferEntity, bytes: Long? = null) {
        val b = bytes ?: _live.value[key(t)] ?: return
        dao.transfer(t.fileId, t.fromMe)?.let { cur -> if (cur.active && cur.bytes != b) dao.updateTransfer(cur.copy(bytes = b)) }
    }

    /** Expires offers not finished within 24 h (protocol.md §8). */
    private suspend fun expire() {
        val cutoff = System.currentTimeMillis() - FileHttp.EXPIRY_MS
        for (t in dao.activeTransfers()) if (t.createdAt < cutoff) end(t, TransferStates.FAILED, FileFailReasons.EXPIRED, tellPc = true)
    }

    private fun hasSpaceFor(bytes: Long): Boolean = runCatching {
        StatFs(Environment.getExternalStorageDirectory().path).availableBytes >= bytes + SPACE_MARGIN
    }.getOrDefault(true)

    private fun setLive(t: TransferEntity, bytes: Long) {
        _live.update { it + (key(t) to bytes) }
    }

    private fun clearLive(t: TransferEntity) {
        _live.update { it - key(t) }
    }

    private fun track(t: TransferEntity) {
        tracked[key(t)] = t
        updateSummary()
        if (ticker?.isActive != true) ticker = scope.launch {
            while (tracked.isNotEmpty()) {
                updateSummary()
                delay(1_000)
            }
            updateSummary()
        }
    }

    private fun untrack(k: String) {
        tracked.remove(k)
        updateSummary()
    }

    private fun updateSummary() {
        val all = tracked.values.toList()
        if (all.isEmpty()) { _summary.value = null; return }
        val live = _live.value
        _summary.value = TransferSummary(
            count = all.size,
            name = all.first().name,
            sending = all.any { it.fromMe },
            receiving = all.any { !it.fromMe },
            bytes = all.sumOf { live[key(it)] ?: it.bytes },
            size = all.sumOf { it.size },
        )
    }

    companion object {
        private const val TAG = "NotchLink.Files"
        const val FOLDER = "Notch Link"
        private const val MAX_PARALLEL = 2
        private const val MAX_FAILURES = 12
        private const val BUFFER = 256 * 1024
        private const val UI_MS = 100L
        private const val WIRE_MS = 500L
        private const val SPACE_MARGIN = 64L * 1024 * 1024

        fun key(t: TransferEntity) = key(t.fileId, t.fromMe)
        fun key(fileId: String, fromMe: Boolean) = "$fileId|${if (fromMe) 1 else 0}"

        /** 2, 4, 8, 16, 30 s… between retries of an interrupted transfer. */
        private fun backoffMs(failures: Int) = minOf(30_000L, 1000L shl failures.coerceAtMost(5))

        private fun safeId(id: String) = id.isNotEmpty() && id.length <= 64 && id.all { it.isLetterOrDigit() || it == '-' }

        /** A name from the PC, safe as a file name: no folders, no control or reserved characters, not too long. */
        fun safeName(name: String): String {
            var n = name.replace('\\', '/').substringAfterLast('/')
            n = n.map { c -> if (c.isISOControl() || c in "\"*:<>?|") '_' else c }.joinToString("").trim().trimEnd('.')
            if (n.isEmpty() || n.all { it == '.' }) n = "file"
            if (n.length > 150) {
                val ext = n.substringAfterLast('.', "").takeIf { it.length in 1..20 }?.let { ".$it" } ?: ""
                n = n.take(150 - ext.length) + ext
            }
            return n
        }
    }
}
