using System.Reflection;
using Chargehand.Contracts;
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

    private static (DateTimeOffset At, SubscriptionUsage Usage) Seven(DateTimeOffset at, double used, DateTimeOffset resets) => (at, new SubscriptionUsage(SevenDay: new UsageWindow(used, resets)));

    /// <summary>Readings over the last ten hours that moved the window from <paramref name="from"/> to <paramref name="to"/>; a finished worker ran all ten, so a worker burns (to - from) / 10 per hour.</summary>
    private static IReadOnlyList<(DateTimeOffset At, SubscriptionUsage Usage)> Measured(double from, double to, DateTimeOffset resets) =>
        [Seven(Now.AddHours(-10), from, resets), Seven(Now, to, resets)];

    private static PoolWorker Finished() => new("w-done", Scope, 0, Now.AddHours(-10), Now, "done");

    private static IReadOnlyList<PoolWorker> Workers(int live, bool measured = true) =>
        [.. measured ? [Finished()] : Array.Empty<PoolWorker>(), .. Enumerable.Range(0, live).Select(i => new PoolWorker($"w-{i}", new PoolScope("owner/repo", $"live-{i}"), 0, Now, null, null))];

    private static PoolWindowCheck Check(IReadOnlyList<(DateTimeOffset At, SubscriptionUsage Usage)> readings, IReadOnlyList<PoolWorker> workers, bool scopeFree = false, bool freeWaiting = false) =>
        new(_ => Task.FromResult(readings), _ => Task.FromResult(workers), (_, _) => Task.FromResult(scopeFree), _ => Task.FromResult(freeWaiting), new FixedClock(Now));

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public async Task A_window_with_headroom_for_three_measured_workers_admits_three_and_holds_the_fourth(int live, bool admitted)
    {
        // 0.20 -> 0.30 over ten worker-hours is 1 % an hour a worker; 20 h to the reset is 0.2 a worker; 0.7 left holds three.
        var hold = await Check(Measured(0.20, 0.30, Now.AddHours(20)), Workers(live)).HoldAsync(Scope, CancellationToken.None);

        Assert.Equal(admitted, hold is null);
        if (hold is not null)
        {
            Assert.Contains("70% left", hold);
            Assert.Contains("1% of it per hour", hold);
            Assert.Contains("allows 3 worker(s), 3 live", hold);
        }
    }

    [Fact]
    public async Task With_no_headroom_no_subscription_worker_starts_but_a_free_model_item_still_does()
    {
        var readings = Measured(0.88, 0.98, Now.AddHours(20));

        var running = await Check(readings, Workers(1), freeWaiting: true).HoldAsync(Scope, CancellationToken.None);
        var freeFirst = await Check(readings, Workers(0), freeWaiting: true).HoldAsync(Scope, CancellationToken.None);
        var freeItem = await Check(readings, Workers(0), scopeFree: true, freeWaiting: true).HoldAsync(Scope, CancellationToken.None);

        Assert.Contains("allows 0 worker(s), 1 live", running);
        Assert.Contains("allows 0 worker(s), 0 live", freeFirst);
        Assert.Contains("free-model item starts first", freeFirst);
        Assert.Null(freeItem);
    }

    [Fact]
    public async Task With_no_headroom_and_nothing_else_to_start_one_worker_starts_so_the_pool_never_idles_for_good()
    {
        var readings = Measured(0.88, 0.98, Now.AddHours(20));

        Assert.Null(await Check(readings, Workers(0), freeWaiting: false).HoldAsync(Scope, CancellationToken.None));
        Assert.NotNull(await Check(readings, Workers(1), freeWaiting: false).HoldAsync(Scope, CancellationToken.None));
    }

    [Fact]
    public async Task With_no_measured_history_the_pool_grows_one_worker_at_a_time_while_the_forecast_stays_clear_and_stops_when_it_closes()
    {
        var calm = new[] { Seven(Now, 0.2, Now.AddDays(5)) };
        var closing = Measured(0.30, 0.40, Now.AddHours(100));

        Assert.Null(await Check(calm, Workers(7, measured: false)).HoldAsync(Scope, CancellationToken.None));
        var held = await Check(closing, Workers(1, measured: false)).HoldAsync(Scope, CancellationToken.None);
        Assert.Contains("no worker-hours are measured yet", held);
        Assert.Contains("allows 1 worker(s), 1 live", held);
        Assert.Null(await Check(closing, Workers(0, measured: false)).HoldAsync(Scope, CancellationToken.None));
    }

    [Fact]
    public async Task No_numeric_worker_cap_exists_so_a_huge_headroom_admits_any_number_of_workers()
    {
        var fields = typeof(PoolWindowCheck).GetFields(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.DoesNotContain(fields, f => f.FieldType == typeof(int) || f.FieldType == typeof(long) || f.FieldType == typeof(double) || f.FieldType == typeof(decimal));

        Assert.Null(await Check(Measured(0.30, 0.3001, Now.AddHours(20)), Workers(500)).HoldAsync(Scope, CancellationToken.None));
        Assert.Null(await Check(Measured(0.30, 0.30, Now.AddHours(20)), Workers(5000)).HoldAsync(Scope, CancellationToken.None));
    }

    [Fact]
    public async Task A_window_that_has_run_out_allows_none_and_no_reading_holds_nothing()
    {
        var spent = await Check(Measured(0.9, 1.0, Now.AddHours(20)), Workers(2)).HoldAsync(Scope, CancellationToken.None);

        Assert.Contains("0% left", spent);
        Assert.Null(await Check([], Workers(3)).HoldAsync(Scope, CancellationToken.None));
    }

    [Fact]
    public async Task The_tighter_of_two_windows_decides_and_is_named_in_the_hold()
    {
        var resets = Now.AddHours(20);
        (DateTimeOffset, SubscriptionUsage) Both(DateTimeOffset at, double five, double seven) => (at, new SubscriptionUsage(new UsageWindow(five, resets), new UsageWindow(seven, resets)));
        var readings = new[] { Both(Now.AddHours(-10), 0.20, 0.10), Both(Now, 0.30, 0.11) };

        var hold = await Check(readings, Workers(3)).HoldAsync(Scope, CancellationToken.None);

        Assert.Contains("five_hour", hold);
        Assert.Contains("allows 3 worker(s)", hold);
    }

    [Fact]
    public void Read_research_and_classify_items_route_free_and_the_rest_spend_the_subscription()
    {
        PoolItem Item(string body, PoolStatus status = PoolStatus.Queued) =>
            new("k", "board", "owner/repo", "area", "t", body, 0, null, Now, status, null, null, null, null);

        Assert.True(PoolFreeKinds.ScopeIsFree([Item("Board item: a\nKind: read\nModel class: mechanical")]));
        Assert.True(PoolFreeKinds.ScopeIsFree([Item("Kind: research"), Item("Kind: classify")]));
        Assert.False(PoolFreeKinds.ScopeIsFree([Item("Kind: research"), Item("Kind: feature")]));
        Assert.False(PoolFreeKinds.ScopeIsFree([Item("no kind line")]));
        Assert.False(PoolFreeKinds.ScopeIsFree([Item("Kind: read", PoolStatus.Done)]));
    }

    [Fact]
    public void The_hold_carries_reason_window()
    {
        Assert.Equal("window", Check([], Workers(0)).Name);
    }

    /// <summary>A retried batch is no pool worker, yet it uses the window. Charging its use to the pool's workers read four times the real burn and stopped the pool.</summary>
    [Fact]
    public async Task Every_batch_in_the_span_counts_toward_the_burn_not_only_the_pool_s_workers()
    {
        // Ten hours moved the window 10 points. One pool worker and three retried batches ran all ten: 0.25 % an hour each, not 1 %.
        var readings = Measured(0.20, 0.30, Now.AddHours(20));
        IReadOnlyList<WorkSpan> batches = [.. Enumerable.Repeat(new WorkSpan(Now.AddHours(-10), Now), 3), new WorkSpan(Now.AddHours(-10), null)];
        var check = new PoolWindowCheck(_ => Task.FromResult(readings), _ => Task.FromResult(Workers(0)), (_, _) => Task.FromResult(false), _ => Task.FromResult(false),
            new FixedClock(Now), (_, _) => Task.FromResult(batches));

        var reading = await check.ReadAsync(CancellationToken.None);

        Assert.Equal(0.0025, reading!.BurnPerWorkerHour!.Value, 6);
        Assert.InRange(reading.Allowed, 13, 14);
    }

    [Fact]
    public void A_lost_batch_counts_no_hours_and_a_running_one_has_no_end()
    {
        RunSummary Batch(RunState state, DateTimeOffset? end) => new("run-summary/v1", "r", state, "driven", Now.AddHours(-1), FinishedAt: end, Kind: "batch");

        var spans = PoolRegistration.Spans([Batch(RunState.Lost, null), Batch(RunState.Running, null), Batch(RunState.Failed, Now)]);

        Assert.Equal([new WorkSpan(Now.AddHours(-1), null), new WorkSpan(Now.AddHours(-1), Now)], spans);
    }
}
