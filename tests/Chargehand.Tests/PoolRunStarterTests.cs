using Chargehand.Automation;
using Chargehand.Contracts;
using Chargehand.Modules.Intake.Api;
using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public sealed class PoolRunStarterTests
{
    private static PoolItem Item(string title, int? issue = null, string? size = null) =>
        new("k-" + title, "enqueue", "owner/app", "docs", title, "body", 0, null, DateTimeOffset.UnixEpoch, PoolStatus.Queued, null, null, null, null, issue, size);

    [Theory]
    [InlineData("S", 3)]
    [InlineData("M", 6)]
    [InlineData(null, 6)]
    [InlineData("L", 12)]
    public void Hand_offs_by_size(string? size, int expected) => Assert.Equal(expected, PoolRunStarter.MaxHandOffsFor(size));

    [Fact]
    public void Goal_says_fixes_the_issue()
    {
        var request = new PoolStartRequest(new PoolScope("owner/app", "docs"), "w1", [Item("One", issue: 12), Item("Two")], null);
        Assert.EndsWith("Fixes #12.\n", PoolRunStarter.Goal(request));
        Assert.DoesNotContain("Fixes", PoolRunStarter.Goal(request with { Items = [Item("Two")] }));
    }

    [Fact]
    public void The_largest_size_of_a_batch_wins()
    {
        Assert.Equal("L", PoolRunStarter.LargestSize([Item("a", size: "S"), Item("b", size: "L"), Item("c")]));
        Assert.Equal("S", PoolRunStarter.LargestSize([Item("a", size: "S")]));
        Assert.Null(PoolRunStarter.LargestSize([Item("a")]));
    }

    [Fact]
    public async Task A_lost_run_counts_as_a_breaker_failure()
    {
        var breaker = new PoolBreakerCheck(null, TimeProvider.System);
        var scope = new PoolScope("owner/app", "docs");
        Assert.True(PoolRunStarter.CountsAsFailure(null));
        for (var i = 0; i < PoolBreakerCheck.Failures; i++)
            breaker.Finished(scope.Repository, PoolRunStarter.CountsAsFailure(null));
        Assert.NotNull(await breaker.HoldAsync(scope, CancellationToken.None));
    }

    private static ResultContract Result(ResultStatus status, ResultError? error = null) =>
        new("result/v1", "run-1", "driven", new string('0', 32), new PromptChain([], new AsSent("v", "driven", "batch", "2026-12-17")), status, "summary", [], [], [], [],
            ResultConfidence.None, new Usage(0, 0, 0, 0, null), error);

    [Fact]
    public void A_pool_item_that_failed_carries_its_first_error_text_in_its_done_reason()
    {
        Assert.Equal("failed: lost", PoolRunStarter.DoneReason(null));
        Assert.Null(PoolRunStarter.DoneReason(Result(ResultStatus.Completed)));
        Assert.Equal("failed: could not fetch workspace/wheelhouse: terminal prompts disabled",
            PoolRunStarter.DoneReason(Result(ResultStatus.Failed, new ResultError(ErrorCode.CheckoutInvalid, "could not fetch workspace/wheelhouse: terminal prompts disabled", false))));
        Assert.Equal("failed: failed", PoolRunStarter.DoneReason(Result(ResultStatus.Failed, new ResultError(ErrorCode.Internal, "", false))));
        Assert.Equal("failed: denied", PoolRunStarter.DoneReason(Result(ResultStatus.Denied)));
        Assert.Equal("failed: needsinput", PoolRunStarter.DoneReason(Result(ResultStatus.NeedsInput)));
    }

    [Fact]
    public void A_run_without_a_worker_row_answers_with_its_summary_and_a_lost_run_with_none()
    {
        Assert.Equal("summary", PoolRunStarter.ShortResult(Result(ResultStatus.Completed), "w-1"));
        Assert.Null(PoolRunStarter.ShortResult(null, "w-1"));
    }

    /// <summary>2026-12-14: the pool starter fetched a read-only mount with no managed clones, so a wheelhouse or workspace scope started from the commit the mount last had and logged "could not fetch" about 4000 times in 12 hours.</summary>
    [Fact]
    public async Task A_scope_on_a_read_only_mount_starts_from_the_managed_clone_at_a_fresh_commit()
    {
        using var dir = new TempDir();
        var clones = new ManagedClones(Path.Combine(dir.Path, "repos"), (_, _, _) => Task.FromResult("ghs_secrettoken"));
        Directory.CreateDirectory(Path.Combine(clones.PathOf("owner/app"), ".git"));
        var heads = new FakeHeads();
        heads.ReadOnly["/srv/repos/app"] = new ReadOnlyCheckoutException("Read-only file system", "https://github.example.test/owner/app.git", "1111111aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        List<string> lines = [];
        var starter = new PoolRunStarter(null!, null, null, null!, new TaskPoolSettings(), lines.Add, heads: heads, clones: clones);

        var at = await starter.CheckoutAsync("owner/app", new AutomationRepository("/srv/repos/app"), default);

        Assert.Equal(new RepositoryRef(clones.PathOf("owner/app"), heads.Commit), at);
        Assert.DoesNotContain(lines, l => l.Contains("could not fetch", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_read_only_mount_with_no_clones_starts_from_its_own_commit_and_says_so()
    {
        var heads = new FakeHeads();
        heads.ReadOnly["/srv/repos/app"] = new ReadOnlyCheckoutException("Read-only file system", "https://github.example.test/owner/app.git", "1111111aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa");
        List<string> lines = [];
        var starter = new PoolRunStarter(null!, null, null, null!, new TaskPoolSettings(), lines.Add, heads: heads);

        var at = await starter.CheckoutAsync("owner/app", new AutomationRepository("/srv/repos/app"), default);

        Assert.Equal(new RepositoryRef("/srv/repos/app", "1111111aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"), at);
        Assert.Contains(lines, l => l.Contains("cannot be written", StringComparison.Ordinal));
    }

    private sealed class AcceptingStarter : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private static async Task<(TaskPool Pool, string Worker)> StartedAsync(string directory)
    {
        var pool = new TaskPool(SqlitePoolStore.Open(Path.Combine(directory, "pool.db")), new TaskPoolSettings(), [], new AcceptingStarter(), TimeProvider.System);
        Assert.Null((await pool.EnqueueAsync(new EnqueueRequest("owner/app", "docs", "One", "body", 0, null), default)).Refusal);
        return (pool, (await pool.TickAsync(default)).Worker!);
    }

    [Fact]
    public async Task A_workers_slot_is_freed_when_its_run_starts_verifying_and_not_before()
    {
        using var dir = new TempDir();
        var (pool, worker) = await StartedAsync(dir.Path);
        using var run = new RunHandle("run-1", CancellationToken.None) { IsBatch = true };
        var watching = PoolRunStarter.FreeOnVerifyAsync(run, pool, worker, _ => { });

        run.Publish(RunStatus.Of("run-1", RunState.Running, RunEventKind.Plan));
        Assert.Single(await pool.AllLiveWorkersAsync(default));

        run.Publish(RunStatus.Of("run-1", RunState.Running, RunEventKind.VerifyStarted));
        await watching.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(await pool.AllLiveWorkersAsync(default));
        Assert.Equal(SqlitePoolStore.VerifyingReason, (await pool.WorkerAsync(worker, default))!.Reason);
        Assert.Equal(PoolStatus.Claimed, Assert.Single(await pool.ItemsAsync(null, default)).Status);
    }

    [Fact]
    public async Task A_resumed_worker_answers_for_every_area_it_claimed_not_only_its_own()
    {
        using var dir = new TempDir();
        using var store = SqlitePoolStore.Open(Path.Combine(dir.Path, "pool.db"));
        var pool = new TaskPool(store, new TaskPoolSettings(), [], new AcceptingStarter(), TimeProvider.System);
        foreach (var area in new[] { "docs", "api" })
            Assert.Null((await pool.EnqueueAsync(new EnqueueRequest("owner/app", area, area, "body", 0, null), default)).Refusal);
        var worker = (await pool.WorkerAsync((await pool.TickAsync(default)).Worker!, default))!;

        var held = await PoolRunStarter.HeldAsync(pool, worker, default);

        Assert.Equal(["docs", "api"], held.Select(i => i.Area));
    }

    [Fact]
    public async Task A_run_that_ends_without_verifying_leaves_its_slot_to_the_release()
    {
        using var dir = new TempDir();
        var (pool, worker) = await StartedAsync(dir.Path);
        using var run = new RunHandle("run-2", CancellationToken.None) { IsBatch = true };
        var watching = PoolRunStarter.FreeOnVerifyAsync(run, pool, worker, _ => { });

        run.Fail(new InvalidOperationException("the run was lost"));
        await watching.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Single(await pool.AllLiveWorkersAsync(default));
    }

    [Fact]
    public void After_a_restart_a_worker_that_was_verifying_is_still_a_resumed_batchs_worker()
    {
        var scope = new PoolScope("owner/app", "docs");
        PoolWorker Worker(string id, string reason) => new(id, scope, 0, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, reason);
        using var resumed = new RunHandle("run-3", CancellationToken.None) { IsBatch = true, ResumedTasks = ["w-verifying", "w-done"] };

        var found = PoolRunStarter.Resumed([resumed], [Worker("w-verifying", SqlitePoolStore.VerifyingReason), Worker("w-done", "done")]);

        Assert.Equal("w-verifying", Assert.Single(found).Worker.Id);
    }
}
