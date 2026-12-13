namespace Chargehand.Modules.Ledger.Api;

/// <summary>Where the refresh stands: how long to wait before the next fetch, and when and how far apart the price changes were seen.</summary>
public sealed record PriceRefreshState(TimeSpan Wait, DateTimeOffset? LastChangeAt, TimeSpan? ChangeGap);

/// <summary>
/// When to fetch the datasheet next, derived from what was seen, with no fixed interval (ADR 0110, amendment). The source sends no cache
/// headers, so the rhythm comes from the data: it starts at the time one fetch took and doubles while nothing changes, until it reaches the gap
/// between the last two changes; after a change it is that gap. A source that changes daily is fetched about daily, one that changes monthly
/// about monthly.
/// </summary>
public static class PriceRefreshSchedule
{
    public static PriceRefreshState Next(PriceRefreshState? previous, bool changed, DateTimeOffset now, TimeSpan fetchTook)
    {
        var floor = fetchTook > TimeSpan.Zero ? fetchTook : TimeSpan.FromTicks(1);
        if (previous is null)
            return new PriceRefreshState(floor, changed ? now : null, null);
        if (changed)
        {
            var gap = previous.LastChangeAt is { } last && now > last ? now - last : previous.ChangeGap;
            // A source that flips between two answers reports a change on every fetch; the wait never falls below half what it was, so that cannot become a loop.
            var settled = gap is { } g && g > floor ? g : floor;
            return new PriceRefreshState(settled < previous.Wait / 2 ? previous.Wait / 2 : settled, now, gap);
        }
        var doubled = previous.Wait * 2;
        var wait = previous.ChangeGap is { } known && known < doubled ? known : doubled;
        return previous with { Wait = wait > floor ? wait : floor };
    }
}
