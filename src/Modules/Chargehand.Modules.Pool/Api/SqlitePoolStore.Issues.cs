using System.Globalization;

namespace Chargehand.Modules.Pool.Api;

public sealed partial class SqlitePoolStore
{
    // Version 2: a v1 file gets the columns once, in the same transaction that raises user_version.
    private const string AddIssueAndSize = "ALTER TABLE items ADD COLUMN issue INTEGER; ALTER TABLE items ADD COLUMN size TEXT;";

    public Task<bool> HasOpenItemAsync(string repository, int issue, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, "SELECT COUNT(*) FROM items WHERE repository = $repo AND issue = $issue AND status <> 'done';",
            ("$repo", repository), ("$issue", issue));
        return Task.FromResult(Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0);
    }

    public const string IssueClosedReason = "issue closed";

    /// <summary>Takes the scope's queued items whose issue is not among <paramref name="open"/> out of the line (done, reason <see cref="IssueClosedReason"/>) and returns how many
    /// it took: an item for an issue that closed since it was queued has nothing left to do, and a session for it would only find that out.</summary>
    public Task<int> CloseStaleIssuesAsync(PoolScope scope, IReadOnlySet<int> open, DateTimeOffset now, CancellationToken ct) =>
        CloseQueuedAsync("repository = $repo AND area = $area", [("$repo", scope.Repository), ("$area", scope.Area)], open, now, ct);

    /// <summary>The same for every queued item the sweep put in the repository's line, whatever its area: the scope check never runs for an item that waits behind the window, so the
    /// sweep that sees the issue closed is the one to retire it.</summary>
    public Task<int> CloseStaleSweepItemsAsync(string repository, IReadOnlySet<int> open, DateTimeOffset now, CancellationToken ct) =>
        CloseQueuedAsync("repository = $repo AND source = 'sweep'", [("$repo", repository)], open, now, ct);

    private Task<int> CloseQueuedAsync(string where, (string Name, object? Value)[] parameters, IReadOnlySet<int> open, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            var keys = new List<string>();
            using (var read = Command(db, tx, $"SELECT key, issue FROM items WHERE {where} AND status = 'queued' AND kind IS NULL AND issue IS NOT NULL;", parameters))
            using (var reader = read.ExecuteReader())
            {
                while (reader.Read())
                    if (!open.Contains(reader.GetInt32(1)))
                        keys.Add(reader.GetString(0));
            }
            foreach (var key in keys)
                Command(db, tx, "UPDATE items SET status = 'done', reason = $reason, done_at = $at WHERE key = $key;",
                    ("$reason", IssueClosedReason), ("$at", Stamp(now)), ("$key", key)).ExecuteNonQuery();
            return keys.Count;
        }, ct);
}
