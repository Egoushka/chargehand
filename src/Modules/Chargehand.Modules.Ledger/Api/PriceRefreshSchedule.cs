namespace Chargehand.Modules.Ledger.Api;

/// <summary>
/// Where the refresh stands. <paramref name="Wait"/> is the rhythm the data set; <paramref name="Failures"/> counts the fetches in a row that failed
/// (each doubles the delay, the rhythm stays); <paramref name="LastFetchAt"/> is the last good fetch; <paramref name="BodyBytes"/> is the size of the last good body.
/// </summary>
public sealed record PriceRefreshState(TimeSpan Wait, DateTimeOffset? LastChangeAt, TimeSpan? ChangeGap, DateTimeOffset? LastFetchAt = null, int Failures = 0, long? BodyBytes = null);

/// <summary>
/// When to fetch the datasheet next, derived from what was seen, with no interval of its own (ADR 0110, amendment). The source sends no cache
/// headers, so the rhythm comes from the data: it starts at the time one fetch took and doubles while nothing changes, and once a change has been
/// caught it settles at the interval that caught it (a gap longer than the wait the schedule had asked for is downtime, so it counts as that wait).
/// A failed fetch leaves the rhythm alone and doubles the delay before the next try, so a source that is down is neither hammered nor given up on.
/// The only bound is the longest wait the platform's timers take.
/// </summary>
public static class PriceRefreshSchedule
{
    /// <summary>The longest single wait a timer accepts (a platform limit): longer waits are taken in slices, and no delay is computed beyond it.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(uint.MaxValue - 1d);

    /// <summary>The time to wait after the last fetch, failed or not: the rhythm, doubled once per failure in a row.</summary>
    public static TimeSpan Delay(PriceRefreshState state)
    {
        var delay = state.Wait;
        for (var i = 0; i < state.Failures && delay < Limit; i++)
            delay = delay > Limit / 2 ? Limit : delay * 2;
        return delay < Limit ? delay : Limit;
    }

    /// <summary>
    /// How long a fetch may run before it counts as failed: twice the delay just waited (that delay is never shorter than the last fetch took, and each failure
    /// doubles it, so a slow source is given more time every try). The first fetch has nothing to be measured by: only the platform limit bounds it.
    /// </summary>
    public static TimeSpan Timeout(PriceRefreshState? state)
    {
        if (state is null)
            return Limit;
        var delay = Delay(state);
        return delay > Limit / 2 ? Limit : delay * 2;
    }

    /// <summary>The state after a fetch that was read and applied; <paramref name="changed"/> says whether it changed any price.</summary>
    public static PriceRefreshState Next(PriceRefreshState? previous, bool changed, DateTimeOffset now, TimeSpan fetchTook)
    {
        var floor = fetchTook > TimeSpan.Zero ? fetchTook : TimeSpan.FromTicks(1);
        if (previous is null)
            return new PriceRefreshState(floor, changed ? now : null, null, now);
        if (changed)
        {
            var gap = previous.LastFetchAt is { } last && now > last ? (now - last < previous.Wait ? now - last : previous.Wait) : previous.ChangeGap;
            var settled = gap is { } g && g > floor ? g : floor;
            return previous with { Wait = settled < previous.Wait / 2 ? previous.Wait / 2 : settled, LastChangeAt = now, ChangeGap = gap, LastFetchAt = now, Failures = 0 };
        }
        var doubled = previous.Wait > Limit / 2 ? Limit : previous.Wait * 2;
        var wait = previous.ChangeGap is { } known && known < doubled ? known : doubled;
        return previous with { Wait = wait > floor ? wait : floor, LastFetchAt = now, Failures = 0 };
    }

    /// <summary>The state after a fetch that failed (or could not be read): the rhythm is kept and the next delay doubles.</summary>
    public static PriceRefreshState Failed(PriceRefreshState? previous, TimeSpan fetchTook)
    {
        var floor = fetchTook > TimeSpan.Zero ? fetchTook : TimeSpan.FromTicks(1);
        return previous is null ? new PriceRefreshState(floor, null, null, null, 1) : previous with { Failures = previous.Failures + 1 };
    }
}
