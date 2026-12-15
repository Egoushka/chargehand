using System.Globalization;

namespace Chargehand.Modules.Pool.Api;

public sealed partial class SqlitePoolStore
{
    /// <summary>Every item not finished or withdrawn, plus the items finished or withdrawn at or after <paramref name="doneSince"/>, in enqueue order; the caller picks the window, so nothing here is capped.</summary>
    public Task<IReadOnlyList<PoolItem>> OpenAndDoneSinceAsync(DateTimeOffset doneSince, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, $"SELECT {Columns} FROM items WHERE status NOT IN ('done', 'cancelled') OR done_at >= $since ORDER BY enqueued_at, rowid;", ("$since", Stamp(doneSince)));
        return Task.FromResult<IReadOnlyList<PoolItem>>(ReadItems(cmd));
    }

    /// <summary>One item by its key, in any state, or null when the store has none.</summary>
    public Task<PoolItem?> ItemAsync(string key, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, $"SELECT {Columns} FROM items WHERE key = $key;", ("$key", key));
        return Task.FromResult(ReadItems(cmd).FirstOrDefault());
    }

    /// <summary>The queued items of one scope ahead of or at <paramref name="item"/>, counted the way the enqueue answer counts its place (1 = next).</summary>
    public Task<int> PositionAsync(PoolItem item, CancellationToken ct)
    {
        using var db = Connect(connection);
        using var cmd = Command(db, null, """
            SELECT COUNT(*) FROM items WHERE repository = $repo AND area = $area AND status = 'queued'
            AND (enqueued_at < $at OR (enqueued_at = $at AND rowid <= (SELECT rowid FROM items WHERE key = $key)));
            """, ("$repo", item.Repository), ("$area", item.Area), ("$at", Stamp(item.EnqueuedAt)), ("$key", item.Key));
        return Task.FromResult(Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
    }
}
