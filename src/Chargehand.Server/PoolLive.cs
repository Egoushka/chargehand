using Chargehand.Contracts;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>What the run of one worker has published so far.</summary>
/// <param name="Progress">The newest <c>session_progress</c> with numbers; null: nothing measured the session yet.</param>
/// <param name="Phase">The newest milestone (container started, pushed, verify started, pull request opened, ...); null: the run has published none.</param>
/// <param name="LastAt">The newest sign of life: a milestone, or a change in the session's numbers. A note that the runner does not answer is not one.</param>
/// <param name="Beats">When the session's numbers changed, oldest first.</param>
internal sealed record PoolRunReading(string RunId, RunStatus? Progress, RunEventKind? Phase, DateTimeOffset? LastAt, IReadOnlyList<DateTimeOffset> Beats, string? Model, string? PrUrl)
{
    /// <summary>Every token the session's model has processed, cache reads and writes included. Input plus output alone would mislead: Claude Code reports a message's
    /// output only when the session ends (190 live against 54,121 final in one run), while its cache counts are live.</summary>
    public long? Tokens => Progress is { Tokens: { } tokens } e ? tokens + (e.CacheRead ?? 0) + (e.CacheWrite ?? 0) : null;
}

/// <summary>What a live pool worker has done so far, from the events of the run that carries it: a worker's id is the task id of its run. The pool's own count is written once, when the run ends.</summary>
internal static class PoolLive
{
    /// <summary>The events that say which part of a task's life the run is in; a governor note or a question is not one.</summary>
    private static readonly HashSet<RunEventKind> Milestones = [RunEventKind.ContainerStarted, RunEventKind.Pushed, RunEventKind.VerifyStarted, RunEventKind.VerifyFinished,
        RunEventKind.PrOpened, RunEventKind.Integrated, RunEventKind.TaskFinished];

    /// <summary>The readings of each task in the held batches, by task id. A task its run has not mentioned yet is absent.</summary>
    public static IReadOnlyDictionary<string, PoolRunReading> Readings(IEnumerable<RunHandle> held)
    {
        var found = new Dictionary<string, PoolRunReading>(StringComparer.Ordinal);
        foreach (var run in held.Where(r => r.IsBatch))
        {
            foreach (var task in run.ResumedTasks)
                found[task] = new PoolRunReading(run.Id, null, null, null, [], null, null);
            foreach (var events in run.History.Where(e => e.TaskId is not null).GroupBy(e => e.TaskId!, StringComparer.Ordinal))
                found[events.Key] = Read(run.Id, [.. events]);
        }
        return found;
    }

    private static PoolRunReading Read(string runId, IReadOnlyList<RunStatus> events)
    {
        var alive = events.Where(e => e.Event is not RunEventKind.SessionProgress || e.Tokens is not null).ToList();
        return new PoolRunReading(runId,
            events.LastOrDefault(e => e is { Event: RunEventKind.SessionProgress, Tokens: not null }),
            alive.LastOrDefault(e => e.Event is { } kind && Milestones.Contains(kind))?.Event,
            alive.Count == 0 ? null : alive[^1].At,
            [.. alive.Where(e => e.Event is RunEventKind.SessionProgress).Select(e => e.At).OfType<DateTimeOffset>()],
            events.LastOrDefault(e => e.Model is not null)?.Model,
            events.LastOrDefault(e => e.PrUrl is not null)?.PrUrl);
    }

    /// <summary>The worker's live count, else the pool's stored one; null when nothing measured it, which is not zero.</summary>
    public static long? Tokens(PoolLiveWorker worker, IReadOnlyDictionary<string, PoolRunReading> readings) =>
        readings.GetValueOrDefault(worker.Id)?.Tokens ?? (worker.Tokens > 0 ? worker.Tokens : null);
}
