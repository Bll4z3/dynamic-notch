using DynamicNotch.NotchLink.Protocol;
using DynamicNotch.Services;
using Microsoft.Data.Sqlite;

namespace DynamicNotch.NotchLink;

/// <summary>
/// Where a chat item stands. Outgoing: queued → sent → delivered → read; a file waits as pending_file while it's being
/// prepared (hashed, previewed), then becomes queued. Incoming: received → read.
/// </summary>
public static class ChatStates
{
    public const string Queued = "queued", Sent = "sent", Delivered = "delivered", Read = "read";
    public const string PendingFile = "pending_file", Received = "received";

    /// <summary>Order of the outgoing states, so an ack never moves a message backwards (a late "delivered" after "read").</summary>
    public static int Rank(string state) => state switch
    {
        Queued => 0, Sent => 1, Delivered => 2, Read => 3, _ => -1,
    };
}

/// <summary>One stored chat item (a protocol <c>message</c>), either way.</summary>
public sealed class ChatMessage
{
    /// <summary>Insertion order on this PC (SQLite rowid): the thread is shown in arrival order.</summary>
    public long Seq { get; init; }
    /// <summary>The envelope id (unique per sender; the de-duplication key).</summary>
    public string Id { get; init; } = "";
    public string DeviceId { get; init; } = "";
    public bool Outgoing { get; init; }
    public string Kind { get; init; } = MessageKinds.Text;
    public string? Text { get; init; }
    public string? Url { get; init; }
    public string? Title { get; init; }
    public string? FileId { get; init; }
    public string? FileName { get; init; }
    public long? FileSize { get; init; }
    public string? Mime { get; init; }
    /// <summary>Outgoing file: the local path it's sent from.</summary>
    public string? FilePath { get; init; }
    /// <summary>The sender's clock (envelope ts), Unix ms. For display.</summary>
    public long Ts { get; init; }
    public string State { get; set; } = ChatStates.Received;
    /// <summary>A file's transfer (progress, saved path, preview), or null if there is none (text, or an old file message).</summary>
    public TransferInfo? Transfer { get; set; }

    public ChatMessagePayload ToPayload() => new()
    {
        Kind = Kind, Text = Text, Url = Url, Title = Title, FileId = FileId, Name = FileName, Size = FileSize, Mime = Mime,
    };

    /// <summary>The envelope to (re)send: same id and ts every time (protocol.md §9).</summary>
    public Envelope ToEnvelope() => Envelope.Create(MessageTypes.Message, ToPayload(), Id, Ts);

    /// <summary>The most text one message carries (protocol.md §5: 64 KiB).</summary>
    public const int MaxTextBytes = 64 * 1024;
    private const int MaxUrlLength = 8 * 1024;

    /// <summary>
    /// A new outgoing message from what the user typed: a link if it's a single http(s) URL, otherwise text (cut to
    /// 64 KiB). Null if there's nothing to send.
    /// </summary>
    public static ChatMessage? Compose(string deviceId, string typed)
    {
        string text = typed.Trim().Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.Length == 0) return null;
        long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string id = Guid.NewGuid().ToString();
        if (IsWebUrl(text) && text.Length <= MaxUrlLength && !text.Any(char.IsWhiteSpace))
            return new ChatMessage { Id = id, DeviceId = deviceId, Outgoing = true, Kind = MessageKinds.Link, Url = text, Ts = ts, State = ChatStates.Queued };
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxTextBytes)
        {
            int n = Math.Min(text.Length, MaxTextBytes);
            while (n > 0 && System.Text.Encoding.UTF8.GetByteCount(text.AsSpan(0, n)) > MaxTextBytes) n -= 256;
            if (n > 0 && char.IsHighSurrogate(text[n - 1])) n--;
            text = text[..Math.Max(n, 0)];
        }
        return new ChatMessage { Id = id, DeviceId = deviceId, Outgoing = true, Kind = MessageKinds.Text, Text = text, Ts = ts, State = ChatStates.Queued };
    }

    /// <summary>A file to send (dropped on the Phone page or picked): pending_file while it's prepared.</summary>
    public static ChatMessage ComposeFile(string deviceId, string path, long size, string mime) => new()
    {
        Id = Guid.NewGuid().ToString(), DeviceId = deviceId, Outgoing = true, Kind = MessageKinds.File,
        FileId = Guid.NewGuid().ToString(), FileName = Path.GetFileName(path), FileSize = size, Mime = mime, FilePath = path,
        Ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), State = ChatStates.PendingFile,
    };

    public static bool IsWebUrl(string? s) =>
        Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps);
}

