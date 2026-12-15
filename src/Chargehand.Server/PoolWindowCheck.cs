using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>The pool's subscription throttle: while the subscription's call-log forecast says a window closes before it resets, the pool runs one worker at a time instead of many. It never stops
/// all work: the forecast is fed by every session on the account, so with no worker of the pool running it cannot fall by itself, and a hold with nothing running would idle the pool for good.
/// With one worker live the next waits for it to end. Nothing here is a fixed number; the forecast comes from the live readings.</summary>
/// <param name="live">The workers of the pool running now.</param>
internal sealed class PoolWindowCheck(Func<CancellationToken, Task<SubscriptionForecast?>> forecast, Func<CancellationToken, Task<int>> live, TimeProvider clock) : IPoolCheck
{
    public string Name => "window";

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (await live(ct).ConfigureAwait(false) == 0)
            return null;
        var closing = (await forecast(ct).ConfigureAwait(false))?.ClosingWithin(now, TimeSpan.MaxValue);
        return closing is null
            ? null
            : $"the subscription's {closing.Window} window is forecast to close at {closing.ClosesAt!.Value:yyyy-MM-dd HH:mm}Z before it resets at {closing.ResetsAt:yyyy-MM-dd HH:mm}Z; "
                + "the pool runs one worker at a time until the forecast clears";
    }
}
