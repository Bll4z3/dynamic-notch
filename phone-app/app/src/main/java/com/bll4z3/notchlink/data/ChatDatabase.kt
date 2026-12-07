package com.bll4z3.notchlink.data

import android.content.Context
import androidx.paging.PagingSource
import androidx.room.Dao
import androidx.room.Database
import androidx.room.Entity
import androidx.room.Index
import androidx.room.Insert
import androidx.room.OnConflictStrategy
import androidx.room.PrimaryKey
import androidx.room.Query
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.Transaction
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

@Dao
interface ChatDao {
    // ---- Messages ----
    @Query("SELECT * FROM messages ORDER BY sortAt DESC, rowid DESC")
    fun pages(): PagingSource<Int, MessageEntity>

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

    /** Messages leave the queue when their delivered (or read) ack arrives. */
    @Query("DELETE FROM outbox WHERE type = 'message' AND envelopeId IN (:ids)")
    suspend fun delivered(ids: List<String>)

    /** A message deleted while still queued is not sent. */
    @Query("DELETE FROM outbox WHERE type = 'message' AND envelopeId = :id")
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
    }
}

@Database(entities = [MessageEntity::class, OutboxEntity::class, SeenIdEntity::class], version = 1, exportSchema = false)
abstract class ChatDatabase : RoomDatabase() {
    abstract fun chat(): ChatDao

    companion object {
        const val FILE_NAME = "notch-link-chat.db"

        fun open(context: Context): ChatDatabase =
            Room.databaseBuilder(context, ChatDatabase::class.java, FILE_NAME).build()
    }
}
