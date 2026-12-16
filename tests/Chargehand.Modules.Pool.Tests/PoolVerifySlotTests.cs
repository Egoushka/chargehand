using Chargehand.Modules.Pool.Api;

namespace Chargehand.Modules.Pool.Tests;

/// <summary>Issue 1305: a worker whose branch is pushed holds no model slot while chargehand's own verification runs.</summary>
public sealed class PoolVerifySlotTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>The model slots of the window, as few as one: holds every scope while any worker is live.</summary>
    private sealed class OneSlot : IPoolCheck
    {
        public Func<Task<int>> Live { get; set; } = () => Task.FromResult(0);

        public string Name => "slot";

        public async Task<string?> HoldAsync(PoolScope scope, CancellationToken ct) => await Live().ConfigureAwait(false) >= 1 ? "a worker holds the slot" : null;
    }

    private static PoolKit Kit()
    {
        OneSlot slot = new();
        PoolKit kit = new(slot);
        slot.Live = async () => (await kit.Pool.AllLiveWorkersAsync(None)).Count;
        return kit;
    }

    [Fact]
    public async Task A_queued_item_of_another_scope_starts_once_the_first_workers_branch_is_pushed()
    {
        using var kit = Kit();
        await kit.AddAsync("a", "first");
        await kit.AddAsync("b", "second");
        var worker = (await kit.Pool.TickAsync(None)).Worker!;
        Assert.Equal("slot", (await kit.Pool.TickAsync(None)).Reason);
        Assert.Single(kit.Starter.Requests);

        Assert.True(await kit.Pool.FreeSlotAsync(worker, None));

        var second = await kit.Pool.TickAsync(None);
        Assert.NotNull(second.Worker);
        Assert.Equal(new PoolScope(PoolKit.RepositoryOf("b"), "b"), kit.Starter.Requests[1].Scope);
    }

    [Fact]
    public async Task The_first_workers_items_stay_claimed_until_its_verification_ends_them()
    {
        using var kit = Kit();
        var item = await kit.AddAsync("a", "first");
        var worker = (await kit.Pool.TickAsync(None)).Worker!;

        await kit.Pool.FreeSlotAsync(worker, None);

        Assert.Equal(PoolStatus.Claimed, Assert.Single(await kit.Pool.ItemsAsync(null, None)).Status);
        var freed = await kit.Pool.WorkerAsync(worker, None);
        Assert.NotNull(freed!.ReleasedAt);
        Assert.Equal(SqlitePoolStore.VerifyingReason, freed.Reason);
        Assert.Empty(await kit.Pool.AllLiveWorkersAsync(None));

        await kit.Pool.DoneAsync([item.Key], null, None);
        Assert.True(await kit.Pool.ReleaseAsync(worker, null, None));
        Assert.Equal("done", (await kit.Pool.WorkerAsync(worker, None))!.Reason);
        Assert.Equal(PoolStatus.Done, Assert.Single(await kit.Pool.ItemsAsync(null, None)).Status);
    }

    [Fact]
    public async Task Freeing_a_slot_twice_or_for_a_released_worker_does_nothing()
    {
        using var kit = Kit();
        await kit.AddAsync("a", "first");
        var worker = (await kit.Pool.TickAsync(None)).Worker!;

        Assert.True(await kit.Pool.FreeSlotAsync(worker, None));
        Assert.False(await kit.Pool.FreeSlotAsync(worker, None));
        await kit.Pool.ReleaseAsync(worker, null, None);
        Assert.False(await kit.Pool.FreeSlotAsync(worker, None));
    }

    [Fact]
    public async Task A_restart_gives_a_verifying_workers_items_back_to_the_queue()
    {
        using var kit = Kit();
        await kit.AddAsync("a", "first");
        var worker = (await kit.Pool.TickAsync(None)).Worker!;
        await kit.Pool.FreeSlotAsync(worker, None);

        var lost = await kit.Pool.ReleaseLostAsync(new HashSet<string>(), None);

        Assert.Equal(1, lost);
        Assert.Equal(PoolStatus.Queued, Assert.Single(await kit.Pool.ItemsAsync(null, None)).Status);
        Assert.Equal("lost", (await kit.Pool.WorkerAsync(worker, None))!.Reason);
    }

    [Fact]
    public async Task A_restart_that_took_the_batch_up_again_keeps_the_verifying_worker()
    {
        using var kit = Kit();
        await kit.AddAsync("a", "first");
        var worker = (await kit.Pool.TickAsync(None)).Worker!;
        await kit.Pool.FreeSlotAsync(worker, None);

        var lost = await kit.Pool.ReleaseLostAsync(new HashSet<string> { worker }, None);

        Assert.Equal(0, lost);
        Assert.Equal(PoolStatus.Claimed, Assert.Single(await kit.Pool.ItemsAsync(null, None)).Status);
    }
}
