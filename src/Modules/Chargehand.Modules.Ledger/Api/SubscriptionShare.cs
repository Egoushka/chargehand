using Chargehand.Contracts;

namespace Chargehand.Modules.Ledger.Api;

/// <summary>Pure arithmetic over subscription usage-window readings (ADR 0098, 0100), shared by an account's daily cap and any read that
/// breaks the same share down further (by model, by day): how many points of one window a set of readings used.</summary>
public static class SubscriptionShare
{
    /// <summary>Points of a window used across <paramref name="readings"/>: per distinct reset, the last reading minus the first (the first
    /// reset) or minus 0 (a later one began at 0); the resets add. Null when none of the readings carry <paramref name="window"/>.</summary>
    public static decimal? UsedPoints(IReadOnlyList<SubscriptionReading> readings, Func<SubscriptionUsage, UsageWindow?> window)
    {
        var seen = readings.Select(r => (r.At, W: window(r.Usage))).Where(r => r.W is not null).OrderBy(r => r.At).ToList();
        if (seen.Count == 0)
            return null;
        var groups = seen.GroupBy(r => r.W!.ResetsAt).OrderBy(g => g.First().At).ToList();
        var total = 0d;
        for (var i = 0; i < groups.Count; i++)
        {
            var last = groups[i].Last().W!.Utilization;
            total += i == 0 ? last - groups[i].First().W!.Utilization : last;
        }
        return (decimal)Math.Max(0, total * 100);
    }
}
