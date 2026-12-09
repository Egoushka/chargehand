namespace Chargehand.Modules.Pool.Api;

/// <summary>What one governor tick did: started a worker for a scope, held it with a reason, or found nothing to start.</summary>
/// <param name="Scope">The scope the tick looked at; null when nothing was startable.</param>
/// <param name="Worker">The started worker; null when nothing started.</param>
/// <param name="Reason"><c>empty</c>, a check's name, or <c>starter</c>; null when a worker started.</param>
/// <param name="Detail">The check's or the starter's text.</param>
public sealed record PoolTick(PoolScope? Scope, string? Worker, string? Reason, string? Detail = null);

/// <summary>The items a worker receives next, or why it receives none (<c>ceiling</c>, <c>released</c>).</summary>
public sealed record PoolNext(IReadOnlyList<PoolItem> Items, string? Reason);

/// <summary>The written item, or the refusal with its stable code.</summary>
public sealed record EnqueueResult(Enqueued? Item, PoolRefusal? Refusal);

/// <summary>The pool's one entry point: producers enqueue, the governor ticks, workers ask for more and release (ADR 0099).</summary>
public sealed class TaskPool(SqlitePoolStore store, TaskPoolSettings settings, IReadOnlyList<IPoolCheck> checks, IPoolStarter starter, TimeProvider time)
{
    /// <summary>Validates and writes one item, unless <see cref="TaskPoolSettings.MaxQueued"/> items already wait; never starts work.</summary>
    public async Task<EnqueueResult> EnqueueAsync(EnqueueRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Validate() is { } refusal)
            return new EnqueueResult(null, refusal);
        if (await store.EnqueueAsync(request, settings.MaxQueued, time.GetUtcNow(), ct).ConfigureAwait(false) is not { } item)
            return new EnqueueResult(null, new PoolRefusal(429, "full", $"the queue holds {settings.MaxQueued} items; enqueue again once workers have taken some"));
        return new EnqueueResult(item, null);
    }

    /// <summary>One governor step: scopes are tried in order until one starts a worker. A scope a check or the starter holds carries the reason and the next one is
    /// tried, so one scope that cannot start never stalls the rest. When none starts, the first scope's hold is returned. A starter that gives a second scope of a repository the very words it gave
    /// the first is refusing the repository (its checkout, its configuration), and the rest of that repository's scopes stay queued, untried, until the next tick; one that gives them to a scope of
    /// another repository is refusing for a cause that is no scope's (the account's daily cap, a halted server), and the scopes still behind are left untried too. Each scope tried costs a fetch,
    /// a claim and an admission read of the run log, so retrying them all every tick made a standing queue a standing load.</summary>
    public async Task<PoolTick> TickAsync(CancellationToken ct)
    {
        var scopes = await store.StartableAsync(ct).ConfigureAwait(false);
        if (scopes.Count == 0)
            return new PoolTick(null, null, "empty");
        PoolTick? first = null;
        Dictionary<string, string> refusedBy = [];
        HashSet<string> refusedRepositories = [];
        foreach (var scope in scopes)
        {
            if (refusedRepositories.Contains(scope.Repository))
                continue;
            var tick = await TryAsync(scope, ct).ConfigureAwait(false);
            if (tick.Worker is not null)
                return tick;
            first ??= tick;
            if (tick is not { Reason: "starter", Detail: { } detail })
                continue;
            if (!refusedBy.TryAdd(detail, scope.Repository))
            {
                if (refusedBy[detail] != scope.Repository)
                    break;
                refusedRepositories.Add(scope.Repository);
            }
        }
        return first!;
    }

    private async Task<PoolTick> TryAsync(PoolScope scope, CancellationToken ct)
    {
        foreach (var check in checks)
        {
            string? detail;
            try
            {
                detail = await check.HoldAsync(scope, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
            {
                // A check that cannot answer holds: starting without it would skip the capacity it guards.
                detail = $"the check failed: {e.GetType().Name}";
            }
            if (detail is null)
                continue;
            await store.HoldAsync(scope, check.Name, ct).ConfigureAwait(false);
            return new PoolTick(scope, null, check.Name, detail);
        }
        PoolTick tick;
        try
        {
            tick = await StartAsync(scope, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            tick = new PoolTick(scope, null, "starter", $"the starter failed: {e.GetType().Name}");
        }
        if (tick.Worker is null)
            await store.HoldAsync(scope, "starter", ct).ConfigureAwait(false);
        return tick;
    }

    private async Task<PoolTick> StartAsync(PoolScope scope, CancellationToken ct)
    {
        var worker = "w-" + Guid.NewGuid().ToString("N");
        var claim = await store.StartWorkerAsync(scope, worker, settings.MaxBatchBytes, time.GetUtcNow(), ct).ConfigureAwait(false);
        string? refusal;
        try
        {
            refusal = await starter.StartAsync(new PoolStartRequest(scope, worker, claim.Items, claim.Card), ct).ConfigureAwait(false);
        }
        catch
        {
            await store.ReleaseAsync(worker, null, "starter", time.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        if (refusal is null)
            return new PoolTick(scope, worker, null);
        await store.ReleaseAsync(worker, null, "starter", time.GetUtcNow(), CancellationToken.None).ConfigureAwait(false);
        return new PoolTick(scope, null, "starter", refusal);
    }

    /// <summary>Claims the next batch of queued items of the worker's scope (up to <see cref="TaskPoolSettings.MaxBatchBytes"/>), unless the worker is past its token
    /// ceiling, released, or carrying the context no longer pays (<see cref="ShouldCarryAsync"/>; ADR 0099 addendum, 2026-12-09) — the hard ceiling still wins first.</summary>
    public async Task<PoolNext> NextAsync(string worker, CancellationToken ct)
    {
        var live = await store.WorkerAsync(worker, ct).ConfigureAwait(false);
        if (live is null || live.ReleasedAt is not null)
            return new PoolNext([], "released");
        if (live.Tokens > settings.WorkerTokens)
            return new PoolNext([], "ceiling");
        if (!await ShouldCarryAsync(live, ct).ConfigureAwait(false))
            return new PoolNext([], "carrying");
        return new PoolNext(await store.ClaimAsync(worker, settings.MaxBatchBytes, time.GetUtcNow(), ct).ConfigureAwait(false), null);
    }

    /// <summary>Whether the worker should keep its scope's next queued item rather than hand it to a fresh successor (ADR 0099 addendum, 2026-12-09): keep while
    /// <c>(C - B - R) x T x cache-read price &lt; (B + R) x cache-write price</c>, every term median over the pool's own recent records. True (keep) when either
    /// price is not configured, the worker has not reported a model yet, there is nothing queued to decide about, or a term has no history yet: an unmeasured
    /// pool never ends a batch it cannot justify ending.</summary>
    private async Task<bool> ShouldCarryAsync(PoolWorker live, CancellationToken ct)
    {
        if (settings.CacheReadUsdPerMillionTokens is not { } readPrice || settings.CacheWriteUsdPerMillionTokens is not { } writePrice || live.Model is not { } model)
            return true;
        if (await store.PeekAsync(live.Scope, ct).ConfigureAwait(false) is not { } next)
            return true;
        var econ = await store.EconomicsAsync(live.Scope, model, next.Size, settings.EconomicsSamples, ct).ConfigureAwait(false);
        if (econ is not { FirstLoadTokens: { } b, ScopeReadTokens: { } r, Turns: { } t })
            return true;
        var continuing = (decimal)(live.Tokens - b - r) * (decimal)t * readPrice / 1_000_000m;
        var switching = (decimal)(b + r) * writePrice / 1_000_000m;
        return continuing < switching;
    }

    /// <summary>Records the worker's total token use so far.</summary>
    public Task ReportAsync(string worker, long tokens, CancellationToken ct) => store.ReportAsync(worker, tokens, ct);

    /// <summary>Records the <c>provider/model</c> id a worker ran on, once it is known: the batch-continuation check needs it for <c>B</c>.</summary>
    public Task ReportModelAsync(string worker, string model, CancellationToken ct) => store.ReportModelAsync(worker, model, ct);

    /// <summary>Records one item the worker finished: tokens it read before its first edit on the item, and the turns it took (ADR 0099 addendum, 2026-12-09).</summary>
    public Task ReportItemAsync(string worker, string itemKey, long readTokens, int turns, CancellationToken ct) =>
        store.ReportItemAsync(worker, itemKey, readTokens, turns, time.GetUtcNow(), ct);

    /// <summary>Ends the worker: items it still holds go back to the queue with <paramref name="reason"/> (<c>done</c> without a card, <c>ceiling</c> or <c>carrying</c>
    /// with one, unless given); a card goes to the successor.</summary>
    public Task<bool> ReleaseAsync(string worker, ResumeCard? card, CancellationToken ct, string? reason = null) =>
        store.ReleaseAsync(worker, card, reason ?? (card is null ? "done" : "ceiling"), time.GetUtcNow(), ct);

    /// <summary>Marks items done, with a reason when they ended without completing.</summary>
    public Task DoneAsync(IReadOnlyList<string> keys, string? reason, CancellationToken ct) => store.DoneAsync(keys, reason, time.GetUtcNow(), ct);

    /// <summary>On start: claims whose worker is not in <paramref name="live"/> go back to the queue with reason <c>lost</c>.</summary>
    public Task<int> ReleaseLostAsync(IReadOnlySet<string> live, CancellationToken ct) => store.ReleaseLostAsync(live, time.GetUtcNow(), ct);

    public Task<IReadOnlyList<PoolItem>> ItemsAsync(PoolScope? scope, CancellationToken ct) => store.ItemsAsync(scope, ct);

    public Task<IReadOnlyList<PoolWorker>> WorkersAsync(CancellationToken ct) => store.WorkersAsync(ct);

    /// <summary>The first queued items, without bodies.</summary>
    public Task<IReadOnlyList<PoolQueuedRow>> QueuedAsync(int limit, CancellationToken ct) => store.QueuedAsync(limit, ct);

    /// <summary>The newest items finished since a time, oldest first, without bodies.</summary>
    public Task<IReadOnlyList<PoolDoneRow>> DoneSinceAsync(DateTimeOffset since, int limit, CancellationToken ct) => store.DoneSinceAsync(since, limit, ct);

    /// <summary>The unreleased workers with the count of items each holds.</summary>
    public Task<IReadOnlyList<PoolLiveWorker>> LiveWorkersAsync(int limit, CancellationToken ct) => store.LiveWorkersAsync(limit, ct);

    /// <summary>Whether a queued or claimed item already works on the issue.</summary>
    public Task<bool> HasOpenItemAsync(string repository, int issue, CancellationToken ct) => store.HasOpenItemAsync(repository, issue, ct);

    public Task<PoolWorker?> WorkerAsync(string worker, CancellationToken ct) => store.WorkerAsync(worker, ct);

    public Task<ResumeCard?> CardAsync(PoolScope scope, CancellationToken ct) => store.CardAsync(scope, ct);
}
