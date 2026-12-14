using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Api;

/// <summary>What a cancel did to an item: it was queued and is now done with reason <c>cancelled</c>, it already was, it is past the queue, or it does not exist.</summary>
public enum PoolCancel { Cancelled, AlreadyCancelled, NotQueued, Unknown }

/// <summary>What closing a session item did: it is now done, it already was, it is a pool item (the pool ends those), or it does not exist.</summary>
public enum PoolFinish { Done, AlreadyDone, NotSession, Unknown }

public sealed partial class SqlitePoolStore
{
    /// <summary>The reason a cancelled item carries; a caller that waits on the item reads it from <c>reason</c>.</summary>
    public const string CancelledReason = "cancelled";

    // Version 4: the caller's idempotency key and the session that ran the item; a file below it gets both once, in the transaction that raises user_version.
    private const string AddDoor = "ALTER TABLE items ADD COLUMN idempotency_key TEXT; ALTER TABLE items ADD COLUMN session TEXT;";

    // Version 5: the item's kind (null: a pool worker runs it; session: the caller's own session does).
    private const string AddKind = "ALTER TABLE items ADD COLUMN kind TEXT;";

    // The key is the caller's own, so it is scoped to the source that sent it; an item's key never changes, and a finished item still answers its key.
    private const string IdempotencyIndex = "CREATE UNIQUE INDEX IF NOT EXISTS items_idempotency ON items (source, idempotency_key) WHERE idempotency_key IS NOT NULL;";

    /// <summary>Writes one queued item, or nothing (null) when <paramref name="maxQueued"/> items already wait; the request must already be valid. A request whose
    /// <see cref="EnqueueRequest.IdempotencyKey"/> was written before answers that first item (<see cref="Enqueued.Replayed"/>) and writes nothing, even when the queue is full.</summary>
    public Task<Enqueued?> EnqueueAsync(EnqueueRequest request, int maxQueued, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync<Enqueued?>((db, tx) =>
        {
            if (request.IdempotencyKey is { } idem && Replay(db, tx, request.Source, idem) is { } first)
                return first;
            using (var queued = Command(db, tx, "SELECT COUNT(*) FROM items WHERE status = 'queued' AND kind IS NULL;"))
            {
                // The cap guards the line the starter works through; an item a caller's own session runs is not in it.
                if (request.Kind is null && Convert.ToInt64(queued.ExecuteScalar(), CultureInfo.InvariantCulture) >= maxQueued)
                    return null;
            }
            var key = "p-" + Guid.NewGuid().ToString("N");
            Command(db, tx, $"INSERT INTO items ({Columns}, idempotency_key) VALUES ($key, $source, $repo, $area, $title, $body, $priority, $pr, $at, 'queued', NULL, NULL, NULL, NULL, $issue, $size, $kind, $idem);",
                ("$key", key), ("$source", request.Source), ("$repo", request.Repository), ("$area", request.Area),
                ("$title", request.Title), ("$body", request.Body), ("$priority", request.Priority),
                ("$pr", request.PullRequest), ("$at", Stamp(now)), ("$issue", request.Issue), ("$size", request.Size), ("$kind", request.Kind), ("$idem", request.IdempotencyKey)).ExecuteNonQuery();
            using var count = Command(db, tx, "SELECT COUNT(*) FROM items WHERE repository = $repo AND area = $area AND status = 'queued' AND kind IS NULL;",
                ("$repo", request.Repository), ("$area", request.Area));
            var position = request.Kind is null ? Convert.ToInt32(count.ExecuteScalar(), CultureInfo.InvariantCulture) : 0;
            var item = new PoolItem(key, request.Source, request.Repository!, request.Area!, request.Title!, request.Body!,
                request.Priority, request.PullRequest, now, PoolStatus.Queued, null, null, null, null, request.Issue, request.Size, request.Kind);
            return new Enqueued(item, position);
        }, ct);

    /// <summary>Takes a queued item out of the line: it becomes done with reason <c>cancelled</c>. An item a worker already claimed is not stopped here, and a finished one
    /// stays as it ended; cancelling an already cancelled item answers <see cref="PoolCancel.AlreadyCancelled"/>, so a retry is safe.</summary>
    public Task<PoolCancel> CancelAsync(string key, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            using var read = Command(db, tx, "SELECT status, reason FROM items WHERE key = $key;", ("$key", key));
            using var reader = read.ExecuteReader();
            if (!reader.Read())
                return PoolCancel.Unknown;
            var status = reader.GetString(0);
            var reason = reader.IsDBNull(1) ? null : reader.GetString(1);
            reader.Close();
            if (status == "done")
                return reason == CancelledReason ? PoolCancel.AlreadyCancelled : PoolCancel.NotQueued;
            if (status != "queued")
                return PoolCancel.NotQueued;
            Command(db, tx, "UPDATE items SET status = 'done', reason = $reason, done_at = $at WHERE key = $key;",
                ("$reason", CancelledReason), ("$at", Stamp(now)), ("$key", key)).ExecuteNonQuery();
            return PoolCancel.Cancelled;
        }, ct);