/// <summary>
/// The Notch Link chat history in SQLite (notch-link-chat.db in the data folder). Doubles as the PC's offline queue
/// (outgoing rows not yet delivered) and its de-duplication record for incoming messages (protocol.md §9): every
/// incoming id is kept, even after the user deletes the bubble. Thread-safe: one connection behind a lock, and every
/// call is quick, but call it off the UI thread anyway.
/// </summary>
public sealed class ChatStore : IDisposable
{
    public const string FileName = "notch-link-chat.db";
    private const int SchemaVersion = 2;
    // A message plus its file's transfer, if any (LEFT JOIN on the same phone, direction and fileId).
    private const string Columns =
        "m.rowid, m.id, m.deviceId, m.outgoing, m.kind, m.text, m.url, m.title, m.fileId, m.fileName, m.fileSize, m.mime, m.filePath, m.ts, m.state, " +
        "t.state, t.bytes, t.size, t.reason, t.path, t.thumb, t.width, t.height, t.durationMs";
    private const string FromMessages =
        "FROM messages m LEFT JOIN transfers t ON t.deviceId = m.deviceId AND t.outgoing = m.outgoing AND t.fileId = m.fileId";
    private const string TransferColumns =
        "fileId, offerId, offerTs, deviceId, outgoing, name, size, mime, sha256, thumb, width, height, durationMs, path, stamp, bytes, state, reason, createdAt, offerDelivered";

    private readonly object _gate = new();
    private readonly SqliteConnection _db;
    private SqliteTransaction? _tx; // the open transaction: Microsoft.Data.Sqlite wants it set on every command

    public ChatStore(string? path = null)
    {
        path ??= Path.Combine(SettingsService.DataFolder, FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString());
        _db.Open();
        Exec("PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 3000;");
        long version = (long)Scalar("PRAGMA user_version")!;
        if (version < 1)
        {
            Exec("""
                CREATE TABLE IF NOT EXISTS messages (
                    id        TEXT NOT NULL,
                    deviceId  TEXT NOT NULL,
                    outgoing  INTEGER NOT NULL,
                    kind      TEXT NOT NULL,
                    text      TEXT, url TEXT, title TEXT,
                    fileId    TEXT, fileName TEXT, fileSize INTEGER, mime TEXT, filePath TEXT,
                    ts        INTEGER NOT NULL,
                    storedAt  INTEGER NOT NULL,
                    state     TEXT NOT NULL,
                    readAcked INTEGER NOT NULL DEFAULT 0,
                    deleted   INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (deviceId, outgoing, id)
                );
                CREATE INDEX IF NOT EXISTS messages_thread ON messages (deviceId, deleted);
                """);
        }
        if (version < 2)
        {
            // Phase 7: file transfers, either way. Keyed per phone and direction, so a phone can't collide with the PC's ids.
            Exec("""
                CREATE TABLE IF NOT EXISTS transfers (
                    deviceId       TEXT NOT NULL,
                    outgoing       INTEGER NOT NULL,
                    fileId         TEXT NOT NULL,
                    offerId        TEXT NOT NULL,
                    offerTs        INTEGER NOT NULL,
                    name           TEXT NOT NULL,
                    size           INTEGER NOT NULL,
                    mime           TEXT, sha256 TEXT, thumb BLOB, width INTEGER, height INTEGER, durationMs INTEGER,
                    path           TEXT, stamp INTEGER,
                    bytes          INTEGER NOT NULL DEFAULT 0,
                    state          TEXT NOT NULL,
                    reason         TEXT,
                    createdAt      INTEGER NOT NULL,
                    offerDelivered INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (deviceId, outgoing, fileId)
                );
                CREATE INDEX IF NOT EXISTS transfers_offer ON transfers (deviceId, outgoing, offerId);
                CREATE INDEX IF NOT EXISTS transfers_state ON transfers (state);
                """);
        }
        if (version < SchemaVersion) Exec($"PRAGMA user_version = {SchemaVersion}");
    }

