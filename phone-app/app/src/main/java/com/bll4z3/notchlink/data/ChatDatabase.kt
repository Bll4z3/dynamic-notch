package com.bll4z3.notchlink.data

import android.content.Context
import androidx.paging.PagingSource
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Embedded
import androidx.room.Entity
import androidx.room.Index
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.Transaction
import androidx.room.migration.Migration
import androidx.sqlite.db.SupportSQLiteDatabase
import kotlinx.coroutines.flow.Flow

/**
 * Where an outgoing message has got to. Only ever moves forward (an ack never moves it back), so the values are
 * ordered and stored as their number.
 */
object Delivery {
    /** Stored, in the offline queue, not yet written to a live connection. */
    const val QUEUED = 0
    /** Written to the connection, no `delivered` ack yet (still in the queue: it goes again after a reconnect). */
    const val SENT = 1
    const val DELIVERED = 2
    const val READ = 3
}

/** Kinds of row in the thread: the protocol's message kinds, plus anything newer this app can't show. */
object RowKinds {
    const val TEXT = "text"
    const val LINK = "link"
    const val FILE = "file"
    const val UNSUPPORTED = "unsupported"
}

/** One chat message, either way (protocol.md §5 `message`). [id] is the envelope id. */
@Entity(tableName = "messages", indices = [Index("sortAt")])
data class MessageEntity(
    @PrimaryKey val id: String,
    val fromMe: Boolean,
    val kind: String,
    val text: String? = null,
    val url: String? = null,
    val title: String? = null,
    val fileId: String? = null,
    val fileName: String? = null,
    val fileSize: Long? = null,
    val mime: String? = null,
    /** The sender's clock when it was written (envelope `ts`): shown, not used for order. */
    val sentAt: Long,
    /** This phone's clock when it was stored: the thread's order (the PC's clock may differ from the phone's). */
    val sortAt: Long,
    /** Outgoing only, see [Delivery]. */
    val delivery: Int = Delivery.QUEUED,
    /** Incoming only: the user has seen it here (a `read` ack went, or is queued). */
    val readByMe: Boolean = false,
)

/** The persistent, ordered offline queue (protocol.md §9): whole envelopes, with their original id and ts. */
@Entity(tableName = "outbox", indices = [Index("envelopeId")])
data class OutboxEntity(
    @PrimaryKey(autoGenerate = true) val seq: Long = 0,
    val envelopeId: String,
    /** `message` (leaves on its delivered ack) or `ack` (leaves once written). */
    val type: String,
    val json: String,
)

/** Ids of incoming messages already stored, for de-duplication (protocol.md §9), kept even if the message is deleted. */
@Entity(tableName = "seen_ids")
data class SeenIdEntity(
    @PrimaryKey val id: String,
    val at: Long,
)

/**
 * Where a file transfer stands (Phase 7). Mine: preparing (hashing, making the preview) → offered (waiting for the PC's
 * accepted) → transferring → done. The PC's: transferring (accepted, downloading) → done. Either may end failed or
 * cancelled.
 */
object TransferStates {
    const val PREPARING = "preparing"
    const val OFFERED = "offered"
    const val TRANSFERRING = "transferring"
    const val DONE = "done"
    const val FAILED = "failed"
    const val CANCELLED = "cancelled"

    fun isFinal(state: String) = state == DONE || state == FAILED || state == CANCELLED
}

/**
 * A file going to or coming from the PC (protocol.md §8). Live progress isn't written here on every chunk (that would
 * reload the thread's pages): it lives in memory ([com.bll4z3.notchlink.link.FileTransfers.live]); [bytes] is a
 * checkpoint.
 */
@Entity(tableName = "transfers", primaryKeys = ["fileId", "fromMe"])
data class TransferEntity(
    val fileId: String,
    val fromMe: Boolean,
    /** The file_offer envelope's id and ts (resent unchanged; the PC's de-duplication key). */
    val offerId: String,
    val offerTs: Long,
    val name: String,
    val size: Long,
    val mime: String? = null,
    val sha256: String? = null,
    /** JPEG preview (≤ 32 KiB): made here for my files, sent by the PC for its own. */
    val thumb: ByteArray? = null,
    val width: Int? = null,
    val height: Int? = null,
    val durationMs: Long? = null,
    /** Mine: the picked file (content URI). */
    val sourceUri: String? = null,
    /** The PC's: where it's saved (a MediaStore Downloads URI, or a file path on Android 8–9). */
    val destUri: String? = null,
    val bytes: Long = 0,
    val state: String,
    val reason: String? = null,
    val createdAt: Long,
) {
    val active get() = !TransferStates.isFinal(state)
    override fun equals(other: Any?) = other is TransferEntity && other.fileId == fileId && other.fromMe == fromMe &&
        other.state == state && other.bytes == bytes && other.destUri == destUri && other.size == size &&
        other.reason == reason && (other.thumb?.size ?: -1) == (thumb?.size ?: -1) && other.sha256 == sha256
    override fun hashCode() = fileId.hashCode() * 31 + state.hashCode()
}

