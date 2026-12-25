using System.Globalization;
using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>The pool's subscription throttle: how many subscription workers may run is worked out from the forecast's headroom at the moment a worker would start, so it follows the
/// account instead of a configured count. For each window the log reports, the headroom is what is left of it (1 minus utilization) and a worker is expected to spend, until the window
/// resets, its burn per worker-hour (<see cref="PoolWindowBurn"/>, measured from chargehand's own batches against the readings) times the hours left. The window allows
/// <c>floor(headroom / that)</c> workers; the tightest window decides. A worker starts while fewer than that are live, and the next waits for one to end.
/// Conservative: the burn charges the whole account's movement to chargehand's batches, and a worker is assumed to run to the reset when most end sooner, so the allowed number errs low.
/// With nothing measured yet (no worker-hours inside the readings) the burn is unknown, and the answer is to grow one worker at a time while the forecast does not close the window (each
/// new worker is the measurement) and to stop growing when it does. Items of the read, research and classify kinds route to free models, spend nothing and are never held here.
/// Deadlock rule: the forecast cannot fall by itself, because it is fed by every session on the account and only the pool's own end of work lowers its rate. So when the headroom
/// allows no worker, one subscription worker still starts if nothing is live and no free-model item is queued to start instead; a free-model item that can start does so first, and
/// holds the subscription ones. Nothing here is a fixed number: readings, workers, items and the clock decide.</summary>
/// <param name="readings">The call log's subscription readings, oldest first.</param>
/// <param name="workers">Every worker of the pool, finished and live.</param>
/// <param name="routesFree">Whether the scope's queued items all run on free models.</param>
/// <param name="freeItemWaiting">Whether any scope that could start holds only free-model items.</param>
/// <param name="batches">When each chargehand batch since a moment ran, for the burn; null or none: the pool's workers stand in.</param>
/// <summary>The limiting window in numbers. <paramref name="Window"/> is the provider's window name (<c>five_hour</c> or <c>seven_day</c>), <paramref name="Headroom"/> the fraction of it left,
/// <paramref name="Allowed"/> the subscription workers it allows until it resets and <paramref name="Live"/> those running. A subscription is a share of a window, not dollars: there is no dollar figure here.</summary>
internal sealed record WindowReading(string Window, double Headroom, DateTimeOffset ResetsAt, double HoursLeft, long Allowed, int Live, double? BurnPerWorkerHour);

internal sealed class PoolWindowCheck(
    Func<CancellationToken, Task<IReadOnlyList<(DateTimeOffset At, SubscriptionUsage Usage)>>> readings,
    Func<CancellationToken, Task<IReadOnlyList<PoolWorker>>> workers,
    Func<PoolScope, CancellationToken, Task<bool>> routesFree,
    Func<CancellationToken, Task<bool>> freeItemWaiting,
    TimeProvider clock,
    Func<DateTimeOffset, CancellationToken, Task<IReadOnlyList<WorkSpan>>>? batches = null) : IPoolCheck
{
    private sealed record Limit(UsageWindowForecast Window, double Headroom, double HoursLeft, WindowBurn? Burn, long Allowed);

    public string Name => "window";

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        if (await routesFree(scope, ct).ConfigureAwait(false))
            return null;
        if (await TightAsync(ct).ConfigureAwait(false) is not { } now)
            return null;
        var (tight, live) = now;
        if (live < tight.Allowed)
            return null;
        if (live == 0)
        {
            if (!await freeItemWaiting(ct).ConfigureAwait(false))
                return null;
            return Reason(tight, live) + "; a free-model item starts first, so no subscription worker starts";
        }
        return Reason(tight, live) + "; the next subscription worker waits for one to end";
    }

    /// <summary>The window that limits the account now, as numbers, for a reader of the queue; null when the log has no reading to forecast from. Reads what <see cref="HoldAsync"/> reads and decides nothing.</summary>
    public async Task<WindowReading?> ReadAsync(CancellationToken ct) =>
        await TightAsync(ct).ConfigureAwait(false) is { } r
            ? new WindowReading(r.Tight.Window.Window, r.Tight.Headroom, r.Tight.Window.ResetsAt, r.Tight.HoursLeft, r.Tight.Allowed, r.Live, r.Tight.Burn?.PerWorkerHour)
            : null;

    private async Task<(Limit Tight, int Live)?> TightAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var history = await readings(ct).ConfigureAwait(false);
        if (UsageForecasts.Of(history, now) is not { } forecast)
            return null;
        var all = await workers(ct).ConfigureAwait(false);
        var live = all.Count(w => w.ReleasedAt is null);
        IReadOnlyList<WorkSpan> work = batches is null ? [] : await batches(now - UsageForecasts.SevenDayLength, ct).ConfigureAwait(false);
        if (work.Count == 0)
            work = [.. all.Select(w => new WorkSpan(w.StartedAt, w.ReleasedAt))];
        var tight = new (UsageWindowForecast? Window, Func<SubscriptionUsage, UsageWindow?> Of)[] { (forecast.FiveHour, u => u.FiveHour), (forecast.SevenDay, u => u.SevenDay) }
            .Where(w => w.Window is not null)
            .Select(w => Limited(w.Window!, PoolWindowBurn.Measure(history, w.Of, work, now), live, now))
            .MinBy(l => l.Allowed)!;
        return (tight, live);
    }

    private static Limit Limited(UsageWindowForecast window, WindowBurn? burn, int live, DateTimeOffset now)
    {
        var headroom = Math.Max(0, 1 - window.Utilization);
        var hoursLeft = Math.Max(0, (window.ResetsAt - now).TotalHours);
        if (burn is not { } b)
            return new Limit(window, headroom, hoursLeft, null, window.ClosesAt is null ? live + 1L : live);
        var perWorker = b.PerWorkerHour * hoursLeft;
        var allowed = perWorker <= 0 ? int.MaxValue : Math.Floor(headroom / perWorker);
        return new Limit(window, headroom, hoursLeft, burn, (long)Math.Min(allowed, int.MaxValue));
    }

    private static string Reason(Limit l, int live)
    {
        var burn = l.Burn is { } b
            ? string.Create(CultureInfo.InvariantCulture, $"a worker burns {b.PerWorkerHour * 100:0.##}% of it per hour (measured over {b.WorkerHours:0.#} worker-hours)")
            : "no worker-hours are measured yet";
        return string.Create(CultureInfo.InvariantCulture,
            $"the subscription's {l.Window.Window} window has {l.Headroom * 100:0.#}% left for {l.HoursLeft:0.#} h until it resets at {l.Window.ResetsAt:yyyy-MM-dd HH:mm}Z; {burn}; "
            + $"it allows {l.Allowed} worker(s), {live} live");
    }
}
