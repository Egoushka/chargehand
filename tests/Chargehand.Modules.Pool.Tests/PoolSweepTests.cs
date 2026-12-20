using Chargehand.Modules.Pool.Api;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Chargehand.Modules.Pool.Tests;

public sealed class PoolSweepTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_cancelled_queued_item_keeps_its_reason_and_time_and_never_starts()
    {
        using var kit = new PoolKit();
        var item = await kit.AddAsync("a", "obsolete");
        var at = kit.Time.GetUtcNow();

        var result = await kit.Pool.CancelAsync(item.Key, "superseded by the rewrite", None);
        var tick = await kit.Pool.TickAsync(None);
        var read = (await kit.Pool.ItemAsync(item.Key, None))!;

        Assert.Equal(PoolCancel.Cancelled, result.Outcome);
        Assert.Equal(PoolStatus.Cancelled, read.Status);
        Assert.Equal("superseded by the rewrite", read.Reason);
        Assert.Equal(at, read.DoneAt);
        Assert.Null(tick.Worker);
        Assert.Empty(kit.Starter.Requests);
        Assert.Equal(PoolCancel.AlreadyCancelled, (await kit.Pool.CancelAsync(item.Key, "again", None)).Outcome);
        Assert.Equal("superseded by the rewrite", (await kit.Pool.ItemAsync(item.Key, None))!.Reason);
        Assert.Equal(PoolCancel.Unknown, (await kit.Pool.CancelAsync("nope", "x", None)).Outcome);
    }

    [Fact]
    public async Task A_claimed_item_is_refused_and_the_refusal_names_its_worker()
    {
        using var kit = new PoolKit();
        var item = await kit.AddAsync("a", "in hand");
        var worker = (await kit.Pool.TickAsync(None)).Worker!;

        var result = await kit.Pool.CancelAsync(item.Key, "no longer wanted", None);

        Assert.Equal(PoolCancel.NotQueued, result.Outcome);
        Assert.Equal(worker, result.Worker);
        Assert.Equal(PoolStatus.Claimed, (await kit.Pool.ItemAsync(item.Key, None))!.Status);
    }

    [Fact]
    public async Task A_closed_issue_is_retired_even_while_a_failing_check_holds_its_scope()
    {
        using var kit = new PoolKit();
        var held = new FakeCheck("capacity") { Detail = "no free core" };
        var facts = new FixedFacts(new() { [1] = new IssueFact(false, null), [2] = new IssueFact(true, null) });
        var pool = Pool(kit, facts, held);
        var closed = await kit.AddAsync("issue-1", "closed one", issue: 1);
        var open = await kit.AddAsync("issue-2", "open one", issue: 2);

        var tick = await pool.TickAsync(None);

        Assert.Equal("capacity", tick.Reason);
        var read = (await pool.ItemAsync(closed.Key, None))!;
        Assert.Equal(PoolStatus.Cancelled, read.Status);
        Assert.Equal(SqlitePoolStore.IssueClosedReason, read.Reason);
        Assert.Equal(PoolStatus.Queued, (await pool.ItemAsync(open.Key, None))!.Status);
        Assert.Empty(kit.Starter.Requests);
    }

    [Fact]
    public async Task An_item_whose_issue_has_an_open_or_merged_closing_pull_request_is_retired_as_built_elsewhere()
    {
        using var kit = new PoolKit();
        var facts = new FixedFacts(new() { [1] = new IssueFact(true, 77), [2] = new IssueFact(true, null) });
        var pool = Pool(kit, facts, new FakeCheck("capacity") { Detail = "held" });
        var built = await kit.AddAsync("issue-1", "built by hand", issue: 1);
        var free = await kit.AddAsync("issue-2", "still open", issue: 2);

        await pool.TickAsync(None);

        var read = (await pool.ItemAsync(built.Key, None))!;
        Assert.Equal(PoolStatus.Cancelled, read.Status);
        Assert.Equal("built elsewhere: pull request #77 closes the issue", read.Reason);
        Assert.Equal(PoolStatus.Queued, (await pool.ItemAsync(free.Key, None))!.Status);
    }

    [Fact]
    public async Task An_item_with_no_issue_is_never_touched()
    {
        using var kit = new PoolKit();
        var facts = new FixedFacts([]);
        var pool = Pool(kit, facts, new FakeCheck("capacity") { Detail = "held" });
        var item = await kit.AddAsync("a", "no issue");

        await pool.TickAsync(None);

        Assert.Equal(PoolStatus.Queued, (await pool.ItemAsync(item.Key, None))!.Status);
        Assert.Equal(0, facts.Reads);
    }

    [Fact]
    public async Task An_unreadable_repository_leaves_its_items_alone()
    {
        using var kit = new PoolKit();
        var pool = Pool(kit, new FixedFacts(null), new FakeCheck("capacity") { Detail = "held" });
        var item = await kit.AddAsync("issue-1", "one", issue: 1);

        await pool.TickAsync(None);

        Assert.Equal(PoolStatus.Queued, (await pool.ItemAsync(item.Key, None))!.Status);
    }

    [Fact]
    public async Task Work_a_worker_already_started_is_not_called_built_elsewhere_but_a_closed_issue_still_retires_it()
    {
        using var kit = new PoolKit();
        var started = await kit.AddAsync("issue-3", "its own pull request", pullRequest: 5, issue: 3);
        var worker = (await kit.Pool.TickAsync(None)).Worker!;
        Assert.Equal(PoolStatus.Claimed, (await kit.Pool.ItemAsync(started.Key, None))!.Status);
        await kit.Pool.ReleaseAsync(worker, new ResumeCard("half", "the rest", "the ceiling"), None);
        Assert.Equal(PoolStatus.Queued, (await kit.Pool.ItemAsync(started.Key, None))!.Status);
        var untouched = await kit.AddAsync("issue-1", "never started", issue: 1);

        var facts = new FixedFacts(new() { [1] = new IssueFact(true, 9), [3] = new IssueFact(true, 9) });
        var pool = Pool(kit, facts, new FakeCheck("capacity") { Detail = "held" });
        await pool.TickAsync(None);

        Assert.Equal(PoolStatus.Queued, (await pool.ItemAsync(started.Key, None))!.Status);
        Assert.Equal(PoolStatus.Cancelled, (await pool.ItemAsync(untouched.Key, None))!.Status);

        facts.Known = new() { [3] = new IssueFact(false, null) };
        await pool.TickAsync(None);

        var read = (await pool.ItemAsync(started.Key, None))!;
        Assert.Equal(PoolStatus.Cancelled, read.Status);
        Assert.Equal(SqlitePoolStore.IssueClosedReason, read.Reason);
    }

    [Fact]
    public async Task The_retired_list_reads_what_left_the_queue_with_why()
    {
        using var kit = new PoolKit();
        var one = await kit.AddAsync("a", "cancelled by hand");
        var two = await kit.AddAsync("b", "still waiting");
        var since = kit.Time.GetUtcNow().AddMinutes(-5);
        await kit.Pool.CancelAsync(one.Key, "not needed", None);

        var retired = await kit.Pool.RetiredSinceAsync(since, 50, None);

        var row = Assert.Single(retired);
        Assert.Equal(one.Key, row.Key);
        Assert.Equal("not needed", row.Reason);
        Assert.Equal(kit.Time.GetUtcNow(), row.At);
        Assert.Empty(await kit.Pool.RetiredSinceAsync(kit.Time.GetUtcNow().AddMinutes(1), 50, None));
        Assert.Equal(PoolStatus.Queued, (await kit.Pool.ItemAsync(two.Key, None))!.Status);
        Assert.DoesNotContain(await kit.Pool.OpenAndDoneSinceAsync(since, None), i => i.Key == one.Key && i.Status != PoolStatus.Cancelled);
    }

    [Fact]
    public async Task Two_processes_opening_a_version_five_file_at_once_both_get_the_current_version()
    {
        using var kit = new PoolKit();
        var item = await kit.AddAsync("a", "kept");
        kit.Store.Dispose();
        using (var raw = new SqliteConnection($"Data Source={kit.DbPath};Pooling=False"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "ALTER TABLE items DROP COLUMN claims; PRAGMA user_version=5;";
            cmd.ExecuteNonQuery();
        }

        var opens = Enumerable.Range(0, 6).Select(_ => Task.Run(() => SqlitePoolStore.Open(kit.DbPath))).ToArray();
        var stores = await Task.WhenAll(opens);
        try
        {
            Assert.All(stores, s => Assert.NotNull(s));
            Assert.Equal(PoolStatus.Queued, (await stores[0].ItemAsync(item.Key, None))!.Status);
        }
        finally
        {
            foreach (var store in stores)
                store.Dispose();
        }

        using var check = new SqliteConnection($"Data Source={kit.DbPath};Pooling=False");
        check.Open();
        using var read = check.CreateCommand();
        read.CommandText = "PRAGMA user_version;";
        Assert.Equal((long)SqlitePoolStore.Version, (long)read.ExecuteScalar()!);
        kit.Reopen();
    }

    private static TaskPool Pool(PoolKit kit, IIssueFacts facts, params IPoolCheck[] checks) =>
        new(kit.Store, kit.Settings, checks, kit.Starter, kit.Time, new PoolSweep(kit.Store, facts, kit.Time));

    private sealed class FixedFacts(Dictionary<int, IssueFact>? known) : IIssueFacts
    {
        public Dictionary<int, IssueFact>? Known { get; set; } = known;

        public int Reads { get; private set; }

        public Task<IReadOnlyDictionary<int, IssueFact>?> ReadAsync(string repository, IReadOnlyCollection<int> issues, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult<IReadOnlyDictionary<int, IssueFact>?>(Known);
        }
    }
}
