using Chargehand.Contracts;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>Ties the jobs of a worker's items to the run that carries them, its branch and its pull request (ADR 0113). A link that cannot be written is logged and never stops the run's end.</summary>
internal static class PoolJobLinks
{
    public static Task RunAsync(TaskPool pool, IReadOnlyList<PoolItem> items, string runId, Action<string> log) =>
        LinkAsync(pool, items, [_ => new JobLink(JobLink.Run, runId)], log);

    /// <summary>The branch and pull request the run published, the last of each. One run does every item it claimed, so all their jobs get them.</summary>
    public static Task OutcomeAsync(TaskPool pool, IReadOnlyList<PoolItem> items, IReadOnlyList<RunStatus> events, Action<string> log)
    {
        var links = new List<Func<PoolItem, JobLink>>();
        if (events.LastOrDefault(e => e.Branch is not null)?.Branch is { } branch)
            links.Add(_ => new JobLink(JobLink.Branch, branch));
        if (events.LastOrDefault(e => e.PrUrl is not null)?.PrUrl is { } url && RunEventEmitter.PrNumber(url) is { } number)
            links.Add(item => new JobLink(JobLink.PullRequest, $"{item.Repository}#{number}"));
        return LinkAsync(pool, items, links, log);
    }

    private static async Task LinkAsync(TaskPool pool, IReadOnlyList<PoolItem> items, List<Func<PoolItem, JobLink>> links, Action<string> log)
    {
        try
        {
            foreach (var item in links.Count == 0 ? [] : items)
            {
                if (await pool.JobOfItemAsync(item.Key, CancellationToken.None).ConfigureAwait(false) is not { } job)
                    continue;
                foreach (var link in links)
                    if (await pool.LinkJobAsync(job.Id, link(item), CancellationToken.None).ConfigureAwait(false) is { } refusal)
                        log($"pool: a link of job {job.Id} was refused: {refusal.Code}");
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log($"pool: job links not written: {e.GetType().Name}");
        }
    }
}