    /// <summary>Closes an item a caller's own session ran: done, with the caller's reason when it gives one. A pool item is not closed here (<see cref="PoolFinish.NotSession"/>); closing a done item again answers
    /// <see cref="PoolFinish.AlreadyDone"/>, so a retry is safe.</summary>
    public Task<PoolFinish> FinishSessionAsync(string key, string? reason, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            using var read = Command(db, tx, $"SELECT {Columns} FROM items WHERE key = $key;", ("$key", key));
            if (ReadItems(read).FirstOrDefault() is not { } item)
                return PoolFinish.Unknown;
            if (item.Kind != PoolItem.SessionKind)
                return PoolFinish.NotSession;
            if (item.Status == PoolStatus.Done)
                return PoolFinish.AlreadyDone;
            Command(db, tx, "UPDATE items SET status = 'done', reason = $reason, done_at = $at WHERE key = $key;", ("$reason", reason), ("$at", Stamp(now)), ("$key", key)).ExecuteNonQuery();
            return PoolFinish.Done;
        }, ct);

    /// <summary>Records the session the caller ran the item on; false when there is no such item. Writing it again replaces it.</summary>
    public Task<bool> SetSessionAsync(string key, string session, CancellationToken ct) =>
        WriteAsync((db, tx) => Command(db, tx, "UPDATE items SET session = $session WHERE key = $key;", ("$session", session), ("$key", key)).ExecuteNonQuery() > 0, ct);

    /// <summary>The session recorded for each of the items, by key; an item with none is absent.</summary>
    public Task<IReadOnlyDictionary<string, string>> SessionsAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        Dictionary<string, string> found = [];
        if (keys.Count == 0)
            return Task.FromResult<IReadOnlyDictionary<string, string>>(found);
        using var db = Connect(connection);
        using var cmd = Command(db, null, "SELECT key, session FROM items WHERE session IS NOT NULL;");
        using var reader = cmd.ExecuteReader();
        var wanted = keys.ToHashSet(StringComparer.Ordinal);
        while (reader.Read())
            if (wanted.Contains(reader.GetString(0)))
                found[reader.GetString(0)] = reader.GetString(1);
        return Task.FromResult<IReadOnlyDictionary<string, string>>(found);
    }

    private static Enqueued? Replay(SqliteConnection db, SqliteTransaction tx, string source, string idem)
    {
        using var read = Command(db, tx, $"SELECT {Columns} FROM items WHERE source = $source AND idempotency_key = $idem;", ("$source", source), ("$idem", idem));
        if (ReadItems(read).FirstOrDefault() is not { } item)
            return null;
        using var place = Command(db, tx, """
            SELECT COUNT(*) FROM items WHERE repository = $repo AND area = $area AND status = 'queued' AND kind IS NULL AND rowid <= (SELECT rowid FROM items WHERE key = $key);
            """, ("$repo", item.Repository), ("$area", item.Area), ("$key", item.Key));
        return new Enqueued(item, item is { Status: PoolStatus.Queued, Kind: null } ? Convert.ToInt32(place.ExecuteScalar(), CultureInfo.InvariantCulture) : 0, true);
    }
}
