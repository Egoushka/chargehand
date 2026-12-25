using Chargehand.Contracts;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>What a live pool worker has done so far, from the events of the run that carries it: a worker's id is the task id of its run. The pool's own count is written once, when the run ends.</summary>
internal static class PoolLive
{
    /// <summary>The newest <c>session_progress</c> with numbers of each task in the held batches, by task id. A task with no reading yet is absent.</summary>
    public static IReadOnlyDictionary<string, RunStatus> Readings(IEnumerable<RunHandle> held)
    {
        var found = new Dictionary<string, RunStatus>(StringComparer.Ordinal);
        foreach (var e in held.Where(r => r.IsBatch).SelectMany(r => r.History))
        {
            if (e is { Event: RunEventKind.SessionProgress, TaskId: { } task, Tokens: not null })
                found[task] = e;
        }
        return found;
    }

    /// <summary>Every token the worker's model has processed so far, cache reads and writes included; null when nothing measured them, which is not zero.
    /// Input plus output alone would mislead: Claude Code reports a message's output only when the session ends (190 live against 54,121 final in one run), while its cache counts are live.</summary>
    public static long? Tokens(PoolLiveWorker worker, IReadOnlyDictionary<string, RunStatus> readings) =>
        readings.GetValueOrDefault(worker.Id) is { Tokens: { } tokens } e ? tokens + (e.CacheRead ?? 0) + (e.CacheWrite ?? 0) : worker.Tokens > 0 ? worker.Tokens : null;
}
