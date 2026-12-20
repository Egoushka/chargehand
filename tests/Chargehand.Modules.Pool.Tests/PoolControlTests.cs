using Chargehand.Modules.Pool.Api;
using Xunit;

namespace Chargehand.Modules.Pool.Tests;

/// <summary>The owner's control of the pool: pause, ration, held areas, priority, run-now and the log of each change.</summary>
public sealed class PoolControlTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class Live
    {
        public int Count { get; set; }
    }

    private static PoolKit Kit(out Live live, int cores = 8)
    {
        var running = live = new Live();
        var holder = new PoolKit[1];
        Func<CancellationToken, Task<PoolControl>> control = ct => holder[0].Store.ControlAsync(ct);
        holder[0] = new PoolKit(new PauseCheck(control), new RationCheck(control, cores, _ => Task.FromResult(running.Count)));
        return holder[0];
    }

    [Fact]
    public async Task A_paused_pool_starts_nothing_and_the_queue_says_why_then_resumes()
    {
        using var kit = Kit(out _);
        await kit.AddAsync("docs", "one");

        await kit.Pool.SetControlAsync(true, false, null, "owner", None);
        var held = await kit.Pool.TickAsync(None);

        Assert.Equal("paused", held.Reason);
        Assert.Equal(PauseCheck.Reason, held.Detail);
        Assert.Empty(kit.Starter.Requests);
        Assert.All(await kit.Pool.ItemsAsync(null, None), item => Assert.Equal("paused", item.Reason));

        await kit.Pool.SetControlAsync(false, false, null, "owner", None);
        Assert.NotNull((await kit.Pool.TickAsync(None)).Worker);
    }

    [Theory]
    [InlineData(8, 50, 4)]
    [InlineData(8, 10, 0)]
    [InlineData(24, 100, 24)]
    [InlineData(3, 34, 1)]
    public void A_ration_allows_its_share_of_the_cores_rounded_down(int cores, int percent, int allowed) =>
        Assert.Equal(allowed, RationCheck.Allowed(cores, percent));

    [Fact]
    public async Task A_ration_holds_a_new_worker_once_the_allowed_ones_run_and_auto_adds_no_cap()
    {
        using var kit = Kit(out var live, cores: 8);
        await kit.AddAsync("docs", "one");
        await kit.Pool.SetControlAsync(null, true, 25, "owner", None);

        Assert.NotNull((await kit.Pool.TickAsync(None)).Worker);
        live.Count = 2;
        await kit.AddAsync("ci", "two");
        var held = await kit.Pool.TickAsync(None);

        Assert.Equal("ration", held.Reason);
        Assert.Equal("ration", (await kit.Pool.ItemsAsync(null, None)).Single(i => i.Area == "ci").Reason);

        await kit.Pool.SetControlAsync(null, true, null, "owner", None);
        Assert.NotNull((await kit.Pool.TickAsync(None)).Worker);
    }

    [Fact]
    public async Task A_setting_that_does_not_change_logs_nothing_and_each_change_logs_old_and_new()
    {
        using var kit = Kit(out _);

        await kit.Pool.SetControlAsync(true, true, 50, "owner", None);
        await kit.Pool.SetControlAsync(true, true, 50, "owner", None);
        await kit.Pool.SetControlAsync(false, true, null, "owner", None);

        var log = await kit.Pool.ControlLogAsync(10, None);

        Assert.Equal(
            [("ration_percent", "50%", "auto"), ("paused", "paused", "running"), ("ration_percent", "auto", "50%"), ("paused", "running", "paused")],
            log.Select(c => (c.Field, c.Old, c.New)));
        Assert.All(log, c => Assert.Equal("owner", c.Who));
    }

    [Fact]
    public async Task The_control_survives_a_reopen()
    {
        using var kit = Kit(out _);
        await kit.Pool.SetControlAsync(true, true, 25, "owner", None);

        kit.Reopen();

        Assert.Equal(new PoolControl(true, 25), await kit.Pool.ControlAsync(None));
    }

    [Fact]
    public async Task A_held_area_is_skipped_and_says_so_while_the_others_start_and_release_gives_it_back()
    {
        using var kit = new PoolKit();
        await kit.AddAsync("docs", "held one");
        await kit.AddAsync("ci", "free one");
        var docs = new PoolScope(PoolKit.RepositoryOf("docs"), "docs");

        Assert.True(await kit.Pool.HoldScopeAsync(docs, "owner", None));
        var tick = await kit.Pool.TickAsync(None);

        Assert.Equal("ci", tick.Scope!.Area);
        var held = (await kit.Pool.ItemsAsync(null, None)).Single(i => i.Area == "docs");
        Assert.Equal(SqlitePoolStore.OwnerHeldReason, held.Reason);
        Assert.Equal([docs], await kit.Pool.HeldScopesAsync(None));

        Assert.True(await kit.Pool.ReleaseScopeAsync(docs, "owner", None));
        Assert.Empty(await kit.Pool.HeldScopesAsync(None));
        Assert.Null((await kit.Pool.ItemsAsync(null, None)).Single(i => i.Area == "docs").Reason);
        Assert.Equal("docs", (await kit.Pool.TickAsync(None)).Scope!.Area);
    }

    [Fact]
    public async Task Holding_an_area_with_nothing_queued_is_refused_and_holding_twice_logs_once()
    {
        using var kit = new PoolKit();
        await kit.AddAsync("docs", "one");
        var docs = new PoolScope(PoolKit.RepositoryOf("docs"), "docs");

        Assert.False(await kit.Pool.HoldScopeAsync(new PoolScope("owner/none", "x"), "owner", None));
        Assert.True(await kit.Pool.HoldScopeAsync(docs, "owner", None));
        Assert.True(await kit.Pool.HoldScopeAsync(docs, "owner", None));

        Assert.Single(await kit.Pool.ControlLogAsync(10, None));
    }

    [Fact]
    public async Task Priority_moves_an_area_and_an_item_up_the_line_and_is_logged()
    {
        using var kit = new PoolKit();
        var first = await kit.AddAsync("docs", "low");
        await kit.AddAsync("ci", "other");

        Assert.Equal(1, await kit.Pool.SetScopePriorityAsync(new PoolScope(PoolKit.RepositoryOf("ci"), "ci"), 90, "owner", None));
        Assert.Equal("ci", (await kit.Pool.TickAsync(None)).Scope!.Area);

        Assert.True(await kit.Pool.SetItemPriorityAsync(first.Key, 95, "owner", None));
        Assert.False(await kit.Pool.SetItemPriorityAsync("no-such-key", 5, "owner", None));
        Assert.Equal(0, await kit.Pool.SetScopePriorityAsync(new PoolScope("owner/none", "x"), 5, "owner", None));
        Assert.Equal(95, (await kit.Pool.ItemsAsync(null, None)).Single(i => i.Key == first.Key).Priority);
        Assert.Equal(2, (await kit.Pool.ControlLogAsync(10, None)).Count);
    }

    [Fact]
    public async Task Run_now_starts_past_a_pause_a_zero_ration_and_a_hold()
    {
        using var kit = Kit(out _);
        await kit.AddAsync("docs", "one");
        var docs = new PoolScope(PoolKit.RepositoryOf("docs"), "docs");
        await kit.Pool.SetControlAsync(true, true, 0, "owner", None);
        await kit.Pool.HoldScopeAsync(docs, "owner", None);

        var result = await kit.Pool.RunNowAsync(docs, "owner", None);

        Assert.Equal(PoolRunNow.Started, result.Outcome);
        Assert.NotNull(result.Worker);
        Assert.Single(kit.Starter.Requests);
        Assert.Empty(await kit.Pool.HeldScopesAsync(None));
    }

    [Fact]
    public async Task Run_now_reports_the_starters_own_refusal_and_an_empty_scope()
    {
        using var kit = new PoolKit();
        await kit.AddAsync("docs", "one");
        kit.Starter.Refusal = "the account's dollar cap is spent";

        var refused = await kit.Pool.RunNowAsync(new PoolScope(PoolKit.RepositoryOf("docs"), "docs"), "owner", None);
        var empty = await kit.Pool.RunNowAsync(new PoolScope("owner/none", "x"), "owner", None);

        Assert.Equal(PoolRunNow.Refused, refused.Outcome);
        Assert.Contains("dollar cap", refused.Detail);
        Assert.Equal(PoolRunNow.NoQueuedItems, empty.Outcome);
    }

    [Fact]
    public async Task A_hold_outlives_its_items_and_can_still_be_released_and_a_new_item_in_a_held_area_says_so()
    {
        using var kit = new PoolKit();
        var only = await kit.AddAsync("docs", "one");
        var docs = new PoolScope(PoolKit.RepositoryOf("docs"), "docs");
        await kit.Pool.HoldScopeAsync(docs, "owner", None);
        await kit.Pool.CancelAsync(only.Key, "not needed", None);

        var later = await kit.AddAsync("docs", "two", repository: docs.Repository);

        Assert.Equal(SqlitePoolStore.OwnerHeldReason, (await kit.Pool.ItemsAsync(null, None)).Single(i => i.Key == later.Key).Reason);
        Assert.True(await kit.Pool.ReleaseScopeAsync(docs, "owner", None));
        Assert.Empty(await kit.Pool.HeldScopesAsync(None));

        await kit.Pool.CancelAsync(later.Key, "not needed", None);
        await kit.Pool.HoldScopeAsync(docs, "owner", None);
        Assert.False(await kit.Pool.ReleaseScopeAsync(new PoolScope("owner/none", "x"), "owner", None));
    }

    [Fact]
    public async Task Run_now_on_a_repository_with_a_live_worker_says_so()
    {
        using var kit = new PoolKit();
        await kit.AddAsync("docs", "one");
        Assert.NotNull((await kit.Pool.TickAsync(None)).Worker);
        await kit.AddAsync("docs", "two", repository: PoolKit.RepositoryOf("docs"));

        var result = await kit.Pool.RunNowAsync(new PoolScope(PoolKit.RepositoryOf("docs"), "docs"), "owner", None);

        Assert.Equal(PoolRunNow.WorkerLive, result.Outcome);
    }
}
