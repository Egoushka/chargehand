using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public sealed class PoolPeakWindowCheckTests
{
    private static readonly IReadOnlyList<PeakWindowSettings> Windows =
    [
        new([1, 2, 3, 4, 5], 1, 4),
        new([1, 2, 3, 4, 5], 6, 10),
    ];

    private static readonly PoolScope Scope = new("owner/repo", "docs");

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class AcceptingStarter : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private static PeakWindowCheck Check(int day, int hour, int minute = 0) =>
        new(Windows, new FixedClock(new DateTimeOffset(2026, 12, day, hour, minute, 0, TimeSpan.Zero)));

    // 2026-12-14 is a Monday; 2026-12-19 is a Saturday.
    [Theory]
    [InlineData(14, 0, 59, false)]
    [InlineData(14, 1, 0, true)]
    [InlineData(14, 3, 59, true)]
    [InlineData(14, 4, 0, false)]
    [InlineData(14, 5, 59, false)]
    [InlineData(14, 6, 0, true)]
    [InlineData(14, 9, 59, true)]
    [InlineData(14, 10, 0, false)]
    [InlineData(18, 7, 0, true)]
    [InlineData(19, 7, 0, false)]
    public async Task Weekday_peak_windows_hold_the_pool_and_weekends_and_off_peak_do_not(int day, int hour, int minute, bool held)
    {
        var hold = await Check(day, hour, minute).HoldAsync(Scope, CancellationToken.None);

        Assert.Equal(held, hold is not null);
        if (hold is not null)
        {
            Assert.Contains("UTC peak window", hold);
            Assert.Contains("holds background pool starts until", hold);
            Assert.Contains("interactive sessions are unaffected", hold);
        }
    }

    [Fact]
    public void Peak_windows_validate_weekdays_hours_and_order()
    {
        Assert.Equal("peak", Check(14, 7).Name);
        Assert.True(Check(14, 7).Global);
        Assert.Equal(
            ["peak_windows[0]: weekdays must list at least one ISO weekday (1 = Monday .. 7 = Sunday)", "peak_windows[0]: start_hour_utc and end_hour_utc must be hours 0 to 23"],
            new TaskPoolSettings(PeakWindows: [new([], 0, 24)]).Problems());
        Assert.Equal(["peak_windows[0]: weekdays must not repeat"], new TaskPoolSettings(PeakWindows: [new([1, 1], 1, 4)]).Problems());
        Assert.Equal(["peak_windows[0]: weekdays must be 1 (Monday) to 7 (Sunday)"], new TaskPoolSettings(PeakWindows: [new([8], 1, 4)]).Problems());
        Assert.Equal(["peak_windows[0]: start_hour_utc must be before end_hour_utc"], new TaskPoolSettings(PeakWindows: [new([1], 6, 4)]).Problems());
        Assert.Empty(new TaskPoolSettings(PeakWindows: Windows).Problems());
    }

    [Fact]
    public async Task A_peak_hold_applies_to_the_tick_but_the_owners_run_now_bypasses_it()
    {
        using var dir = new TempDir();
        using var store = SqlitePoolStore.Open(Path.Combine(dir.Path, "pool.db"));
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 14, 7, 0, 0, TimeSpan.Zero));
        var peak = new PeakWindowCheck(Windows, clock);
        var pool = new TaskPool(store, new TaskPoolSettings(Database: Path.Combine(dir.Path, "pool.db"), PeakWindows: Windows), [peak], new AcceptingStarter(), clock);
        await pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "Fix it", "Body", 0, null), CancellationToken.None);

        var tick = await pool.TickAsync(CancellationToken.None);
        var runNow = await pool.RunNowAsync(Scope, "owner", CancellationToken.None);

        Assert.Equal(("peak", true, "owner/repo"), (tick.Reason, tick.Stops, tick.Scope!.Repository));
        Assert.Equal((PoolRunNow.Started, null), (runNow.Outcome, runNow.Detail));
        Assert.NotNull(runNow.Worker);
    }
}
