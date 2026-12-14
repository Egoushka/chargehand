using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Api;

/// <summary>One finished run that went through a pool, newest first. Tokens and costs are null where the run did not record them: never guessed.</summary>
/// <param name="OpusUsd">The same tokens at the Opus list rate (the price table's <c>opus</c> row); null when the tokens or the price are not recorded.</param>
/// <param name="AvoidedUsd">What a free pool saved against <paramref name="OpusUsd"/>; null for a paid run.</param>
public sealed record PoolRunRow(string RunId, string Title, string Preset, string Model, string Pool, bool Paid, DateTimeOffset At, long? TokensIn, long? TokensOut, decimal? CostUsd,
    decimal? OpusUsd, decimal? AvoidedUsd, string? Why);

/// <summary>One hour of the free-share line: the runs the pools served and how many of them a free pool took.</summary>
public sealed record FreeShareHour(DateTimeOffset At, int Free, int Total);

public sealed record FreeShare(int Free, int Total, IReadOnlyList<FreeShareHour> Hourly);

/// <summary>A pool's lane of the river: its runs per bucket across the span.</summary>
public sealed record RiverLane(string Pool, bool Paid, IReadOnlyList<int> Runs);

/// <summary>A run that moved from one pool to another inside itself: the first pool refused it.</summary>
public sealed record RiverNotch(DateTimeOffset At, string Run, string From, string To, string Why);

/// <summary><paramref name="StepSeconds"/> is the width of a bucket, cut from the span so the river always has about 48.</summary>
public sealed record River(DateTimeOffset From, DateTimeOffset To, int StepSeconds, IReadOnlyList<RiverLane> Lanes, IReadOnlyList<RiverNotch> Notches);

/// <summary><c>ledger/v1</c>: what the pools did over a span, per run, per hour and per pool lane (ADR 0095); the one reader behind the wheelhouse Pools tab.</summary>
public sealed record LedgerReport(string ContractVersion, DateTimeOffset GeneratedAt, DateTimeOffset From, DateTimeOffset To, IReadOnlyList<PoolRunRow> Rows, FreeShare FreeShare, River River,
    int Unrouted);

/// <summary>Builds the ledger from the run log: pure, the same runs, settings and prices give the same report.</summary>
public static class LedgerReportBuilder
{
    public const string Contract = "ledger/v1";

    public static LedgerReport Build(RunLogData data, PoolsSettings? pools, IPriceTable prices, DateTimeOffset from, DateTimeOffset to, DateTimeOffset now)
    {
        var kinds = (pools?.Order ?? []).ToDictionary(p => p.Name, p => p.Kind, StringComparer.Ordinal);
        bool Free(string pool) => kinds.TryGetValue(pool, out var kind) && kind == PoolKinds.Free;
        var finished = data.Runs.GroupBy(r => r.RunId).Select(g => g.Last()).Where(r => r.Finished >= from && r.Finished <= to).ToList();
        var routed = finished.Where(r => Last(r) is not null).OrderByDescending(r => r.Finished).ToList();
        var rows = routed.Select(r => Row(r, Last(r)!, Free, prices)).ToList();

        var step = TimeSpan.FromSeconds(Math.Max(60, Math.Ceiling((to - from).TotalSeconds / 48)));
        var buckets = Math.Max(1, (int)Math.Ceiling((to - from) / step));
        var lanes = new Dictionary<string, (bool Paid, int[] Runs)>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!lanes.TryGetValue(row.Pool, out var lane))
                lanes[row.Pool] = lane = (row.Paid, new int[buckets]);
            lane.Runs[Math.Min(buckets - 1, (int)((row.At - from) / step))]++;
        }
        var notches = routed.SelectMany(r => Notches(r)).ToList();
        var river = new River(from, to, (int)step.TotalSeconds,
            [.. lanes.OrderBy(l => l.Value.Paid).ThenBy(l => l.Key, StringComparer.Ordinal).Select(l => new RiverLane(l.Key, l.Value.Paid, l.Value.Runs))], notches);
        return new(Contract, now, from, to, rows, ShareOf(rows, from, to), river, finished.Count - routed.Count);
    }

    private static RunRoute? Last(RunRecord run) => run.Routes is { Count: > 0 } routes ? routes[^1] : run.Route;

    private static PoolRunRow Row(RunRecord run, RunRoute route, Func<string, bool> free, IPriceTable prices)
    {
        var usage = run.Result.Usage;
        var recorded = usage.Input + usage.Output + usage.CacheRead + usage.CacheWrite > 0;
        var paid = !free(route.Pool);
        var opus = recorded ? prices.PriceUsd("opus", new TokenCounts(usage.Input, usage.Output, 0, usage.CacheRead, usage.CacheWrite)) : null;
        var title = run.Result.Name ?? run.Spec?.Goal?.Split('\n', 2)[0] ?? run.Preset;
        return new(run.RunId, title, run.Preset, route.Model, route.Pool, paid, run.Finished, recorded ? usage.Input + usage.CacheRead + usage.CacheWrite : null, recorded ? usage.Output : null,
            route.Usd ?? usage.Usd, opus, paid ? null : opus, run.FreeFirst);
    }

    private static IEnumerable<RiverNotch> Notches(RunRecord run)
    {
        if (run.Routes is not { Count: > 1 } routes)
            yield break;
        for (var i = 1; i < routes.Count; i++)
            if (routes[i].Pool != routes[i - 1].Pool)
                yield return new(run.Finished, run.RunId, routes[i - 1].Pool, routes[i].Pool, "the pool refused the call");
    }

    private static FreeShare ShareOf(IReadOnlyList<PoolRunRow> rows, DateTimeOffset from, DateTimeOffset to)
    {
        var hours = Math.Max(1, (int)Math.Ceiling((to - from).TotalHours));
        var free = new int[hours];
        var total = new int[hours];
        foreach (var row in rows)
        {
            var at = Math.Min(hours - 1, (int)(row.At - from).TotalHours);
            total[at]++;
            if (!row.Paid)
                free[at]++;
        }
        return new(free.Sum(), total.Sum(), [.. Enumerable.Range(0, hours).Select(i => new FreeShareHour(from.AddHours(i), free[i], total[i]))]);
    }
}
