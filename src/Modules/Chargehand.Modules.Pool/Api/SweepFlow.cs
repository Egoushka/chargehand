namespace Chargehand.Modules.Pool.Api;

/// <summary>What the sweep's part of the pool holds and has done: the queued sweep items now, and the sweep items that ran to an end (not cancelled, not retired with a closed issue),
/// counted with the time the first of them ended. The sweep reads its own pace from this.</summary>
public sealed record SweepFlow(int Queued, int Finished, DateTimeOffset? FirstFinished);
