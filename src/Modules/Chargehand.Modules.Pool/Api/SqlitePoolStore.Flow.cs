using System.Globalization;

namespace Chargehand.Modules.Pool.Api;

public sealed partial class SqlitePoolStore
{
    public Task<SweepFlow> SweepFlowAsync(CancellationToken ct)
    {
        using var db = Connect(connection);
        using var queued = Command(db, null, "SELECT COUNT(*) FROM items WHERE source = 'sweep' AND status = 'queued' AND kind IS NULL;");
        var waiting = Convert.ToInt32(queued.ExecuteScalar(), CultureInfo.InvariantCulture);
        using var done = Command(db, null,
            "SELECT COUNT(*), MIN(done_at) FROM items WHERE source = 'sweep' AND status = 'done' AND kind IS NULL AND done_at IS NOT NULL AND (reason IS NULL OR reason NOT IN ($cancelled, $closed));",
            ("$cancelled", CancelledReason), ("$closed", IssueClosedReason));
        using var reader = done.ExecuteReader();
        reader.Read();
        return Task.FromResult(new SweepFlow(waiting, reader.GetInt32(0), reader.IsDBNull(1) ? null : Parse(reader.GetString(1))));
    }
}
