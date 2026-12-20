namespace Chargehand.Modules.Pool.Api;

/// <summary>Why a run-now did not start a worker, or the worker it started.</summary>
public enum PoolRunNow
{
    Started,
    NoQueuedItems,
    WorkerLive,
    Refused,
}

/// <summary>The outcome of one run-now: what happened, and the starter's own words when it refused.</summary>
public sealed record PoolRunNowResult(PoolRunNow Outcome, string? Worker, string? Detail);

public sealed partial class TaskPool
{
    public Task<PoolControl> ControlAsync(CancellationToken ct) => store.ControlAsync(ct);

    public Task<PoolControl> SetControlAsync(bool? paused, bool setRation, int? ration, string who, CancellationToken ct) =>
        store.SetControlAsync(paused, setRation, ration, who, time.GetUtcNow(), ct);

    public Task<IReadOnlyList<PoolControlChange>> ControlLogAsync(int limit, CancellationToken ct) => store.ControlLogAsync(limit, ct);

    public Task<IReadOnlyList<PoolScope>> HeldScopesAsync(CancellationToken ct) => store.HeldScopesAsync(ct);

    public Task<bool> HoldScopeAsync(PoolScope scope, string who, CancellationToken ct) => store.HoldScopeAsync(scope, who, time.GetUtcNow(), ct);

    public Task<bool> ReleaseScopeAsync(PoolScope scope, string who, CancellationToken ct) => store.ReleaseScopeAsync(scope, who, time.GetUtcNow(), ct);

    public Task<int> SetScopePriorityAsync(PoolScope scope, int priority, string who, CancellationToken ct) =>
        store.SetScopePriorityAsync(scope, priority, who, time.GetUtcNow(), ct);

    public Task<bool> SetItemPriorityAsync(string key, int priority, string who, CancellationToken ct) =>
        store.SetItemPriorityAsync(key, priority, who, time.GetUtcNow(), ct);

    /// <summary>Starts the scope's worker now, past every check (pause, ration, capacity, the window forecast) and past an owner hold, which it lifts. Only the starter's own refusal
    /// stands (an account's dollar cap, a checkout it cannot read), and a repository that already has a live worker.</summary>
    public async Task<PoolRunNowResult> RunNowAsync(PoolScope scope, string who, CancellationToken ct)
    {
        if (!await store.HasQueuedAsync(scope, ct).ConfigureAwait(false))
            return new PoolRunNowResult(PoolRunNow.NoQueuedItems, null, null);
        await store.ReleaseScopeAsync(scope, who, time.GetUtcNow(), ct).ConfigureAwait(false);
        try
        {
            var tick = await StartAsync(scope, ct).ConfigureAwait(false);
            return tick.Worker is { } worker
                ? new PoolRunNowResult(PoolRunNow.Started, worker, null)
                : new PoolRunNowResult(PoolRunNow.Refused, null, tick.Detail);
        }
        catch (InvalidOperationException)
        {
            return new PoolRunNowResult(PoolRunNow.WorkerLive, null, "the repository already has a live worker");
        }
    }
}
