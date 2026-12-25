namespace Chargehand.Modules.Pool.Api;

public sealed partial class TaskPool
{
    /// <summary>Keeps a worker's short result and token count for the answers of the items it held (ADR 0114).</summary>
    public Task RecordResultAsync(IReadOnlyList<string> itemKeys, string? summary, long? tokens, CancellationToken ct) => store.RecordResultAsync(itemKeys, summary, tokens, time.GetUtcNow(), ct);

    public Task<IReadOnlyList<PoolAnswer>> PendingAnswersAsync(int limit, CancellationToken ct) => store.PendingAnswersAsync(limit, ct);

    /// <summary>By job id or item key.</summary>
    public Task<PoolAnswer?> AnswerAsync(string jobOrItem, CancellationToken ct) => store.AnswerAsync(jobOrItem, ct);

    public Task<bool> AcknowledgeAnswerAsync(string job, string replyTo, string via, CancellationToken ct) => store.AcknowledgeAnswerAsync(job, replyTo, via, time.GetUtcNow(), ct);
}
