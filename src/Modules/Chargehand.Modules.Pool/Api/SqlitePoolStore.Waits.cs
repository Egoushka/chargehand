namespace Chargehand.Modules.Pool.Api;

public sealed partial class SqlitePoolStore
{
    /// <summary>Added in store version 3 (ADR 0106); a table of its own, so no column of an older file changes.</summary>
    private const string WaitsSchema = """
        CREATE TABLE IF NOT EXISTS waits (
            item_key TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            wait_key TEXT NOT NULL,
            worker TEXT NOT NULL,
            waited_at TEXT NOT NULL);

        """;

    /// <summary>Moves a claimed item to waiting on <paramref name="condition"/> and writes the scope's resume card; false when the worker does not hold the item.</summary>
    public Task<bool> WaitAsync(string worker, string itemKey, WaitCondition condition, ResumeCard card, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            using var scopeRead = Command(db, tx, "SELECT repository, area FROM items WHERE key = $key AND worker = $worker AND status = 'claimed';",
                ("$key", itemKey), ("$worker", worker));
            using var reader = scopeRead.ExecuteReader();
            if (!reader.Read())
                return false;
            var scope = new PoolScope(reader.GetString(0), reader.GetString(1));
            reader.Close();
            Command(db, tx, "UPDATE items SET status = 'waiting', worker = NULL, reason = 'waiting' WHERE key = $key;", ("$key", itemKey)).ExecuteNonQuery();
            var at = Stamp(now);
            Command(db, tx, "INSERT OR REPLACE INTO waits (item_key, kind, wait_key, worker, waited_at) VALUES ($key, $kind, $wait, $worker, $at);",
                ("$key", itemKey), ("$kind", condition.Kind), ("$wait", condition.Key), ("$worker", worker), ("$at", at)).ExecuteNonQuery();
            Command(db, tx, """
                INSERT INTO cards (repository, area, worker, done_note, left_note, stopped_note, written_at)
                VALUES ($repo, $area, $worker, $done, $left, $stopped, $at);
                """, ("$repo", scope.Repository), ("$area", scope.Area), ("$worker", worker),
                ("$done", card.Done), ("$left", card.Left), ("$stopped", card.Stopped), ("$at", at)).ExecuteNonQuery();
            return true;
        }, now, ct);

    /// <summary>The items still waiting, oldest first.</summary>
    public Task<IReadOnlyList<PoolWait>> WaitingAsync(CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, $"SELECT {Columns} FROM items WHERE status = 'waiting' ORDER BY enqueued_at, rowid;");
        var items = ReadItems(cmd);
        var waits = new List<PoolWait>();
        foreach (var item in items)
        {
            using var read = Command(db, null, "SELECT kind, wait_key, worker, waited_at FROM waits WHERE item_key = $key;", ("$key", item.Key));
            using var reader = read.ExecuteReader();
            if (reader.Read())
                waits.Add(new PoolWait(item, new WaitCondition(reader.GetString(0), reader.GetString(1)), reader.GetString(2), Parse(reader.GetString(3))));
        }
        return Task.FromResult<IReadOnlyList<PoolWait>>(waits);
    }

    /// <summary>Ends a wait: the waiting item is done and one continuation item is queued in its scope. Null when the item is not waiting, so a second resolution enqueues nothing.</summary>
    public Task<PoolItem?> ResolveWaitAsync(string itemKey, string brief, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync<PoolItem?>((db, tx) =>
        {
            using var read = Command(db, tx, $"SELECT {Columns} FROM items WHERE key = $key AND status = 'waiting';", ("$key", itemKey));
            var found = ReadItems(read);
            if (found.Count == 0)
                return null;
            var waiting = found[0];
            var at = Stamp(now);
            Command(db, tx, "UPDATE items SET status = 'done', reason = 'waited', done_at = $at WHERE key = $key AND status = 'waiting';", ("$at", at), ("$key", itemKey)).ExecuteNonQuery();
            Command(db, tx, "DELETE FROM waits WHERE item_key = $key;", ("$key", itemKey)).ExecuteNonQuery();
            var key = "p-" + Guid.NewGuid().ToString("N");
            var title = "Continue: " + waiting.Title;
            Command(db, tx, $"INSERT INTO items ({Columns}) VALUES ($key, 'continuation', $repo, $area, $title, $body, $priority, $pr, $at, 'queued', NULL, NULL, NULL, NULL, $issue, $size, NULL);",
                ("$key", key), ("$repo", waiting.Repository), ("$area", waiting.Area), ("$title", title), ("$body", brief),
                ("$priority", waiting.Priority), ("$pr", waiting.PullRequest), ("$at", at), ("$issue", waiting.Issue), ("$size", waiting.Size)).ExecuteNonQuery();
            ContinueJob(db, tx, itemKey, key, now);
            return new PoolItem(key, "continuation", waiting.Repository, waiting.Area, title, brief, waiting.Priority, waiting.PullRequest, now,
                PoolStatus.Queued, null, null, null, null, waiting.Issue, waiting.Size);
        }, now, ct);
}
