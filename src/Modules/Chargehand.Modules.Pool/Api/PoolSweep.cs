namespace Chargehand.Modules.Pool.Api;

/// <summary>What GitHub says about one issue: whether it is open, and a pull request that closes it and is open or merged.</summary>
public sealed record IssueFact(bool Open, int? ClosedByPullRequest);

/// <summary>Live facts about issues. Null when they cannot be read (offline, no credential); an issue missing from the answer is unknown.</summary>
public interface IIssueFacts
{
    Task<IReadOnlyDictionary<int, IssueFact>?> ReadAsync(string repository, IReadOnlyCollection<int> issues, CancellationToken ct);
}

/// <summary>Takes queued items that are obsolete out of the pool, whichever scope holds them and whether or not the scope may start.</summary>
public interface IPoolSweep
{
    /// <summary>Returns how many items it cancelled.</summary>
    Task<int> RunAsync(CancellationToken ct);
}

/// <summary>Cancels a queued item for an issue that has closed, and one nobody started whose issue a pull request that is open or merged already closes (built by hand or by another
/// tool: a worker for it would open a second pull request). Only these live facts decide, no age. An unreadable repository is left alone, because one wasted session costs less than
/// retiring work on a guess; an item with no issue has no signal and is never touched.</summary>
public sealed class PoolSweep(SqlitePoolStore store, IIssueFacts facts, TimeProvider time) : IPoolSweep
{
    public async Task<int> RunAsync(CancellationToken ct)
    {
        var retire = new List<(string Key, string Reason)>();
        foreach (var repository in (await store.SweepRowsAsync(ct).ConfigureAwait(false)).GroupBy(r => r.Repository))
        {
            var known = await facts.ReadAsync(repository.Key, [.. repository.Select(r => r.Issue).Distinct()], ct).ConfigureAwait(false);
            if (known is null)
                continue;
            foreach (var row in repository)
            {
                if (!known.TryGetValue(row.Issue, out var fact))
                    continue;
                if (!fact.Open)
                    retire.Add((row.Key, SqlitePoolStore.IssueClosedReason));
                else if (row.NeverStarted && fact.ClosedByPullRequest is { } pull)
                    retire.Add((row.Key, $"{SqlitePoolStore.BuiltElsewhereReason}: pull request #{pull} closes the issue"));
            }
        }
        return retire.Count == 0 ? 0 : await store.RetireAsync(retire, time.GetUtcNow(), ct).ConfigureAwait(false);
    }
}
