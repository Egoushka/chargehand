namespace Chargehand.Modules.Pool.Api;

public sealed partial class SqlitePoolStore
{
    /// <summary>Scopes with queued items and no live worker, ordered for a tick that may only start one: work the owner filed through the tool first, then a fix on an open
    /// pull request, then priority raised by age (<see cref="AgePoints"/>: one point per hour its oldest item has waited), so an old low-priority item eventually overtakes a
    /// newer higher-priority one and nothing starves, then the oldest item, then insertion order.</summary>
    public Task<IReadOnlyList<PoolScope>> StartableAsync(DateTimeOffset now, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, """
            SELECT i.repository, i.area, MAX(i.source = 'enqueue'), MAX(i.pull_request IS NOT NULL), MAX(i.priority), MIN(i.enqueued_at), MIN(i.rowid)
            FROM items i
            WHERE i.status = 'queued' AND NOT EXISTS (
                SELECT 1 FROM workers w WHERE w.repository = i.repository AND w.area = i.area AND w.released_at IS NULL)
            GROUP BY i.repository, i.area;
            """);
        using var reader = cmd.ExecuteReader();
        var rows = new List<(PoolScope Scope, bool OwnerWaited, bool HasPr, int Priority, DateTimeOffset Oldest, long Rowid)>();
        while (reader.Read())
            rows.Add((new PoolScope(reader.GetString(0), reader.GetString(1)), reader.GetInt64(2) != 0, reader.GetInt64(3) != 0, reader.GetInt32(4), Parse(reader.GetString(5)), reader.GetInt64(6)));
        IReadOnlyList<PoolScope> scopes = [.. rows
            .OrderByDescending(r => r.OwnerWaited)
            .ThenByDescending(r => r.HasPr)
            .ThenByDescending(r => r.Priority + AgePoints(now - r.Oldest))
            .ThenBy(r => r.Oldest)
            .ThenBy(r => r.Rowid)
            .Select(r => r.Scope)];
        return Task.FromResult(scopes);
    }

    /// <summary>One priority point per hour an item has waited: however small the priority gap, enough age always closes it, so nothing starves.</summary>
    internal static double AgePoints(TimeSpan waited) => waited.TotalHours;
}
