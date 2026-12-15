namespace Chargehand.Modules.Pool.Api;

/// <summary>One condition the governor checks before it starts a worker (ADR 0099). The checks are the capacity.</summary>
public interface IPoolCheck
{
    /// <summary>The reason the scope's queued items carry when this check holds them.</summary>
    string Name { get; }

    /// <summary>Why the scope may not start now, or null when it may.</summary>
    Task<string?> HoldAsync(PoolScope scope, CancellationToken ct);

    /// <summary>True when the answer does not depend on the scope (a count of decisions, the host's load): a hold then covers every queued scope in one write and the tick
    /// stops, instead of asking and writing once per scope, which made a long queue a standing load.</summary>
    bool Global => false;
}

/// <summary>The owner's valve: no new worker while more than <c>max</c> decisions wait on the owner, system-wide.</summary>
/// <param name="open">Counts the open decisions; the host supplies it (the console inbox's <c>decide</c> lane).</param>
public sealed class DecisionsCheck(Func<CancellationToken, Task<int>> open, int max) : IPoolCheck
{
    public string Name => "decisions";

    public bool Global => true;

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        var count = await open(ct).ConfigureAwait(false);
        return count > max ? $"{count} decisions wait on the owner; the pool starts at {max} or fewer" : null;
    }
}

/// <summary>The host's room, read live: a worker starts only while the cores not busy, less the workers started within the load average's own window (their load has not
/// shown yet), leave a whole core free. No configured number: the machine and what already runs decide, and a long queue is started one worker at a time as room appears.</summary>
/// <param name="load">The host's busy cores: measured CPU time where the host gives it, the one-minute load average otherwise.</param>
/// <param name="cores">The cores the process may use.</param>
/// <param name="recentStarts">Workers started within the last minute, whose load the average has not caught up with.</param>
public sealed class CapacityCheck(Func<double> load, int cores, Func<CancellationToken, Task<int>> recentStarts, Func<CancellationToken, Task<int>>? liveWorkers = null) : IPoolCheck
{
    public string Name => "capacity";

    public bool Global => true;

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        // A host the pool's own workers do not load can never be lowered by the pool: hold then and the queue stalls for as long as other work runs. With none of its workers live it throttles to one instead.
        if (liveWorkers is not null && await liveWorkers(ct).ConfigureAwait(false) == 0)
            return null;
        var settling = await recentStarts(ct).ConfigureAwait(false);
        var busy = load();
        var free = cores - busy - settling;
        return free < 1
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the host has {free:0.#} of {cores} cores free ({busy:0.#} busy, {settling} worker(s) just started); the pool starts the next when one is free")
            : null;
    }
}
