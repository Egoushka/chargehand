namespace Chargehand.Modules.Pool.Api;

public sealed partial class TaskPool
{
    /// <summary>One ask's envelope (ADR 0113); null when there is none with that id.</summary>
    public Task<JobEnvelope?> JobAsync(string id, CancellationToken ct) => store.JobAsync(id, ct);

    /// <summary>The envelope an item belongs to.</summary>
    public Task<JobEnvelope?> JobOfItemAsync(string itemKey, CancellationToken ct) => store.JobOfItemAsync(itemKey, ct);

    public Task<IReadOnlyList<JobEvent>> JobEventsAsync(string id, CancellationToken ct) => store.JobEventsAsync(id, ct);

    /// <summary>Records what the job is tied to; the refusal, or null when it is recorded.</summary>
    public Task<PoolRefusal?> LinkJobAsync(string id, JobLink link, CancellationToken ct) => store.LinkJobAsync(id, link, time.GetUtcNow(), ct);

    /// <summary>Records facts about the job, all or none; the refusal, or null when they are recorded.</summary>
    public Task<PoolRefusal?> RecordFactsAsync(string id, IReadOnlyList<JobFact> facts, CancellationToken ct) => store.RecordFactsAsync(id, facts, time.GetUtcNow(), ct);

    /// <summary>Records one check of the job's result, stamped now; the refusal, or null when it is recorded.</summary>
    public Task<PoolRefusal?> RecordCheckAsync(string id, JobCheck check, CancellationToken ct) => store.RecordCheckAsync(id, check, time.GetUtcNow(), ct);

    /// <summary>Jobs newest first, those older than <paramref name="before"/> when it is given; null when there is no such job.</summary>
    public Task<IReadOnlyList<JobEnvelope>?> JobsAsync(int limit, string? before, CancellationToken ct) => store.JobsAsync(limit, before, ct);

    /// <summary>Jobs whose work ended, the latest change first.</summary>
    public Task<IReadOnlyList<JobEnvelope>> EndedJobsAsync(int limit, CancellationToken ct) => store.EndedJobsAsync(limit, ct);
}
