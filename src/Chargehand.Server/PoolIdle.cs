using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>Why the pool is not starting what is queued, said from live facts: the item holds the check wrote, the window's numbers, the workers running and the scope that starts next.</summary>
/// <param name="Reason"><c>empty</c> (nothing queued), <c>window</c> (the subscription window holds the next scope), the name of another check that holds queued items, <c>scope busy</c> (every queued scope already has its worker) or <c>none</c> (nothing holds: the next tick starts it).</param>
/// <param name="Running">The live workers: scope and age.</param>
/// <param name="Next">The scope the governor takes next and the highest priority among its queued items; null when no scope may start.</param>
/// <param name="Window">The limiting window in numbers; null when the log has no reading.</param>
internal sealed record PoolIdle(string Reason, IReadOnlyList<PoolIdleWorker> Running, PoolIdleNext? Next, WindowReading? Window, string? Why)
{
    public static async Task<PoolIdle> BuildAsync(PoolWindowCheck window, IReadOnlyList<PoolItem> items, IReadOnlyList<PoolLiveWorker> live, IReadOnlyList<PoolScope> startable,
        IReadOnlyList<TriageHold> holds, DateTimeOffset now, CancellationToken ct)
    {
        var running = live.Select(w => new PoolIdleWorker(w.Scope, now - w.StartedAt)).ToList();
        var queued = items.Where(i => i.Status == PoolStatus.Queued && i.Kind is null).ToList();
        PoolIdleNext? next = startable.Count == 0 ? null : new(startable[0], queued.Where(i => i.Repository == startable[0].Repository && i.Area == startable[0].Area).Select(i => i.Priority).DefaultIfEmpty(0).Max());
        var reading = await window.ReadAsync(ct).ConfigureAwait(false);
        var why = await window.HoldAsync(next?.Scope ?? new PoolScope("", ""), ct).ConfigureAwait(false);
        var reason = queued.Count == 0 ? "empty"
            : why is not null ? window.Name
            : holds.OrderByDescending(h => h.Count).FirstOrDefault()?.Check
              ?? (next is null ? "scope busy" : "none");
        return new PoolIdle(reason, running, next, reading, why);
    }
}

internal sealed record PoolIdleWorker(PoolScope Scope, TimeSpan Age);

internal sealed record PoolIdleNext(PoolScope Scope, int Priority);
