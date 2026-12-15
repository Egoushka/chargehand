namespace Chargehand.Modules.Pool.Api;

/// <summary>A title that more than one queued item of the group carries.</summary>
public sealed record TriageDuplicate(string Title, int Count);

/// <summary>The queued items of one repository's area, counted, with the age of the oldest and the titles that repeat.</summary>
public sealed record TriageGroup(string Repository, string Area, int Count, DateTimeOffset Oldest, TimeSpan OldestAge, IReadOnlyList<TriageDuplicate> Duplicates);

/// <summary>How many queued items a hold has marked, by the name of the check that holds them (the store writes the check's name on the item).</summary>
public sealed record TriageHold(string Check, int Count);

/// <summary>The queue read for sorting out by hand: grouped, aged, and with what holds it.</summary>
public sealed record TriageReport(int Queued, IReadOnlyList<TriageGroup> Groups, IReadOnlyList<TriageHold> Holds);

public static class PoolTriage
{
    /// <summary>Groups the queued items by repository and area. An area that ends in a number (<c>issue-412</c>) is the stem (<c>issue</c>): the sweep gives each issue its own area, and a
    /// group per issue would be the queue again. No count or age is cut off; every queued item is in one group.</summary>
    public static TriageReport Build(IReadOnlyList<PoolItem> items, DateTimeOffset now)
    {
        var queued = items.Where(i => i is { Status: PoolStatus.Queued, Kind: null }).ToList();
        var groups = queued
            .GroupBy(i => (i.Repository, Area: Stem(i.Area)))
            .Select(g =>
            {
                var oldest = g.Min(i => i.EnqueuedAt);
                var duplicates = g.GroupBy(i => i.Title.Trim(), StringComparer.OrdinalIgnoreCase)
                    .Where(t => t.Count() > 1)
                    .Select(t => new TriageDuplicate(t.Key, t.Count()))
                    .OrderByDescending(d => d.Count).ThenBy(d => d.Title, StringComparer.Ordinal)
                    .ToList();
                return new TriageGroup(g.Key.Repository, g.Key.Area, g.Count(), oldest, now - oldest, duplicates);
            })
            .OrderByDescending(g => g.Count).ThenBy(g => g.Repository, StringComparer.Ordinal).ThenBy(g => g.Area, StringComparer.Ordinal)
            .ToList();
        var holds = queued.Where(i => !string.IsNullOrEmpty(i.Reason))
            .GroupBy(i => i.Reason!, StringComparer.Ordinal)
            .Select(g => new TriageHold(g.Key, g.Count()))
            .OrderByDescending(h => h.Count).ThenBy(h => h.Check, StringComparer.Ordinal)
            .ToList();
        return new TriageReport(queued.Count, groups, holds);
    }

    internal static string Stem(string area)
    {
        var dash = area.LastIndexOf('-');
        return dash > 0 && dash < area.Length - 1 && area.AsSpan(dash + 1).IndexOfAnyExceptInRange('0', '9') < 0 ? area[..dash] : area;
    }
}