    /// <summary>Stores a message from the phone. False if this id was already stored (a resend): don't show it again.</summary>
    public bool TryInsertIncoming(string deviceId, Envelope e, ChatMessagePayload p, out ChatMessage message, out string existingState)
    {
        message = new ChatMessage
        {
            Id = e.Id, DeviceId = deviceId, Outgoing = false, Kind = p.Kind, Text = p.Text, Url = p.Url, Title = p.Title,
            FileId = p.FileId, FileName = p.Name, FileSize = p.Size, Mime = p.Mime, Ts = e.Ts > 0 ? e.Ts : Now(), State = ChatStates.Received,
        };
        lock (_gate)
        {
            existingState = Scalar("SELECT state FROM messages WHERE deviceId = $d AND outgoing = 0 AND id = $id",
                ("$d", deviceId), ("$id", e.Id)) as string ?? "";
            if (existingState.Length > 0) return false;
            message = InsertLocked(message);
            if (p.Kind == MessageKinds.File && p.FileId != null) message.Transfer = GetTransferLocked(deviceId, false, p.FileId)?.ToInfo();
            return true;
        }
    }

    /// <summary>Stores a file to send: its message (pending_file) and its transfer (preparing), together.</summary>
    public ChatMessage InsertOutgoingFile(ChatMessage m, FileTransfer t)
    {
        ChatMessage stored = m;
        InTransaction(() =>
        {
            InsertTransferLocked(t);
            stored = InsertLocked(m);
        });
        stored.Transfer = t.ToInfo();
        return stored;
    }

    // ── Transfers (Phase 7) ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Adds a transfer. False if this phone already has one with this fileId and direction.</summary>
    public bool InsertTransfer(FileTransfer t)
    {
        lock (_gate)
        {
            if (Scalar("SELECT 1 FROM transfers WHERE deviceId = $d AND outgoing = $o AND fileId = $f",
                    ("$d", t.DeviceId), ("$o", t.Outgoing ? 1 : 0), ("$f", t.FileId)) != null) return false;
            InsertTransferLocked(t);
            return true;
        }
    }

    private void InsertTransferLocked(FileTransfer t) =>
        Exec($"INSERT INTO transfers ({TransferColumns}) VALUES ($f, $oid, $ots, $d, $o, $n, $s, $m, $h, $th, $w, $hh, $dur, $p, $st, $b, $state, $r, $c, $od)",
            TransferArgs(t));

    private static (string, object?)[] TransferArgs(FileTransfer t) => new (string, object?)[]
    {
        ("$f", t.FileId), ("$oid", t.OfferId), ("$ots", t.OfferTs), ("$d", t.DeviceId), ("$o", t.Outgoing ? 1 : 0), ("$n", t.Name),
        ("$s", t.Size), ("$m", t.Mime), ("$h", t.Sha256), ("$th", t.Thumb), ("$w", t.Width), ("$hh", t.Height), ("$dur", t.DurationMs),
        ("$p", t.Path), ("$st", t.Stamp), ("$b", t.Bytes), ("$state", t.State), ("$r", t.Reason), ("$c", t.CreatedAt), ("$od", t.OfferDelivered ? 1 : 0),
    };

    /// <summary>Writes every changing field of a transfer back (size, hash, preview, path, bytes, state…).</summary>
    public void UpdateTransfer(FileTransfer t)
    {
        lock (_gate)
            Exec("""
                UPDATE transfers SET size = $s, sha256 = $h, thumb = $th, width = $w, height = $hh, durationMs = $dur, path = $p,
                    stamp = $st, bytes = $b, state = $state, reason = $r, offerDelivered = $od
                WHERE deviceId = $d AND outgoing = $o AND fileId = $f
                """, TransferArgs(t));
    }

    public FileTransfer? GetTransfer(string deviceId, bool outgoing, string fileId)
    {
        lock (_gate) return GetTransferLocked(deviceId, outgoing, fileId);
    }

    private FileTransfer? GetTransferLocked(string deviceId, bool outgoing, string fileId) =>
        QueryTransfers($"SELECT {TransferColumns} FROM transfers WHERE deviceId = $d AND outgoing = $o AND fileId = $f",
            ("$d", deviceId), ("$o", outgoing ? 1 : 0), ("$f", fileId)).FirstOrDefault();

