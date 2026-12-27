namespace Chargehand.Modules.Pool.Api;

/// <summary>How the waiter looks at one kind of wait (ADR 0106). The host supplies it; the pool holds no knowledge of GitHub, landings or sessions.</summary>
public interface IWaitProbe
{
    /// <summary>Why this probe cannot watch <paramref name="condition"/> (a kind it does not know, a key of the wrong shape), or null when it can; a wait nobody can watch is refused when declared.</summary>
    string? Problem(WaitCondition condition);

    /// <summary>How the condition ended, or null while it is still open. <paramref name="wait"/> carries the item (its repository, key) the condition belongs to.</summary>
    Task<string?> OutcomeAsync(PoolWait wait, CancellationToken ct);
}

/// <summary>The wake advice for the worker that handed an item over: resume it or start a fresh one (ADR 0106).</summary>
public sealed record WakeAdvice(bool Resume, string Why);

/// <summary>Prices the two ways to go on, from live prices and the session's own transcript. The pool fixes no threshold of its own.</summary>
public interface IWakePlanner
{
    /// <summary>Null when it cannot advise; the continuation then goes to a fresh worker, which is what the pool always does.</summary>
    Task<WakeAdvice?> AdviseAsync(string worker, CancellationToken ct);
}

/// <summary>
/// Code with no model: a worker declares what it waits on and ends its turn; the waiter watches the condition and, when it ends,
/// queues one continuation item (a small brief, the resume card in the scope) for a successor (ADR 0106).
/// </summary>
public sealed class PoolWaiter(TaskPool pool, IWaitProbe probe, IWakePlanner planner)
{
    /// <summary>Puts the worker's item to wait. A refusal means the worker must go on itself: nothing would watch the wait, or it does not hold the item.</summary>
    public async Task<PoolRefusal?> DeclareAsync(string worker, string itemKey, WaitCondition condition, ResumeCard card, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(card);
        if (probe.Problem(condition) is { } problem)
            return new PoolRefusal(422, "no_probe", problem);
        return await pool.WaitAsync(worker, itemKey, condition, card, ct).ConfigureAwait(false)
            ? null
            : new PoolRefusal(409, "not_held", "the worker does not hold this item");
    }

    /// <summary>One pass over the waiting items: each one whose condition has ended gets its continuation item, once.</summary>
    public async Task<IReadOnlyList<PoolItem>> CheckAsync(CancellationToken ct)
    {
        var waits = await pool.WaitingAsync(ct).ConfigureAwait(false);
        // One look per wait, all at once: a slow gh call holds up only its own wait.
        var outcomes = await Task.WhenAll(waits.Select(w => LookAsync(w, ct))).ConfigureAwait(false);
        var queued = new List<PoolItem>();
        for (var i = 0; i < waits.Count; i++)
        {
            if (outcomes[i] is not { } outcome)
                continue;
            var advice = await AdviseAsync(waits[i].Worker, ct).ConfigureAwait(false);
            if (await pool.ResolveWaitAsync(waits[i].Item.Key, Brief(waits[i], outcome, advice), ct).ConfigureAwait(false) is { } item)
                queued.Add(item);
        }
        return queued;
    }

    private async Task<string?> LookAsync(PoolWait wait, CancellationToken ct)
    {
        try
        {
            return await probe.OutcomeAsync(wait, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException)
        {
            return null;
        }
    }

    private async Task<WakeAdvice?> AdviseAsync(string worker, CancellationToken ct)
    {
        try
        {
            return await planner.AdviseAsync(worker, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static string Brief(PoolWait wait, string outcome, WakeAdvice? advice) =>
        $"""
        Continue "{wait.Item.Title}". It waited on {wait.Condition.Kind} {wait.Condition.Key}: {outcome}.
        The resume card in this scope says what is done and what is left.
        Wake: {(advice is null ? "no advice; start a fresh worker" : $"{(advice.Resume ? "resume the worker " + wait.Worker : "start a fresh worker")} ({advice.Why})")}
        """;
}
