using Chargehand.Kernel;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Modules.Pool.Tests;

public sealed class PoolRoomTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task At_load1_at_or_above_cores_no_builder_starts_and_a_research_item_still_does()
    {
        var profiles = new WorkerKindProfiles(new Dictionary<string, WorkerKindProfile>(StringComparer.Ordinal) { ["builder"] = new WorkerKindProfile(Width: 1) });
        var cpu = new CpuRoomCheck(new FakeLoadProbe(new LoadReading(Used: 4, Capacity: 4)), profiles);
        using var kit = new PoolKit(cpu);
        await kit.AddAsync("builder", "build it");
        await kit.AddAsync("research", "look into it");

        var tick = await kit.Pool.TickAsync(None);

        Assert.Equal(new PoolScope("owner/repo", "research"), tick.Scope);
        Assert.NotNull(tick.Worker);
        var held = Assert.Single(await kit.Pool.ItemsAsync(new PoolScope("owner/repo", "builder"), None));
        Assert.Equal((PoolStatus.Queued, "cpu"), (held.Status, held.Reason));
    }

    [Fact]
    public async Task Memory_room_check_holds_a_kind_whose_measured_rss_would_not_fit()
    {
        var profiles = new WorkerKindProfiles(new Dictionary<string, WorkerKindProfile>(StringComparer.Ordinal) { ["builder"] = new WorkerKindProfile(PeakRssBytes: 2_000_000_000) });
        var memory = new MemoryRoomCheck(new FakeMemoryRoomProbe(1_000_000_000), profiles);
        using var kit = new PoolKit(memory);
        await kit.AddAsync("builder", "build it");

        var tick = await kit.Pool.TickAsync(None);

        Assert.Null(tick.Worker);
        Assert.Equal("memory", tick.Reason);
        var held = Assert.Single(await kit.Pool.ItemsAsync(null, None));
        Assert.Equal((PoolStatus.Queued, "memory"), (held.Status, held.Reason));
    }

    [Fact]
    public async Task Age_lets_an_old_low_priority_item_overtake_a_newer_higher_priority_one_once_its_wait_exceeds_the_gap()
    {
        using var kit = new PoolKit();
        await kit.AddAsync("old", "old");
        kit.Time.Advance(TimeSpan.FromHours(6));
        await kit.AddAsync("new", "new", priority: 5);

        await kit.Pool.TickAsync(None);
        await kit.Pool.TickAsync(None);

        Assert.Equal(["old", "new"], kit.Starter.Requests.Select(r => r.Scope.Area));
    }

    [Fact]
    public void No_numeric_worker_cap_exists_in_task_pool_settings()
    {
        var names = typeof(TaskPoolSettings).GetProperties().Select(p => p.Name);

        Assert.DoesNotContain(names, n => n.Contains("Worker", StringComparison.OrdinalIgnoreCase) && n != "WorkerTokens");
    }
}

internal sealed class FakeLoadProbe(LoadReading? reading) : ILoadProbe
{
    public string Name => "load";

    public ValueTask<LoadReading?> ReadAsync(CancellationToken ct) => ValueTask.FromResult(reading);
}

internal sealed class FakeMemoryRoomProbe(long? available) : IMemoryRoomProbe
{
    public Task<long?> MemAvailableBytesAsync(CancellationToken ct) => Task.FromResult(available);
}