    /// <summary>An incoming offer already stored under this envelope id (a resend).</summary>
    public FileTransfer? FindIncomingOffer(string deviceId, string offerId)
    {
        lock (_gate)
            return QueryTransfers($"SELECT {TransferColumns} FROM transfers WHERE deviceId = $d AND outgoing = 0 AND offerId = $id",
                ("$d", deviceId), ("$id", offerId)).FirstOrDefault();
    }

    /// <summary>Every transfer that isn't finished (any phone, either way), oldest first.</summary>
    public List<FileTransfer> ActiveTransfers()
    {
        lock (_gate)
            return QueryTransfers($"SELECT {TransferColumns} FROM transfers WHERE state NOT IN ('{TransferStates.Done}', '{TransferStates.Failed}', '{TransferStates.Cancelled}') ORDER BY createdAt");
    }

    /// <summary>Marks outgoing offers whose delivered ack arrived, so they aren't resent. Ids that aren't offers are ignored.</summary>
    public void MarkOffersDelivered(string deviceId, IEnumerable<string> ids)
    {
        InTransaction(() =>
        {
            foreach (var id in ids)
                Exec("UPDATE transfers SET offerDelivered = 1 WHERE deviceId = $d AND outgoing = 1 AND offerId = $id AND offerDelivered = 0",
                    ("$d", deviceId), ("$id", id));
        });
    }

    /// <summary>Sets an outgoing message's state as is (pending_file → queued once its file is prepared).</summary>
    public void SetOutgoingState(string deviceId, string id, string state)
    {
        lock (_gate)
            Exec("UPDATE messages SET state = $s WHERE deviceId = $d AND outgoing = 1 AND id = $id", ("$s", state), ("$d", deviceId), ("$id", id));
    }

    /// <summary>Corrects the size an outgoing file message shows (the file changed between the drop and the hash).</summary>
    public void SetOutgoingFileSize(string deviceId, string id, long size)
    {
        lock (_gate)
            Exec("UPDATE messages SET fileSize = $s WHERE deviceId = $d AND outgoing = 1 AND id = $id", ("$s", size), ("$d", deviceId), ("$id", id));
    }

    /// <summary>Outgoing file messages still waiting to be prepared (an interrupted prepare, or Phase 5's pending files).</summary>
    public List<ChatMessage> PendingFiles()
    {
        lock (_gate)
            return Query($"SELECT {Columns} {FromMessages} WHERE m.outgoing = 1 AND m.deleted = 0 AND m.state = '{ChatStates.PendingFile}' ORDER BY m.rowid");
    }

    /// <summary>The outgoing message that carries this file.</summary>
    public ChatMessage? OutgoingFileMessage(string deviceId, string fileId)
    {
        lock (_gate)
            return Query($"SELECT {Columns} {FromMessages} WHERE m.deviceId = $d AND m.outgoing = 1 AND m.fileId = $f LIMIT 1",
                ("$d", deviceId), ("$f", fileId)).FirstOrDefault();
    }

