namespace Chargehand.Modules.Landing.Api;

public enum LandingOutcome { Conflict, Queued }

/// <param name="Position">1-based place in the repository's queue, 0 for a conflict.</param>
/// <param name="Files">The conflicted paths when the outcome is a conflict with <c>main</c>.</param>
/// <param name="BehindConflicting">The queued landings this one conflicts with and therefore waits behind.</param>
public sealed record LandingVerdict(LandingOutcome Outcome, int Position, IReadOnlyList<string> Files, IReadOnlyList<string> BehindConflicting);

/// <summary>A landing waiting to merge: the snapshot commit to merge and whether it is a revert (the only kind that may jump the queue).</summary>
public sealed record QueuedLanding(string Id, string Commit, bool IsRevert);

/// <summary>The per-repository landing queue (ADR 0102): first in, first out, one merge at a time. A new landing is merged in memory
/// with <c>main</c> and with every landing already queued or merging; a conflict with <c>main</c> is refused with its files, a conflict with
/// a queued landing queues behind it and says so. Held in memory: the durable record is the event log, written by the caller.</summary>
/// <param name="mirrorOf">The local repository that holds the snapshot commits, for <c>owner/name</c>.</param>
public sealed class LandingQueue(Func<string, string> mirrorOf)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, List<QueuedLanding>> _queued = [];
    private readonly Dictionary<string, QueuedLanding> _merging = [];

    public async Task<LandingVerdict> SubmitAsync(string repo, string id, string snapshotCommit, string mainCommit, bool isRevert, CancellationToken ct)
    {
        var mirror = mirrorOf(repo);
        var against = await MergePredictor.PredictAsync(mirror, snapshotCommit, mainCommit, ct);
        if (!against.Clean && !isRevert)
            return new LandingVerdict(LandingOutcome.Conflict, 0, against.Files, []);

        List<QueuedLanding> ahead;
        lock (_lock)
            ahead = Ahead(repo);
        var behind = new List<string>();
        foreach (var other in ahead)
        {
            if (!(await MergePredictor.PredictAsync(mirror, snapshotCommit, other.Commit, ct)).Clean)
                behind.Add(other.Id);
        }

        lock (_lock)
        {
            if (!_queued.TryGetValue(repo, out var list))
                _queued[repo] = list = [];
            var entry = new QueuedLanding(id, snapshotCommit, isRevert);
            if (isRevert)
            {
                list.Insert(0, entry);
                return new LandingVerdict(LandingOutcome.Queued, 1, [], behind);
            }
            list.Add(entry);
            return new LandingVerdict(LandingOutcome.Queued, list.Count + (_merging.ContainsKey(repo) ? 1 : 0), [], behind);
        }
    }

    /// <summary>The landings waiting, head first (not the one merging).</summary>
    public IReadOnlyList<QueuedLanding> Pending(string repo)
    {
        lock (_lock)
            return _queued.TryGetValue(repo, out var list) ? [.. list] : [];
    }

    /// <summary>Takes the head of the queue to merge, or null when the queue is empty or a landing of this repository is already merging.</summary>
    public QueuedLanding? BeginNext(string repo)
    {
        lock (_lock)
        {
            if (_merging.ContainsKey(repo) || !_queued.TryGetValue(repo, out var list) || list.Count == 0)
                return null;
            var head = list[0];
            list.RemoveAt(0);
            return _merging[repo] = head;
        }
    }

    /// <summary>The merging landing is done (merged, closed or abandoned), so the next one may begin.</summary>
    public void Complete(string repo, string id)
    {
        lock (_lock)
        {
            if (_merging.TryGetValue(repo, out var current) && current.Id == id)
                _merging.Remove(repo);
        }
    }

    private List<QueuedLanding> Ahead(string repo)
    {
        var all = new List<QueuedLanding>();
        if (_merging.TryGetValue(repo, out var m))
            all.Add(m);
        if (_queued.TryGetValue(repo, out var q))
            all.AddRange(q);
        return all;
    }
}
