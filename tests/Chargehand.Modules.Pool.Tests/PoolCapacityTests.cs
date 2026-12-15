using Chargehand.Modules.Pool.Api;
using Xunit;

namespace Chargehand.Modules.Pool.Tests;

public sealed class PoolCapacityTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public void The_decisions_valve_is_off_unless_the_profile_sets_it()
    {
        Assert.Null(new TaskPoolSettings().MaxOpenDecisions);
        Assert.Empty(new TaskPoolSettings().Problems());
        Assert.Single(new TaskPoolSettings(MaxOpenDecisions: -1).Problems());
    }

    [Fact]
    public async Task A_long_queue_in_many_areas_starts_one_worker_per_free_core_never_all_at_once()
    {
        double load = 23.5;
        var started = 0;
        using var kit = new PoolKit(new CapacityCheck(() => load, 24, _ => Task.FromResult(started)));
        for (var i = 0; i < 275; i++)
            await kit.AddAsync($"area-{i}", $"item {i}");

        var held = await kit.Pool.TickAsync(None);

        Assert.Equal("capacity", held.Reason);
        Assert.True(held.Stops);
        Assert.Empty(kit.Starter.Requests);
        Assert.All(await kit.Pool.ItemsAsync(null, None), item => Assert.Equal("capacity", item.Reason));

        load = 20;
        var first = await kit.Pool.TickAsync(None);
        started = 1;
        load = 22.5;
        var settling = await kit.Pool.TickAsync(None);
        started = 0;
        load = 22;
        var second = await kit.Pool.TickAsync(None);

        Assert.NotNull(first.Worker);
        Assert.Equal("capacity", settling.Reason);
        Assert.NotNull(second.Worker);
        Assert.Equal(2, kit.Starter.Requests.Count);
    }

    [Fact]
    public async Task A_busy_host_holds_only_while_the_pool_has_a_worker_live_to_wait_for()
    {
        var live = 0;
        using var kit = new PoolKit(new CapacityCheck(() => 50, 24, _ => Task.FromResult(0), _ => Task.FromResult(live)));
        await kit.AddAsync("area-a", "item a");
        await kit.AddAsync("area-b", "item b");

        var alone = await kit.Pool.TickAsync(None);
        live = 1;
        var throttled = await kit.Pool.TickAsync(None);

        Assert.NotNull(alone.Worker);
        Assert.Equal("capacity", throttled.Reason);
    }

    [Fact]
    public async Task A_global_hold_that_stands_is_written_once_for_the_whole_queue()
    {
        using var kit = new PoolKit(new DecisionsCheck(_ => Task.FromResult(9), 5));
        for (var i = 0; i < 50; i++)
            await kit.AddAsync($"area-{i}", $"item {i}");

        var one = await kit.Pool.TickAsync(None);
        var two = await kit.Pool.TickAsync(None);

        Assert.Equal("decisions", one.Reason);
        Assert.Equal("decisions", two.Reason);
        Assert.All(await kit.Pool.ItemsAsync(null, None), item => Assert.Equal("decisions", item.Reason));
        Assert.Empty(kit.Starter.Requests);
    }

    [Fact]
    public async Task A_scope_the_starter_refuses_is_not_retried_while_a_global_hold_stands()
    {
        using var kit = new PoolKit(new CapacityCheck(() => 24, 24, _ => Task.FromResult(0)));
        await kit.AddAsync("a", "one");
        var tick = await kit.Pool.TickAsync(None);

        Assert.Equal("capacity", tick.Reason);
        Assert.Contains("0 of 24 cores free", tick.Detail, StringComparison.Ordinal);
        Assert.Empty(kit.Starter.Requests);
        Assert.Empty(await kit.Pool.WorkersAsync(None));
    }
}