/** A row of the thread: the message, and its file's transfer if it has one. */
data class ThreadRow(
    @Embedded val m: MessageEntity,
    @Embedded(prefix = "t_") val t: TransferEntity?,
)

@Dao
interface ChatDao {
    // ---- Messages ----
    @Query(
        "SELECT m.*, t.fileId AS t_fileId, t.fromMe AS t_fromMe, t.offerId AS t_offerId, t.offerTs AS t_offerTs, " +
            "t.name AS t_name, t.size AS t_size, t.mime AS t_mime, t.sha256 AS t_sha256, t.thumb AS t_thumb, " +
            "t.width AS t_width, t.height AS t_height, t.durationMs AS t_durationMs, t.sourceUri AS t_sourceUri, " +
            "t.destUri AS t_destUri, t.bytes AS t_bytes, t.state AS t_state, t.reason AS t_reason, t.createdAt AS t_createdAt " +
            "FROM messages m LEFT JOIN transfers t ON t.fileId = m.fileId AND t.fromMe = m.fromMe " +
            "ORDER BY m.sortAt DESC, m.rowid DESC",
    )
    fun pages(): PagingSource<Int, ThreadRow>

    @Query("SELECT * FROM messages WHERE id = :id")
    suspend fun message(id: String): MessageEntity?

    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun insertMessage(m: MessageEntity): Long

    @Query("DELETE FROM messages WHERE id = :id")
    suspend fun deleteMessage(id: String)

    @Query("DELETE FROM messages")
    suspend fun deleteAllMessages()

    /** Moves outgoing messages forward to [state]; never backwards (a late "delivered" after "read"). */
    @Query("UPDATE messages SET delivery = :state WHERE fromMe = 1 AND delivery < :state AND id IN (:ids)")
    suspend fun advance(ids: List<String>, state: Int)

    @Query("SELECT id FROM messages WHERE fromMe = 0 AND readByMe = 0 ORDER BY sortAt")
    suspend fun unreadIds(): List<String>

    @Query("UPDATE messages SET readByMe = 1 WHERE id IN (:ids)")
    suspend fun markRead(ids: List<String>)

    /** Unread incoming messages, oldest first, for the notification. */
    @Query("SELECT * FROM messages WHERE fromMe = 0 AND readByMe = 0 ORDER BY sortAt")
    suspend fun unread(): List<MessageEntity>

    @Query("SELECT COUNT(*) FROM messages")
    fun count(): Flow<Int>

    // ---- Offline queue ----
    @Insert
    suspend fun enqueue(o: OutboxEntity): Long

    @Query("SELECT * FROM outbox ORDER BY seq")
    suspend fun outbox(): List<OutboxEntity>

    @Query("DELETE FROM outbox WHERE seq = :seq")
    suspend fun dequeue(seq: Long)

    /** Messages and file offers leave the queue when their delivered (or read) ack arrives. */
    @Query("DELETE FROM outbox WHERE type IN ('message', 'file_offer') AND envelopeId IN (:ids)")
    suspend fun delivered(ids: List<String>)

    /** A message (or file offer) deleted or cancelled while still queued is not sent. */
    @Query("DELETE FROM outbox WHERE type IN ('message', 'file_offer') AND envelopeId = :id")
    suspend fun unqueue(id: String)

    @Query("DELETE FROM outbox")
    suspend fun clearOutbox()

    // ---- De-duplication ----
    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun remember(seen: SeenIdEntity): Long

    /** Keeps at least the last 7 days or the last 5,000 ids, whichever is more (protocol.md §9). */
    @Query(
        "DELETE FROM seen_ids WHERE at < :olderThan AND id NOT IN " +
            "(SELECT id FROM seen_ids ORDER BY at DESC LIMIT 5000)",
    )
    suspend fun prune(olderThan: Long)

