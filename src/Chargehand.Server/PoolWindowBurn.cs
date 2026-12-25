using Chargehand.Contracts;
using Chargehand.Modules.Accounts.Api;

namespace Chargehand.Server;

/// <summary>What one pool worker costs a subscription window, measured: the share of the window used per worker-hour, and the worker-hours it was measured over.</summary>
internal readonly record struct WindowBurn(double PerWorkerHour, double WorkerHours);

/// <summary>The time one batch or pool worker ran; <paramref name="End"/> is null while it runs.</summary>
internal readonly record struct WorkSpan(DateTimeOffset Start, DateTimeOffset? End);

/// <summary>Measures <see cref="WindowBurn"/> from chargehand's own record: across the span of the readings of the window's current run (those that share the latest reset time), the
/// window's utilization rose by some amount while chargehand's batches (finished and live) ran for some number of worker-hours inside that span. Every batch counts, a retried one and one
/// a person started too: they use the same window, and on 2026-12-24 counting pool workers only read 1.95 % an hour where at most 0.47 % was used. Burn per worker-hour is the first over the
/// second. A session outside chargehand also moves the reading, and all of it is charged to these batches, so the figure is high, never low: the conservative side.</summary>
internal static class PoolWindowBurn
{
    public static WindowBurn? Measure(IReadOnlyList<(DateTimeOffset At, SubscriptionUsage Usage)> readings, Func<SubscriptionUsage, UsageWindow?> of, IReadOnlyList<WorkSpan> work, DateTimeOffset now)
    {
        var seen = readings.Select(r => (r.At, Window: of(r.Usage))).Where(r => r.Window is not null).ToList();
        if (seen.Count < 2 || seen[^1].Window!.ResetsAt is not { } resets || resets <= now)
            return null;
        var run = seen.Where(r => r.Window!.ResetsAt == resets).ToList();
        if (run.Count < 2)
            return null;
        var (from, to) = (run[0].At, run[^1].At);
        var hours = work.Sum(w => Overlap(w.Start, w.End ?? now, from, to));
        return hours > 0 ? new WindowBurn(Math.Max(0, run[^1].Window!.Utilization - run[0].Window!.Utilization) / hours, hours) : null;
    }

    private static double Overlap(DateTimeOffset start, DateTimeOffset end, DateTimeOffset from, DateTimeOffset to)
    {
        var span = (end < to ? end : to) - (start > from ? start : from);
        return span > TimeSpan.Zero ? span.TotalHours : 0;
    }
}
