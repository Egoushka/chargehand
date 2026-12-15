using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Server;

/// <summary>The pool's subscription valve: no new worker while the subscription's call-log forecast says a window closes before it resets. Intake holds only large runs on this forecast
/// (issue 441); pool workers were the gap, and they are what keeps the window climbing. The hold ends by itself: with fewer workers the rate falls, the forecast moves past the reset and the next
/// tick starts again. Nothing here is a fixed number; the forecast comes from the live readings.</summary>
internal sealed class PoolWindowCheck(Func<CancellationToken, Task<SubscriptionForecast?>> forecast, TimeProvider clock) : IPoolCheck
{
    public string Name => "window";

    public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var closing = (await forecast(ct).ConfigureAwait(false))?.ClosingWithin(now, TimeSpan.MaxValue);
        return closing is null
            ? null
            : $"the subscription's {closing.Window} window is forecast to close at {closing.ClosesAt!.Value:yyyy-MM-dd HH:mm}Z before it resets at {closing.ResetsAt:yyyy-MM-dd HH:mm}Z; "
                + "the pool starts no worker until the forecast clears";
    }
}