    private List<FileTransfer> QueryTransfers(string sql, params (string, object?)[] args)
    {
        using var cmd = NewCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        var list = new List<FileTransfer>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new FileTransfer
            {
                FileId = r.GetString(0), OfferId = r.GetString(1), OfferTs = r.GetInt64(2), DeviceId = r.GetString(3), Outgoing = r.GetInt64(4) != 0,
                Name = r.GetString(5), Size = r.GetInt64(6), Mime = Str(r, 7), Sha256 = Str(r, 8), Thumb = r.IsDBNull(9) ? null : (byte[])r[9],
                Width = IntOrNull(r, 10), Height = IntOrNull(r, 11), DurationMs = r.IsDBNull(12) ? null : r.GetInt64(12), Path = Str(r, 13),
                Stamp = r.IsDBNull(14) ? null : r.GetInt64(14), Bytes = r.GetInt64(15), State = r.GetString(16), Reason = Str(r, 17),
                CreatedAt = r.GetInt64(18), OfferDelivered = r.GetInt64(19) != 0,
            });
        }
        return list;
    }

    private static int? IntOrNull(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : (int)r.GetInt64(i);

    /// <summary>Stores a message typed on the PC (state queued, or pending_file for a dropped file).</summary>
    public ChatMessage InsertOutgoing(ChatMessage m)
    {
        lock (_gate) return InsertLocked(m);
    }

    private ChatMessage InsertLocked(ChatMessage m)
    {
        using var cmd = NewCommand();
        cmd.CommandText = """
            INSERT INTO messages (id, deviceId, outgoing, kind, text, url, title, fileId, fileName, fileSize, mime, filePath, ts, storedAt, state)
            VALUES ($id, $d, $o, $k, $text, $url, $title, $fid, $fname, $fsize, $mime, $fpath, $ts, $now, $state);
            SELECT last_insert_rowid();
            """;
        Bind(cmd, ("$id", m.Id), ("$d", m.DeviceId), ("$o", m.Outgoing ? 1 : 0), ("$k", m.Kind), ("$text", m.Text), ("$url", m.Url),
            ("$title", m.Title), ("$fid", m.FileId), ("$fname", m.FileName), ("$fsize", m.FileSize), ("$mime", m.Mime),
            ("$fpath", m.FilePath), ("$ts", m.Ts), ("$now", Now()), ("$state", m.State));
        long seq = (long)cmd.ExecuteScalar()!;
        return new ChatMessage
        {
            Seq = seq, Id = m.Id, DeviceId = m.DeviceId, Outgoing = m.Outgoing, Kind = m.Kind, Text = m.Text, Url = m.Url,
            Title = m.Title, FileId = m.FileId, FileName = m.FileName, FileSize = m.FileSize, Mime = m.Mime, FilePath = m.FilePath,
            Ts = m.Ts, State = m.State,
        };
    }

    /// <summary>Up to <paramref name="limit"/> messages of a thread before <paramref name="beforeSeq"/> (newest page if null), oldest first.</summary>
    public List<ChatMessage> Page(string deviceId, long? beforeSeq, int limit = 50)
    {
        lock (_gate)
        {
            var list = Query($"SELECT {Columns} {FromMessages} WHERE m.deviceId = $d AND m.deleted = 0 AND m.rowid < $before ORDER BY m.rowid DESC LIMIT $n",
                ("$d", deviceId), ("$before", beforeSeq ?? long.MaxValue), ("$n", limit));
            list.Reverse();
            return list;
        }
    }

    /// <summary>
    /// The offline queue for a phone: outgoing messages without a delivered ack yet, oldest first. A file whose transfer
    /// was cancelled or failed before the phone got it stays out (there's nothing to fetch any more).
    /// </summary>
    public List<ChatMessage> Queued(string deviceId)
    {
        lock (_gate)
            return Query($"SELECT {Columns} {FromMessages} WHERE m.deviceId = $d AND m.outgoing = 1 AND m.state IN ('{ChatStates.Queued}', '{ChatStates.Sent}') " +
                         $"AND (t.state IS NULL OR t.state NOT IN ('{TransferStates.Cancelled}', '{TransferStates.Failed}')) ORDER BY m.rowid",
                ("$d", deviceId));
    }

    /// <summary>
    /// Applies an ack (or "sent") to outgoing messages, only moving them forward. Returns the ids that changed. Ids from
    /// other phones are ignored.
    /// </summary>
    public List<string> MarkOutgoing(string deviceId, IEnumerable<string> ids, string state)
    {
        int rank = ChatStates.Rank(state);
        var changed = new List<string>();
        if (rank < 0) return changed;
        InTransaction(() =>
        {
            foreach (var id in ids.Distinct())
            {
                var current = Scalar("SELECT state FROM messages WHERE deviceId = $d AND outgoing = 1 AND id = $id", ("$d", deviceId), ("$id", id)) as string;
                if (current == null || ChatStates.Rank(current) < 0 || ChatStates.Rank(current) >= rank) continue;
                Exec("UPDATE messages SET state = $s WHERE deviceId = $d AND outgoing = 1 AND id = $id", ("$s", state), ("$d", deviceId), ("$id", id));
                changed.Add(id);
            }
        });
        return changed;
    }

    public int UnreadCount(string deviceId)
    {
        lock (_gate)
            return (int)(long)Scalar($"SELECT COUNT(*) FROM messages WHERE deviceId = $d AND outgoing = 0 AND deleted = 0 AND state = '{ChatStates.Received}'",
                ("$d", deviceId))!;
    }

    /// <summary>Marks every incoming message of a thread read. Returns how many changed.</summary>
    public int MarkIncomingRead(string deviceId)
    {
        lock (_gate)
            return Exec($"UPDATE messages SET state = '{ChatStates.Read}', readAcked = 0 WHERE deviceId = $d AND outgoing = 0 AND state = '{ChatStates.Received}'",
                ("$d", deviceId));
    }

    /// <summary>Incoming messages the user has read but whose read ack hasn't reached the phone yet.</summary>
    public List<string> ReadAcksDue(string deviceId)
    {
        lock (_gate)
        {
            using var cmd = NewCommand();
            cmd.CommandText = $"SELECT id FROM messages WHERE deviceId = $d AND outgoing = 0 AND state = '{ChatStates.Read}' AND readAcked = 0 ORDER BY rowid";
            Bind(cmd, ("$d", deviceId));
            var ids = new List<string>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) ids.Add(r.GetString(0));
            return ids;
        }
    }

    public void MarkReadAcked(string deviceId, IEnumerable<string> ids)
    {
        InTransaction(() =>
        {
            foreach (var id in ids)
                Exec("UPDATE messages SET readAcked = 1 WHERE deviceId = $d AND outgoing = 0 AND id = $id", ("$d", deviceId), ("$id", id));
        });
    }

    /// <summary>
    /// Hides a message from the thread (this PC only). The row stays, so an incoming id is still recognised as a resend,
    /// and an outgoing one leaves the offline queue.
    /// </summary>
    public void Delete(string deviceId, long seq)
    {
        lock (_gate)
            Exec($"UPDATE messages SET deleted = 1, state = CASE WHEN outgoing = 1 AND state IN ('{ChatStates.Queued}', '{ChatStates.Sent}', '{ChatStates.PendingFile}') THEN 'deleted' ELSE state END WHERE deviceId = $d AND rowid = $seq",
                ("$d", deviceId), ("$seq", seq));
    }

    /// <summary>The newest message of each thread's device id, for picking which phone the Phone page shows.</summary>
    public Dictionary<string, long> LastActivity()
    {
        lock (_gate)
        {
            using var cmd = NewCommand();
            cmd.CommandText = "SELECT deviceId, MAX(storedAt) FROM messages GROUP BY deviceId";
            var d = new Dictionary<string, long>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) d[r.GetString(0)] = r.GetInt64(1);
            return d;
        }
    }

    private List<ChatMessage> Query(string sql, params (string, object?)[] args)
    {
        using var cmd = NewCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        var list = new List<ChatMessage>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ChatMessage
            {
                Seq = r.GetInt64(0), Id = r.GetString(1), DeviceId = r.GetString(2), Outgoing = r.GetInt64(3) != 0, Kind = r.GetString(4),
                Text = Str(r, 5), Url = Str(r, 6), Title = Str(r, 7), FileId = Str(r, 8), FileName = Str(r, 9),
                FileSize = r.IsDBNull(10) ? null : r.GetInt64(10), Mime = Str(r, 11), FilePath = Str(r, 12), Ts = r.GetInt64(13),
                State = r.GetString(14),
                Transfer = r.FieldCount > 15 && !r.IsDBNull(15)
                    ? new TransferInfo(r.GetString(15), r.GetInt64(16), r.GetInt64(17), Str(r, 18), Str(r, 19), r.IsDBNull(20) ? null : (byte[])r[20],
                        IntOrNull(r, 21), IntOrNull(r, 22), r.IsDBNull(23) ? null : r.GetInt64(23))
                    : null,
            });
        }
        return list;
    }

    private SqliteCommand NewCommand()
    {
        var cmd = _db.CreateCommand();
        cmd.Transaction = _tx;
        return cmd;
    }

    /// <summary>Runs <paramref name="work"/> in one transaction (under the lock), rolled back if it throws.</summary>
    private void InTransaction(Action work)
    {
        lock (_gate)
        {
            using var tx = _db.BeginTransaction();
            _tx = tx;
            try { work(); tx.Commit(); }
            finally { _tx = null; }
        }
    }

    private static string? Str(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private int Exec(string sql, params (string, object?)[] args)
    {
        using var cmd = NewCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        return cmd.ExecuteNonQuery();
    }

    private object? Scalar(string sql, params (string, object?)[] args)
    {
        using var cmd = NewCommand();
        cmd.CommandText = sql;
        Bind(cmd, args);
        return cmd.ExecuteScalar();
    }

    private static void Bind(SqliteCommand cmd, params (string Name, object? Value)[] args)
    {
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
    }

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void Dispose()
    {
        lock (_gate) _db.Dispose();
    }
}
