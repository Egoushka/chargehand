using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Automation;

/// <summary>How many more items one sweep may add to the pool: the pool's own pace sets the line's length. A sweep adds items only while the queued sweep items are fewer than the pool
/// finishes in one sweep interval, so a pool that finishes little is not handed more than it can drain before the next sweep looks again. With nothing finished yet there is no pace to
/// read, and every open item is admitted; the same when the schedule has no interval (a manual-only sweep).</summary>
public static class SweepAdmission
{
    public const int Unlimited = int.MaxValue;

    /// <summary>The mean gap between the schedule's slots over its own cycle of days; null when the schedule has fewer than two slots in that cycle.</summary>
    public static TimeSpan? Interval(SweepSettings settings, DateTimeOffset now)
    {
        var end = now.AddDays(7);
        var slots = new List<DateTimeOffset>();
        for (var next = SweepSchedule.NextAfter(settings, now); next is { } slot && slot <= end; next = SweepSchedule.NextAfter(settings, slot))
            slots.Add(slot);
        return slots.Count < 2 ? null : (slots[^1] - slots[0]) / (slots.Count - 1);
    }

    /// <summary>The finished count per interval, from the first finish to now (the span is never shorter than one interval, so a short history is not stretched into a high rate), rounded up
    /// so a pool that finishes anything keeps one slot open.</summary>
    public static int Room(SweepFlow flow, TimeSpan? interval, DateTimeOffset now)
    {
        if (interval is not { } every || flow.FirstFinished is not { } first || flow.Finished == 0)
            return Unlimited;
        var span = now - first > every ? now - first : every;
        var capacity = (int)Math.Ceiling(flow.Finished * (every / span));
        return Math.Max(0, capacity - flow.Queued);
    }
}