    @Query("DELETE FROM seen_ids")
    suspend fun clearSeen()

    // ---- Transfers (Phase 7) ----
    @Insert(onConflict = OnConflictStrategy.IGNORE)
    suspend fun insertTransfer(t: TransferEntity): Long

    @androidx.room.Update
    suspend fun updateTransfer(t: TransferEntity)

    @Query("SELECT * FROM transfers WHERE fileId = :fileId AND fromMe = :fromMe")
    suspend fun transfer(fileId: String, fromMe: Boolean): TransferEntity?

    @Query("SELECT * FROM messages WHERE fileId = :fileId AND fromMe = :fromMe LIMIT 1")
    suspend fun messageForFile(fileId: String, fromMe: Boolean): MessageEntity?

    @Query("SELECT * FROM transfers WHERE fromMe = 0 AND offerId = :offerId")
    suspend fun incomingOffer(offerId: String): TransferEntity?

    @Query("SELECT * FROM transfers WHERE state NOT IN ('done', 'failed', 'cancelled') ORDER BY createdAt")
    suspend fun activeTransfers(): List<TransferEntity>

    @Query("DELETE FROM transfers")
    suspend fun clearTransfers()

    /** A file of mine is ready: its transfer moves to offered, and the offer then the message join the queue, in order. */
    @Transaction
    suspend fun offerReady(t: TransferEntity, offer: OutboxEntity, message: OutboxEntity) {
        updateTransfer(t)
        enqueue(offer)
        enqueue(message)
    }

    /** A picked file shows at once (preparing); it's queued once hashed ([offerReady]). */
    @Transaction
    suspend fun insertOutgoingFile(m: MessageEntity, t: TransferEntity) {
        insertTransfer(t)
        insertMessage(m)
    }

    /** A new message from this phone: shown at once and queued, in one step (so a crash can't lose either). */
    @Transaction
    suspend fun insertOutgoing(m: MessageEntity, o: OutboxEntity) {
        insertMessage(m)
        enqueue(o)
    }

    /**
     * A message from the PC: remembers its id and stores it, in one step. False if the id was seen before (a resend
     * after a lost ack, protocol.md §9), even if the user has since deleted the message.
     */
    @Transaction
    suspend fun storeIncoming(m: MessageEntity, now: Long): Boolean {
        if (remember(SeenIdEntity(m.id, now)) == -1L) return false
        insertMessage(m)
        return true
    }

    /** Deletes a message here; if it was still queued it isn't sent either. */
    @Transaction
    suspend fun delete(id: String) {
        deleteMessage(id)
        unqueue(id)
    }

    /** Everything, for a new pairing with a different PC (a new pairing starts a new thread). */
    @Transaction
    suspend fun wipe() {
        deleteAllMessages()
        clearOutbox()
        clearSeen()
        clearTransfers()
    }
}

@Database(
    entities = [MessageEntity::class, OutboxEntity::class, SeenIdEntity::class, TransferEntity::class],
    version = 2,
    exportSchema = false,
)
abstract class ChatDatabase : RoomDatabase() {
    abstract fun chat(): ChatDao

    companion object {
        const val FILE_NAME = "notch-link-chat.db"

        /** Phase 7: file transfers. */
        private val MIGRATION_1_2 = object : Migration(1, 2) {
            override fun migrate(db: SupportSQLiteDatabase) {
                db.execSQL(
                    "CREATE TABLE IF NOT EXISTS `transfers` (`fileId` TEXT NOT NULL, `fromMe` INTEGER NOT NULL, " +
                        "`offerId` TEXT NOT NULL, `offerTs` INTEGER NOT NULL, `name` TEXT NOT NULL, `size` INTEGER NOT NULL, " +
                        "`mime` TEXT, `sha256` TEXT, `thumb` BLOB, `width` INTEGER, `height` INTEGER, `durationMs` INTEGER, " +
                        "`sourceUri` TEXT, `destUri` TEXT, `bytes` INTEGER NOT NULL, `state` TEXT NOT NULL, `reason` TEXT, " +
                        "`createdAt` INTEGER NOT NULL, PRIMARY KEY(`fileId`, `fromMe`))",
                )
            }
        }

        fun open(context: Context): ChatDatabase =
            Room.databaseBuilder(context, ChatDatabase::class.java, FILE_NAME).addMigrations(MIGRATION_1_2).build()
    }
}
