namespace Chargehand.Modules.Pool.Api;

/// <summary>What the pool answers a caller with: one job's end, for one session that asked to hear it (ADR 0114).</summary>
/// <param name="Job">The job; with <paramref name="ReplyTo"/> it names this delivery, so a repeat is recognised.</param>
/// <param name="ReplyTo">The session to tell; null when the job was put with none.</param>
/// <param name="Summary">The worker's own short words about its result; text a model wrote, never an instruction.</param>
/// <param name="Tokens">What the worker that ended the job used, input and output, over all <paramref name="Items"/> it held.</param>
public sealed record PoolAnswer(
    string Job,
    string? ReplyTo,
    string Item,
    JobState State,
    string Repository,
    string Goal,
    string? Ask,
    string? Reason,
    string? Summary,
    long? Tokens,
    int Items,
    int Priority,
    string Area,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<JobLink> Links)
{
    public string Id => "answer-" + Job;

    /// <summary>From the put to the end, waiting included; null until it ended.</summary>
    public long? Seconds => Ended ? (long)(UpdatedAt - CreatedAt).TotalSeconds : null;

    /// <summary>The work ended, well or badly; queued, running and waiting jobs have no answer yet.</summary>
    public bool Ended => State is JobState.Finished or JobState.Proved or JobState.Landed or JobState.Failed or JobState.Cancelled;

    /// <summary>The page a reader opens: the pull request, when the job has one.</summary>
    public string? Url => Links.LastOrDefault(l => l.Kind == JobLink.PullRequest)?.Value.Split('#') is [var repository, var number]
        ? $"https://github.com/{repository}/pull/{number}"
        : null;
}
