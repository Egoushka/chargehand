namespace Chargehand.Modules.Pool.Api;

public sealed partial class SqlitePoolStore
{
    /// <summary>The reason of a worker whose slot was freed once its branch was pushed: its items stay claimed until verification ends them.</summary>
    public const string VerifyingReason = "verifying";

    /// <summary>Workers that still hold a slot, or no longer hold one but still hold claimed items: a restart must give those back too.</summary>
    private const string OpenOrVerifying = "WHERE released_at IS NULL OR (reason = 'verifying' AND EXISTS (SELECT 1 FROM items i WHERE i.worker = workers.id AND i.status = 'claimed'))";

    /// <summary>Frees the worker's slot without ending its items: the model work is over (its branch is pushed), what is left is chargehand's own verification, which holds CPU room but no model slot.
    /// The scope may start a successor and other scopes see one live worker fewer; the items stay claimed until <see cref="DoneAsync"/> or <see cref="ReleaseAsync"/>.</summary>
    public Task<bool> FreeSlotAsync(string worker, DateTimeOffset now, CancellationToken ct) =>
        WriteAsync((db, tx) =>
        {
            using var cmd = Command(db, tx, "UPDATE workers SET released_at = $at, reason = $reason WHERE id = $id AND released_at IS NULL;",
                ("$at", Stamp(now)), ("$reason", VerifyingReason), ("$id", worker));
            return cmd.ExecuteNonQuery() > 0;
        }, ct);
}
