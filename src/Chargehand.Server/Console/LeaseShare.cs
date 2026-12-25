namespace Chargehand.Server;

/// <summary>What the fair share says to one ask. <paramref name="Room"/> is null when nothing holds the session back; else the cores it may still take, 0 or less when it has its share.</summary>
internal readonly record struct ShareReading(int? Room, int Share, int Held, int Waiting);

/// <summary>The fair share of the box between the sessions that lease it. A session alone may take every core. Once another session that holds less than an equal share is refused for want of cores, a session is granted
/// no more than its own share until that other one is served or stops asking. A lease already granted is never cut: the share comes back as leases end.
/// Two sessions that each hold some cores and ask a minimum wider than their share wait for each other until one lets go: a caller that keeps a lease while it asks for another keeps the minimum at 1.</summary>
internal static class LeaseShare
{
    /// <param name="session">Who asks; an ask that names no session is outside the rule.</param>
    /// <param name="heavy">The live heavy leases that are not inside another.</param>
    /// <param name="waiting">Sessions refused for cores that still ask.</param>
    public static ShareReading For(string? session, int cpus, IReadOnlyList<AdmitLease> heavy, IReadOnlyCollection<string> waiting)
    {
        if (session is null)
            return default;
        // A landing has slots of its own, so its cores are not the session's.
        var held = heavy.Where(l => l is { Landing: false, Session: not null }).GroupBy(l => l.Session!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Sum(l => l.Cores), StringComparer.Ordinal);
        var share = Math.Max(1, cpus / held.Keys.Union(waiting, StringComparer.Ordinal).Append(session).Distinct(StringComparer.Ordinal).Count());
        var mine = held.GetValueOrDefault(session);
        // A session that waits with its share in hand holds nobody back, or two such sessions would leave free cores to no one.
        var behind = waiting.Count(w => w != session && held.GetValueOrDefault(w) < share);
        return new(behind == 0 ? null : share - mine, share, mine, behind);
    }
}
