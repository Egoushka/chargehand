namespace Chargehand.Modules.Pool.Api;

/// <summary>What one governor tick did: started a worker for a scope, held it with a reason, or found nothing to start.</summary>
/// <param name="Scope">The scope the tick looked at; null when nothing was startable.</param>
/// <param name="Worker">The started worker; null when nothing started.</param>
/// <param name="Reason"><c>empty</c>, a check's name, or <c>starter</c>; null when a worker started.</param>
/// <param name="Detail">The check's or the starter's text.</param>
/// <param name="Stops">The hold is one no scope escapes (a global check), so the tick tries no other scope.</param>
public sealed record PoolTick(PoolScope? Scope, string? Worker, string? Reason, string? Detail = null, bool Stops = false);

/// <summary>The items a worker receives next, or why it receives none (<c>ceiling</c>, <c>released</c>).</summary>
public sealed record PoolNext(IReadOnlyList<PoolItem> Items, string? Reason);

/// <summary>The written item, or the refusal with its stable code.</summary>
public sealed record EnqueueResult(Enqueued? Item, PoolRefusal? Refusal);

/// <summary>The pool's one entry point: producers enqueue, the governor ticks, workers ask for more and release (ADR 0099).</summary>
public sealed partial class TaskPool(SqlitePoolStore store, TaskPoolSettings settings, IReadOnlyList<IPoolCheck> checks, IPoolStarter starter, TimeProvider time, IPoolSweep? sweep = null)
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
        // Before any scope is tried, so a scope held by a check still loses its obsolete items; a sweep error is the tick's error, as a store error is.
        if (sweep is not null)
            await sweep.RunAsync(ct).ConfigureAwait(false);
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
            Remember(scope, tick);
            if (tick.Worker is not null)
                return tick;
            first ??= tick;
            if (tick.Stops)
                break;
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
            if (check.Global)
                await store.HoldAllAsync(check.Name, ct).ConfigureAwait(false);
            else
                await store.HoldAsync(scope, check.Name, ct).ConfigureAwait(false);
            return new PoolTick(scope, null, check.Name, detail, check.Global);
        }
        PoolTick tick;
        try
        {
            tick = await StartAsync(scope, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException && (e is not OperationCanceledException || !ct.IsCancellationRequested))
        {
            // The repository is in the words: a starter that throws says nothing about any other repository, so two broken checkouts never read as one cause
            // that is no scope's and never stop the tick before the healthy scopes behind them.
            tick = new PoolTick(scope, null, "starter", $"the starter failed for {scope.Repository}: {e.GetType().Name}");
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

    /// <summary>Claims the next batch of queued items of the worker's scope (up to <see cref="TaskPoolSettings.MaxBatchBytes"/>), unless the worker is past its token ceiling or released.</summary>
    public async Task<PoolNext> NextAsync(string worker, CancellationToken ct)
    {
        var live = await store.WorkerAsync(worker, ct).ConfigureAwait(false);
        if (live is null || live.ReleasedAt is not null)
            return new PoolNext([], "released");
        if (live.Tokens > settings.WorkerTokens)
            return new PoolNext([], "ceiling");
        return new PoolNext(await store.ClaimAsync(worker, settings.MaxBatchBytes, time.GetUtcNow(), ct).ConfigureAwait(false), null);
    }

    /// <summary>Records the worker's total token use so far.</summary>
    public Task ReportAsync(string worker, long tokens, CancellationToken ct) => store.ReportAsync(worker, tokens, ct);

    /// <summary>Ends the worker: items it still holds go back to the queue; a card marks a ceiling end and goes to the successor.</summary>
    public Task<bool> ReleaseAsync(string worker, ResumeCard? card, CancellationToken ct) =>
        store.ReleaseAsync(worker, card, card is null ? "done" : "ceiling", time.GetUtcNow(), ct);

    /// <summary>Frees the worker's slot once its branch is pushed: verification is chargehand's own work, not model work, so it holds no slot. The worker's items stay claimed until they are done.</summary>
    public Task<bool> FreeSlotAsync(string worker, CancellationToken ct) => store.FreeSlotAsync(worker, time.GetUtcNow(), ct);

    /// <summary>Marks items done, with a reason when they ended without completing.</summary>
    public Task DoneAsync(IReadOnlyList<string> keys, string? reason, CancellationToken ct) => store.DoneAsync(keys, reason, time.GetUtcNow(), ct);

    /// <summary>Ends a worker's part of the items its run carried: those it still holds are done, and one it put to wait, or that another worker holds now, is left as it is.</summary>
    public Task EndAsync(string worker, IReadOnlyList<string> keys, string? reason, CancellationToken ct) => store.EndAsync(worker, keys, reason, time.GetUtcNow(), ct);

    /// <summary>Closes an item the caller's own session ran (<see cref="PoolItem.SessionKind"/>).</summary>
    public Task<PoolFinish> FinishSessionAsync(string key, string? reason, CancellationToken ct) => store.FinishSessionAsync(key, reason, time.GetUtcNow(), ct);

    /// <summary>On start: claims whose worker is not in <paramref name="live"/> go back to the queue with reason <c>lost</c>.</summary>
    public Task<int> ReleaseLostAsync(IReadOnlySet<string> live, CancellationToken ct) => store.ReleaseLostAsync(live, time.GetUtcNow(), ct);

    public Task<IReadOnlyList<PoolItem>> ItemsAsync(PoolScope? scope, CancellationToken ct) => store.ItemsAsync(scope, ct);

    public Task<IReadOnlyList<PoolWorker>> WorkersAsync(CancellationToken ct) => store.WorkersAsync(ct);

    /// <summary>Every open item and the items finished since <paramref name="doneSince"/>, in enqueue order; no cap.</summary>
    public Task<IReadOnlyList<PoolItem>> OpenAndDoneSinceAsync(DateTimeOffset doneSince, CancellationToken ct) => store.OpenAndDoneSinceAsync(doneSince, ct);

    /// <summary>One item by key in any state, or null.</summary>
    public Task<PoolItem?> ItemAsync(string key, CancellationToken ct) => store.ItemAsync(key, ct);

    /// <summary>Takes a queued item out of the line (cancelled, with <paramref name="reason"/>); see <see cref="SqlitePoolStore.CancelAsync"/>.</summary>
    public Task<PoolCancelResult> CancelAsync(string key, string reason, CancellationToken ct) => store.CancelAsync(key, reason, time.GetUtcNow(), ct);

    /// <summary>The items cancelled since <paramref name="since"/> with their reasons, newest <paramref name="limit"/> kept, oldest first.</summary>
    public Task<IReadOnlyList<PoolRetiredRow>> RetiredSinceAsync(DateTimeOffset since, int limit, CancellationToken ct) => store.RetiredSinceAsync(since, limit, ct);

    /// <summary>Records the session an item ran on; false when there is no such item.</summary>
    public Task<bool> SetSessionAsync(string key, string session, CancellationToken ct) => store.SetSessionAsync(key, session, time.GetUtcNow(), ct);

    /// <summary>The recorded session of each of the items, by key.</summary>
    public Task<IReadOnlyDictionary<string, string>> SessionsAsync(IReadOnlyCollection<string> keys, CancellationToken ct) => store.SessionsAsync(keys, ct);

    /// <summary>The item's place among its scope's queued items (1 = next); 0 when it is not queued.</summary>
    public async Task<int> PositionAsync(PoolItem item, CancellationToken ct) => item.Status == PoolStatus.Queued ? await store.PositionAsync(item, ct).ConfigureAwait(false) : 0;

    /// <summary>The pool's clock, so a read says what "today" is the way the writes stamp it.</summary>
    public DateTimeOffset Now => time.GetUtcNow();

    /// <summary>The unreleased workers with the count of items each holds; no cap.</summary>
    public Task<IReadOnlyList<PoolLiveWorker>> AllLiveWorkersAsync(CancellationToken ct) => store.LiveWorkersAsync(int.MaxValue, ct);

    /// <summary>The first queued items, without bodies.</summary>
    public Task<IReadOnlyList<PoolQueuedRow>> QueuedAsync(int limit, CancellationToken ct) => store.QueuedAsync(limit, ct);

    /// <summary>The newest items finished since a time, oldest first, without bodies.</summary>
    public Task<IReadOnlyList<PoolDoneRow>> DoneSinceAsync(DateTimeOffset since, int limit, CancellationToken ct) => store.DoneSinceAsync(since, limit, ct);

    /// <summary>The unreleased workers with the count of items each holds.</summary>
    public Task<IReadOnlyList<PoolLiveWorker>> LiveWorkersAsync(int limit, CancellationToken ct) => store.LiveWorkersAsync(limit, ct);

    /// <summary>The scopes that may start, in the order the governor takes them.</summary>
    public Task<IReadOnlyList<PoolScope>> StartableAsync(CancellationToken ct) => store.StartableAsync(ct);

    /// <summary>The queued sweep items and the sweep items finished so far; see <see cref="SweepFlow"/>.</summary>
    public Task<SweepFlow> SweepFlowAsync(CancellationToken ct) => store.SweepFlowAsync(ct);

    /// <summary>Whether a queued or claimed item already works on the issue.</summary>
    public Task<bool> HasOpenItemAsync(string repository, int issue, CancellationToken ct) => store.HasOpenItemAsync(repository, issue, ct);

    public Task<PoolWorker?> WorkerAsync(string worker, CancellationToken ct) => store.WorkerAsync(worker, ct);

    public Task<ResumeCard?> CardAsync(PoolScope scope, CancellationToken ct) => store.CardAsync(scope, ct);

    /// <summary>The worker ends its turn on <paramref name="condition"/>: its item waits, the card is written, no model is kept (ADR 0106). False when the worker does not hold the item.</summary>
    public Task<bool> WaitAsync(string worker, string itemKey, WaitCondition condition, ResumeCard card, CancellationToken ct) =>
        store.WaitAsync(worker, itemKey, condition, card, time.GetUtcNow(), ct);

    public Task<IReadOnlyList<PoolWait>> WaitingAsync(CancellationToken ct) => store.WaitingAsync(ct);

    /// <summary>Ends one wait and queues its continuation item; null when the item is not waiting (already resolved).</summary>
    public Task<PoolItem?> ResolveWaitAsync(string itemKey, string brief, CancellationToken ct) =>
        store.ResolveWaitAsync(itemKey, brief, time.GetUtcNow(), ct);
}
