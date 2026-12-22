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
}
