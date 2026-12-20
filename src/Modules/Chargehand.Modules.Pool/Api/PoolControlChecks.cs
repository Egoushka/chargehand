using System.Globalization;

namespace Chargehand.Modules.Pool.Api;

/// <summary>The owner's pause: no worker starts while it stands, whatever the capacity. Read each tick, so a change takes effect at the next one.</summary>
public sealed class PauseCheck(Func<CancellationToken, Task<PoolControl>> control) : IPoolCheck
{
    public const string Reason = "paused by owner";

    public string Name => "paused";

    public bool Global => true;

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct) =>
        (await control(ct).ConfigureAwait(false)).Paused ? Reason : null;
}

/// <summary>The owner's ration: live workers may use at most this share of the host's cores, a worker counting as one core. Auto (no ration) adds no cap here: the capacity check
/// derives the room from the live host. A ration of 0 starts nothing.</summary>
public sealed class RationCheck(Func<CancellationToken, Task<PoolControl>> control, int cores, Func<CancellationToken, Task<int>> liveWorkers) : IPoolCheck
{
    public string Name => "ration";

    public bool Global => true;

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        if ((await control(ct).ConfigureAwait(false)).RationPercent is not { } percent)
            return null;
        var allowed = Allowed(cores, percent);
        var live = await liveWorkers(ct).ConfigureAwait(false);
        return live >= allowed
            ? string.Create(CultureInfo.InvariantCulture, $"the owner's ration is {percent}% of {cores} cores ({allowed} worker(s)); {live} running")
            : null;
    }

    /// <summary>The workers a ration allows: its share of the cores, rounded down.</summary>
    public static int Allowed(int cores, int percent) => cores * percent / 100;
}
