using System.Collections.Concurrent;

namespace Chargehand.Modules.Pool.Api;

/// <summary>Why a scope did not start at its last try, in the words of the check or the starter that held it.</summary>
/// <param name="Every">The hold is the pool's, not the scope's: no other scope was tried after it.</param>
public sealed record PoolHold(PoolScope Scope, string Check, string Detail, bool Every, DateTimeOffset At);

public sealed partial class TaskPool
{
    private readonly ConcurrentDictionary<PoolScope, PoolHold> _holds = new();

    /// <summary>The last hold of each scope tried since this process started, for reading only: no check looks at it. A scope that started a worker since has none.</summary>
    public IReadOnlyCollection<PoolHold> Holds => [.. _holds.Values];

    private void Remember(PoolScope scope, PoolTick tick)
    {
        if (tick.Worker is not null)
            _holds.TryRemove(scope, out _);
        else if (tick is { Reason: { } check, Detail: { Length: > 0 } detail })
            _holds[scope] = new PoolHold(scope, check, detail, tick.Stops, time.GetUtcNow());
    }

    public Task<IReadOnlyDictionary<string, PoolItemLinks>> LinksAsync(DateTimeOffset doneSince, CancellationToken ct) => store.LinksAsync(doneSince, ct);
}
