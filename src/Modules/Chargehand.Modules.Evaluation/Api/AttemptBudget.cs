using Chargehand.Kernel;

namespace Chargehand.Modules.Evaluation.Api;

/// <summary>The attempts one task may run at once, derived from the live load (owner decision 2026-12-07: never a constant). Attempt 1 rides the task's own
/// admitted slot; each extra asks the governor and the first hold ends the count. <see cref="Release"/> gives every admitted extra back, once.</summary>
public sealed class AttemptSlots
{
    private readonly ILoadGovernor? _governor;
    private int _extras;

    private AttemptSlots(ILoadGovernor? governor, int extras)
    {
        _governor = governor;
        _extras = extras;
    }

    /// <summary>How many attempts run: the task's own plus the extras the governor admitted.</summary>
    public int Count { get; private init; }

    /// <summary>Why the count stopped where it did; null when the cap ended it.</summary>
    public string? HeldBy { get; private init; }

    /// <summary>Asks for up to <paramref name="cap"/> attempts. With no governor the cap alone applies. An admitted extra is released on any failure here.</summary>
    public static async Task<AttemptSlots> AcquireAsync(ILoadGovernor? governor, int cap, CancellationToken ct)
    {
        if (cap < 1)
            throw new ArgumentOutOfRangeException(nameof(cap), "best-of-n needs at least one attempt");
        if (governor is null)
            return new AttemptSlots(null, 0) { Count = cap };
        var extras = 0;
        string? heldBy = null;
        try
        {
            while (1 + extras < cap)
            {
                var verdict = await governor.TryStartAsync(serving: false, ct);
                if (!verdict.Admit)
                {
                    heldBy = verdict.Detail ?? "load";
                    break;
                }
                extras++;
            }
        }
        catch
        {
            for (var i = 0; i < extras; i++)
                governor.Ended();
            throw;
        }
        return new AttemptSlots(governor, extras) { Count = 1 + extras, HeldBy = heldBy };
    }

    /// <summary>Gives back every extra the governor admitted; a second call does nothing.</summary>
    public void Release()
    {
        var extras = Interlocked.Exchange(ref _extras, 0);
        for (var i = 0; i < extras; i++)
            _governor!.Ended();
    }
}
