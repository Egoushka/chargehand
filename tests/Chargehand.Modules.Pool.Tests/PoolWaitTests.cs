using Chargehand.Modules.Pool.Api;

namespace Chargehand.Modules.Pool.Tests;

public sealed class PoolWaitTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly WaitCondition Merge = new("merge", "owner/repo#7");
    private static readonly ResumeCard Card = new("tests pass, submitted", "watch the merge, then deploy", "waiting on the merge");

    [Fact]
    public async Task A_waiting_item_frees_the_worker_and_keeps_no_model_running()
    {
        using var kit = new PoolKit();
        var (waiter, probe, planner) = Waiter(kit);
        var (worker, item) = await StartAsync(kit);

        Assert.Null(await waiter.DeclareAsync(worker, item.Key, Merge, Card, None));
        Assert.True(await kit.Pool.ReleaseAsync(worker, null, None));
        await waiter.CheckAsync(None);
        await waiter.CheckAsync(None);

        var stored = Assert.Single(await kit.Pool.ItemsAsync(null, None));
        Assert.Equal(PoolStatus.Waiting, stored.Status);
        Assert.Null(stored.Worker);
        Assert.All(await kit.Pool.WorkersAsync(None), w => Assert.NotNull(w.ReleasedAt));
        Assert.Equal(2, probe.Looks);
        Assert.Equal(0, planner.Calls);
        Assert.Single(kit.Starter.Requests);
        Assert.Equal("empty", (await kit.Pool.TickAsync(None)).Reason);
    }

    [Fact]
    public async Task A_result_queues_one_continuation_and_a_repeat_queues_none()
    {
        using var kit = new PoolKit();
        var (waiter, probe, planner) = Waiter(kit);
        var (worker, item) = await StartAsync(kit, issue: 41, size: "S");
        await waiter.DeclareAsync(worker, item.Key, Merge, Card, None);
        await kit.Pool.ReleaseAsync(worker, null, None);
        probe.Outcome = "merged";

        var first = await waiter.CheckAsync(None);
        var second = await waiter.CheckAsync(None);
        var third = await waiter.CheckAsync(None);

        var queued = Assert.Single(first);
        Assert.Empty(second);
        Assert.Empty(third);
        Assert.Equal(1, planner.Calls);
        Assert.Contains("merged", queued.Body, StringComparison.Ordinal);
        Assert.Equal(new PoolScope(PoolKit.RepositoryOf("docs"), "docs"), queued.Scope);
        Assert.Equal(41, queued.Issue);
        Assert.Equal("S", queued.Size);
        var all = await kit.Pool.ItemsAsync(null, None);
        Assert.Equal(PoolStatus.Done, all.Single(i => i.Key == item.Key).Status);
        Assert.Equal(PoolStatus.Queued, all.Single(i => i.Key == queued.Key).Status);
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task The_successor_takes_the_continuation_with_the_resume_card()
    {
        using var kit = new PoolKit();
        var (waiter, probe, _) = Waiter(kit);
        var (worker, item) = await StartAsync(kit);
        await waiter.DeclareAsync(worker, item.Key, Merge, Card, None);
        await kit.Pool.ReleaseAsync(worker, null, None);
        probe.Outcome = "merged";
        var queued = Assert.Single(await waiter.CheckAsync(None));

        var tick = await kit.Pool.TickAsync(None);

        Assert.NotNull(tick.Worker);
        var request = kit.Starter.Requests[^1];
        Assert.Equal(queued.Key, Assert.Single(request.Items).Key);
        Assert.Equal(Card.Left, request.Card?.Left);
    }

    [Fact]
    public async Task The_price_advice_goes_into_the_brief_and_a_planner_that_fails_still_queues()
    {
        using var kit = new PoolKit();
        var (waiter, probe, planner) = Waiter(kit);
        planner.Advice = new WakeAdvice(true, "warm cache, context 12,000 tokens");
        var (worker, item) = await StartAsync(kit);
        await waiter.DeclareAsync(worker, item.Key, Merge, Card, None);
        await kit.Pool.ReleaseAsync(worker, null, None);
        probe.Outcome = "merged";
        var resumed = Assert.Single(await waiter.CheckAsync(None));

        planner.Fail = true;
        await kit.AddAsync("docs", "second");
        var second = await kit.Pool.TickAsync(None);
        var item2 = kit.Starter.Requests[^1].Items.Single(i => i.Title == "second");
        Assert.Null(await waiter.DeclareAsync(second.Worker!, item2.Key, Merge with { Key = "owner/repo#8" }, Card, None));
        var failed = Assert.Single(await waiter.CheckAsync(None));

        Assert.Contains($"resume the worker {worker}", resumed.Body, StringComparison.Ordinal);
        Assert.Contains("warm cache", resumed.Body, StringComparison.Ordinal);
        Assert.Contains("no advice; start a fresh worker", failed.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wait_nobody_watches_is_refused_and_the_item_stays_claimed()
    {
        using var kit = new PoolKit();
        var (waiter, _, _) = Waiter(kit);
        var (worker, item) = await StartAsync(kit);

        var refusal = await waiter.DeclareAsync(worker, item.Key, new WaitCondition("deploy", "x"), Card, None);
        var stranger = await waiter.DeclareAsync("w-other", item.Key, Merge, Card, None);
        var malformed = await waiter.DeclareAsync(worker, item.Key, new WaitCondition("merge", "not a key"), Card, None);

        Assert.Equal("no_probe", refusal?.Code);
        Assert.Equal("no_probe", malformed?.Code);
        Assert.Equal("not_held", stranger?.Code);
        Assert.Equal(PoolStatus.Claimed, Assert.Single(await kit.Pool.ItemsAsync(null, None)).Status);
    }

    [Fact]
    public async Task An_item_marked_done_while_waiting_loses_its_wait()
    {
        using var kit = new PoolKit();
        var (waiter, probe, _) = Waiter(kit);
        var (worker, item) = await StartAsync(kit);
        Assert.Null(await waiter.DeclareAsync(worker, item.Key, Merge, Card, None));

        await kit.Pool.DoneAsync([item.Key], "withdrawn", None);
        probe.Outcome = "merged";

        Assert.Empty(await kit.Pool.WaitingAsync(None));
        Assert.Empty(await waiter.CheckAsync(None));
    }

    [Fact]
    public async Task A_probe_that_throws_leaves_the_wait_open()
    {
        using var kit = new PoolKit();
        var (waiter, probe, _) = Waiter(kit);
        var (worker, item) = await StartAsync(kit);
        await waiter.DeclareAsync(worker, item.Key, Merge, Card, None);
        probe.Throw = true;

        Assert.Empty(await waiter.CheckAsync(None));

        Assert.Equal(PoolStatus.Waiting, Assert.Single(await kit.Pool.ItemsAsync(null, None)).Status);
    }

    [Fact]
    public async Task A_look_that_times_out_leaves_the_wait_open_and_does_not_stop_the_pass()
    {
        using var kit = new PoolKit();
        var (waiter, probe, _) = Waiter(kit);
        var (worker, item) = await StartAsync(kit);
        await waiter.DeclareAsync(worker, item.Key, Merge, Card, None);
        probe.TimeOut = true;

        Assert.Empty(await waiter.CheckAsync(None));

        Assert.Equal(PoolStatus.Waiting, Assert.Single(await kit.Pool.ItemsAsync(null, None)).Status);
        probe.TimeOut = false;
        probe.Outcome = "merged";
        Assert.Single(await waiter.CheckAsync(None));
    }

    [Fact]
    public async Task A_wait_survives_a_restart_and_still_resolves_once()
    {
        using var kit = new PoolKit();
        var (waiter, probe, _) = Waiter(kit);
        var (worker, item) = await StartAsync(kit);
        await waiter.DeclareAsync(worker, item.Key, Merge, Card, None);
        kit.Reopen();
        probe.Outcome = "merged";
        var reopened = new PoolWaiter(kit.Pool, probe, new FakePlanner());

        Assert.Single(await reopened.CheckAsync(None));
        Assert.Empty(await reopened.CheckAsync(None));
    }

    private static (PoolWaiter Waiter, FakeProbe Probe, FakePlanner Planner) Waiter(PoolKit kit)
    {
        var probe = new FakeProbe();
        var planner = new FakePlanner();
        return (new PoolWaiter(kit.Pool, probe, planner), probe, planner);
    }

    private static async Task<(string Worker, PoolItem Item)> StartAsync(PoolKit kit, int? issue = null, string? size = null)
    {
        await kit.AddAsync("docs", "fix the docs", issue: issue, size: size);
        var tick = await kit.Pool.TickAsync(None);
        return (tick.Worker!, kit.Starter.Requests[^1].Items[0]);
    }

    private sealed class FakeProbe : IWaitProbe
    {
        public int Looks { get; private set; }

        public string? Outcome { get; set; }

        public bool Throw { get; set; }

        /// <summary>A look that timed out on its own limit throws a cancellation the caller did not ask for.</summary>
        public bool TimeOut { get; set; }

        public string? Problem(WaitCondition condition) =>
            condition.Kind is not ("merge" or "run") ? "no probe watches this kind of wait" : condition.Key.Contains('#', StringComparison.Ordinal) ? null : "a wait key is owner/repo#number";

        public Task<string?> OutcomeAsync(WaitCondition condition, CancellationToken ct)
        {
            Looks++;
            if (TimeOut)
                throw new OperationCanceledException("the look ran out of time");
            return Throw ? throw new InvalidOperationException("probe down") : Task.FromResult(Outcome);
        }
    }

    private sealed class FakePlanner : IWakePlanner
    {
        public int Calls { get; private set; }

        public WakeAdvice? Advice { get; set; }

        public bool Fail { get; set; }

        public Task<WakeAdvice?> AdviseAsync(string worker, CancellationToken ct)
        {
            Calls++;
            return Fail ? throw new InvalidOperationException("planner down") : Task.FromResult(Advice);
        }
    }
}
