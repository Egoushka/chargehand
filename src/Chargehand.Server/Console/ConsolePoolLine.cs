using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>The workers of <c>GET /v1/pool/items</c> with what their runs have published. A field nothing has measured is null, so the answer leaves it out instead of saying 0.</summary>
internal static class ConsolePoolLine
{
    // derive: the strip that draws them is about 600 px wide with 2 px ticks, so more than 300 would touch.
    private const int MaxBeats = 300;

    public static async Task<(IReadOnlyList<object> Live, IReadOnlyList<object> Finishing, IReadOnlySet<string> Carried)> WorkersAsync(TaskPool pool, IReadOnlyList<PoolItem> items, IEnumerable<RunHandle> held, CancellationToken ct)
    {
        var readings = PoolLive.Readings(held);
        var live = await pool.AllLiveWorkersAsync(ct).ConfigureAwait(false);
        // A worker whose branch is being checked holds no slot, but its items are still claimed (SqlitePoolStore.FreeSlotAsync).
        var claimed = items.Where(i => i is { Status: PoolStatus.Claimed, Worker: not null }).CountBy(i => i.Worker!).ToDictionary(StringComparer.Ordinal);
        var finishing = (await pool.WorkersAsync(ct).ConfigureAwait(false))
            .Where(w => w is { ReleasedAt: not null, Reason: SqlitePoolStore.VerifyingReason } && claimed.ContainsKey(w.Id))
            .Select(w => new PoolLiveWorker(w.Id, w.Scope, w.Tokens, w.StartedAt, claimed[w.Id])).ToList();
        return ([.. live.Select(w => Row(w, readings))], [.. finishing.Select(w => Row(w, readings))], live.Concat(finishing).Select(w => w.Id).ToHashSet(StringComparer.Ordinal));
    }

    public static object Row(PoolOtherRun r) => new
    {
        id = r.RunId,
        run_id = r.RunId,
        kind = r.Kind,
        task_id = r.TaskId,
        repository = r.Repository,
        title = r.Title is { } title ? Redaction.Scrub(title) : null,
        retry_of = r.RetryOf,
        parent_run_id = r.ParentRunId,
        tokens = r.Reading?.Tokens,
        turns = r.Reading?.Progress?.Turns,
        stage = r.Reading?.Progress?.Stage,
        phase = r.Reading?.Phase,
        model = r.Reading?.Model,
        usd_estimate = r.Reading?.Progress?.UsdEstimate,
        usd_estimate_partial = r.Reading?.Progress?.UsdEstimatePartial,
        last_at = r.Reading?.LastAt,
        beats = r.Reading is { Beats.Count: > 0 } reading ? reading.Beats.TakeLast(MaxBeats) : null,
        pr_url = r.Reading?.PrUrl,
        started_at = r.StartedAt,
        items = r.Tasks,
    };

    private static object Row(PoolLiveWorker w, IReadOnlyDictionary<string, PoolRunReading> readings)
    {
        var run = readings.GetValueOrDefault(w.Id);
        return new
        {
            id = w.Id,
            repository = w.Scope.Repository,
            area = w.Scope.Area,
            run_id = run?.RunId,
            tokens = PoolLive.Tokens(w, readings),
            turns = run?.Progress?.Turns,
            stage = run?.Progress?.Stage,
            phase = run?.Phase,
            model = run?.Model,
            usd_estimate = run?.Progress?.UsdEstimate,
            usd_estimate_partial = run?.Progress?.UsdEstimatePartial,
            last_at = run?.LastAt,
            beats = run is { Beats.Count: > 0 } ? run.Beats.TakeLast(MaxBeats) : null,
            pr_url = run?.PrUrl,
            started_at = w.StartedAt,
            items = w.Items,
        };
    }
}
