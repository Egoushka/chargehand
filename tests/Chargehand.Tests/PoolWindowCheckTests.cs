using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public sealed class PoolWindowCheckTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 0, 30, 0, TimeSpan.Zero);
    private static readonly PoolScope Scope = new("owner/repo", "area");

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PoolWindowCheck Check(SubscriptionForecast? forecast, int live = 1) => new(_ => Task.FromResult(forecast), _ => Task.FromResult(live), new FixedClock(Now));

    [Fact]
    public async Task A_window_forecast_to_close_before_its_reset_holds_the_next_start_while_a_worker_runs_with_the_times()
    {
        var seven = new UsageWindowForecast("seven_day", 0.56, Now.AddDays(5), 0.013, Now.AddHours(33));

        var hold = await Check(new SubscriptionForecast(SevenDay: seven)).HoldAsync(Scope, CancellationToken.None);

        Assert.NotNull(hold);
        Assert.Contains("seven_day", hold);
        Assert.Contains("2026-12-16 09:30Z", hold);
    }

    [Fact]
    public async Task A_window_forecast_to_close_never_idles_the_pool_when_no_worker_runs()
    {
        var seven = new UsageWindowForecast("seven_day", 0.56, Now.AddDays(5), 0.013, Now.AddHours(33));

        Assert.Null(await Check(new SubscriptionForecast(SevenDay: seven), live: 0).HoldAsync(Scope, CancellationToken.None));
    }

    [Fact]
    public async Task A_window_that_outlasts_its_reset_or_has_no_reading_holds_nothing()
    {
        var calm = new UsageWindowForecast("seven_day", 0.2, Now.AddDays(5), 0.001, null);

        Assert.Null(await Check(new SubscriptionForecast(SevenDay: calm)).HoldAsync(Scope, CancellationToken.None));
        Assert.Null(await Check(null).HoldAsync(Scope, CancellationToken.None));
    }

    [Fact]
    public void The_hold_carries_reason_window()
    {
        Assert.Equal("window", Check(null).Name);
    }
}
