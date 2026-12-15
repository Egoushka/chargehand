using Chargehand.Contracts;
using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>Why the pool starts nothing, said from live data (<see cref="PoolIdle"/>): the window, the worker that runs, the scope that goes next.</summary>
public sealed class PoolIdleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 0, 30, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static PoolItem Queued(string key, string area, int priority) =>
        new(key, "enqueue", "owner/repo", area, key, "b", priority, null, Now.AddHours(-1), PoolStatus.Queued, null, null, null, null);

    /// <summary>The weekly window moved 0.90 to 1.00 over ten hours while a worker ran: nothing is left, and a worker burns 1% an hour.</summary>
    private static PoolWindowCheck WindowAtZero(IReadOnlyList<PoolWorker> workers)
    {
        var resets = Now.AddHours(20);
        IReadOnlyList<(DateTimeOffset At, SubscriptionUsage Usage)> readings =
            [(Now.AddHours(-10), new SubscriptionUsage(SevenDay: new UsageWindow(0.90, resets))), (Now, new SubscriptionUsage(SevenDay: new UsageWindow(1.00, resets)))];
        return new(_ => Task.FromResult(readings), _ => Task.FromResult(workers), (_, _) => Task.FromResult(false), _ => Task.FromResult(false), new FixedClock(Now));
    }

    [Fact]
    public async Task A_window_at_zero_is_the_reason_with_its_share_left_its_reset_the_running_worker_and_the_next_scope()
    {
        var running = new PoolScope("owner/repo", "busy");
        var workers = new[] { new PoolWorker("w-done", running, 0, Now.AddHours(-10), Now.AddHours(-9), "done"), new PoolWorker("w-live", running, 0, Now.AddMinutes(-90), null, null) };
        var live = new[] { new PoolLiveWorker("w-live", running, 0, Now.AddMinutes(-90), 1) };
        var items = new[] { Queued("a", "next", 7), Queued("b", "next", 2), Queued("c", "later", 1) };
        var startable = new[] { new PoolScope("owner/repo", "next"), new PoolScope("owner/repo", "later") };

        var idle = await PoolIdle.BuildAsync(WindowAtZero(workers), items, live, startable, [], Now, CancellationToken.None);

        Assert.Equal("window", idle.Reason);
        Assert.Equal("seven_day", idle.Window!.Window);
        Assert.Equal(0, idle.Window.Headroom, 6);
        Assert.Equal(Now.AddHours(20), idle.Window.ResetsAt);
        Assert.Equal((running, TimeSpan.FromMinutes(90)), (idle.Running.Single().Scope, idle.Running.Single().Age));
        Assert.Equal((new PoolScope("owner/repo", "next"), 7), (idle.Next!.Scope, idle.Next.Priority));
        Assert.Contains("0% left", idle.Why);
    }

    [Fact]
    public async Task With_room_in_the_window_the_reason_is_what_holds_the_items_or_none()
    {
        var resets = Now.AddHours(20);
        IReadOnlyList<(DateTimeOffset At, SubscriptionUsage Usage)> readings =
            [(Now.AddHours(-10), new SubscriptionUsage(SevenDay: new UsageWindow(0.20, resets))), (Now, new SubscriptionUsage(SevenDay: new UsageWindow(0.30, resets)))];
        PoolWorker[] workers = [new("w-done", new PoolScope("owner/repo", "x"), 0, Now.AddHours(-10), Now, "done")];
        var window = new PoolWindowCheck(_ => Task.FromResult(readings), _ => Task.FromResult<IReadOnlyList<PoolWorker>>(workers), (_, _) => Task.FromResult(false), _ => Task.FromResult(false), new FixedClock(Now));
        var items = new[] { Queued("a", "next", 0) };
        var startable = new[] { new PoolScope("owner/repo", "next") };

        var held = await PoolIdle.BuildAsync(window, items, [], startable, [new TriageHold("capacity", 1)], Now, CancellationToken.None);
        var clear = await PoolIdle.BuildAsync(window, items, [], startable, [], Now, CancellationToken.None);
        var empty = await PoolIdle.BuildAsync(window, [], [], [], [], Now, CancellationToken.None);

        Assert.Equal(["capacity", "none", "empty"], [held.Reason, clear.Reason, empty.Reason]);
        Assert.Null(held.Why);
    }
}
