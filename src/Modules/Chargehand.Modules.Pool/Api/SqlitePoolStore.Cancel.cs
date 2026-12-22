using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Api;

/// <summary>What a cancel did to an item: it was queued and is now cancelled, it already was, it is past the queue, or it does not exist.</summary>
public enum PoolCancel { Cancelled, AlreadyCancelled, NotQueued, Unknown }

/// <summary>The outcome of a cancel and, for an item a worker holds, that worker (so the refusal can name it).</summary>
public sealed record PoolCancelResult(PoolCancel Outcome, string? Worker = null);

/// <summary>A queued item a worker never started and the issue it is for, as the sweep reads it.</summary>
/// <param name="NeverStarted">No worker ever claimed it, it continues no earlier item and it is not tied to a pull request: a pull request that closes its issue was then written by someone else.</param>
public sealed record PoolSweepRow(string Key, string Repository, int Issue, bool NeverStarted);

public sealed partial class SqlitePoolStore
{
    /// <summary>The reason a cancel carries when the caller gives none.</summary>
    public const string CancelledReason = "cancelled";

    public const string BuiltElsewhereReason = "built elsewhere";

    /// <summary>Takes a queued item out of the line: it becomes <see cref="PoolStatus.Cancelled"/> with <paramref name="reason"/> and the time. A claimed or waiting item is not stopped
    /// (the result names its worker) and a finished one stays as it ended; cancelling a cancelled item answers <see cref="PoolCancel.AlreadyCancelled"/>, so a retry is safe.</summary>
    public Task<PoolCancelResult> CancelAsync(string key, string reason, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            string status;
            string? held;
            string? was;
            using (var read = Command(db, tx, "SELECT status, reason, worker FROM items WHERE key = $key;", ("$key", key)))
            using (var reader = read.ExecuteReader())
            {
                if (!reader.Read())
                    return new PoolCancelResult(PoolCancel.Unknown);
                status = reader.GetString(0);
                was = reader.IsDBNull(1) ? null : reader.GetString(1);
                held = reader.IsDBNull(2) ? null : reader.GetString(2);
            }
            // A file written before 'cancelled' was a status ended the item as done with this reason.
            if (status == "cancelled" || (status == "done" && was == CancelledReason))
                return new PoolCancelResult(PoolCancel.AlreadyCancelled);
            if (status != "queued")
                return new PoolCancelResult(PoolCancel.NotQueued, held);
            Command(db, tx, "UPDATE items SET status = 'cancelled', reason = $reason, done_at = $at WHERE key = $key;",
                ("$reason", reason), ("$at", Stamp(now)), ("$key", key)).ExecuteNonQuery();
            return new PoolCancelResult(PoolCancel.Cancelled);
        }, now, ct);

    /// <summary>Every queued item a worker could run that is for an issue, whichever scope holds it.</summary>
    public Task<IReadOnlyList<PoolSweepRow>> SweepRowsAsync(CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, """
            SELECT key, repository, issue, claims = 0 AND source <> 'continuation' AND pull_request IS NULL FROM items
            WHERE status = 'queued' AND kind IS NULL AND issue IS NOT NULL ORDER BY enqueued_at, rowid;
            """);
        using var reader = cmd.ExecuteReader();
        var rows = new List<PoolSweepRow>();
        while (reader.Read())
            rows.Add(new PoolSweepRow(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetInt64(3) != 0));
        return Task.FromResult<IReadOnlyList<PoolSweepRow>>(rows);
    }

    /// <summary>Cancels each key with its own reason, only while it is still queued (a worker may have claimed it since the sweep read it); returns how many it took.</summary>
    public Task<int> RetireAsync(IReadOnlyList<(string Key, string Reason)> retire, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            var taken = 0;
            foreach (var (key, reason) in retire)
                taken += Command(db, tx, "UPDATE items SET status = 'cancelled', reason = $reason, done_at = $at WHERE key = $key AND status = 'queued';",
                    ("$reason", reason), ("$at", Stamp(now)), ("$key", key)).ExecuteNonQuery();
            return taken;
        }, now, ct);

    /// <summary>The newest <paramref name="limit"/> items cancelled at or after <paramref name="since"/>, oldest first, with the reason; no body is read.</summary>
    public Task<IReadOnlyList<PoolRetiredRow>> RetiredSinceAsync(DateTimeOffset since, int limit, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, """
            SELECT key, repository, area, title, reason, done_at FROM items
            WHERE status = 'cancelled' AND done_at >= $since ORDER BY done_at DESC, rowid DESC LIMIT $limit;
            """, ("$since", Stamp(since)), ("$limit", limit));
        using var reader = cmd.ExecuteReader();
        var rows = new List<PoolRetiredRow>();
        while (reader.Read())
            rows.Add(new PoolRetiredRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), Parse(reader.GetString(5))));
        rows.Reverse();
        return Task.FromResult<IReadOnlyList<PoolRetiredRow>>(rows);
    }
}
