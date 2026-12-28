using Chargehand.Contracts;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Pool.Api;
using Chargehand.Modules.Tasks.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>What the pool screen reads beside the counts: the line between quiet and stuck, the links of an item and why a scope did not start.</summary>
public sealed class PoolLineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static RunStatus Event(RunEventKind kind, double second, string task = "w-1") =>
        RunStatus.Of("run-1", RunState.Running, kind) with { TaskId = task, At = T0.AddSeconds(second), Tokens = kind is RunEventKind.SessionProgress ? 10 : null };

    [Fact]
    public void The_quiet_line_is_taken_from_the_silences_sessions_came_back_from()
    {
        // 100 silences of 1 to 100 seconds, one after the other.
        var second = 0.0;
        var events = new List<RunStatus> { Event(RunEventKind.SessionProgress, 0) };
        for (var silence = 1; silence <= 100; silence++)
            events.Add(Event(RunEventKind.SessionProgress, second += silence));

        Assert.Equal(new PoolQuietLine(90, 99, 100), PoolQuiet.Of([events]));
        Assert.Null(PoolQuiet.Of([events[..^1]]));
    }

    [Fact]
    public void Time_outside_the_session_is_not_a_silence()
    {
        List<RunStatus> events = [Event(RunEventKind.SessionProgress, 0)];
        for (var i = 1; i <= 100; i++)
            events.Add(Event(RunEventKind.SessionProgress, i * 10));
        events.Add(Event(RunEventKind.VerifyStarted, 1_010));
        events.Add(Event(RunEventKind.ContainerStarted, 90_000));
        events.Add(Event(RunEventKind.SessionProgress, 90_010));

        Assert.Equal(new PoolQuietLine(10, 10, 100), PoolQuiet.Of([events]));
    }

    [Fact]
    public async Task The_records_are_read_in_the_background_and_no_line_is_given_until_then()
    {
        var root = Directory.CreateTempSubdirectory("pool-quiet-");
        try
        {
            root.CreateSubdirectory("run-1");
            var events = Enumerable.Range(0, 101).Select(i => Event(RunEventKind.SessionProgress, i * 5)).ToList();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var quiet = new PoolQuiet(root.FullName, _ =>
            {
                release.Task.GetAwaiter().GetResult();
                return events;
            }, TimeProvider.System);

            Assert.Null(quiet.Line);
            release.SetResult();
            await quiet.Refreshing.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(new PoolQuietLine(5, 5, 100), quiet.Line);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_retried_batch_whose_worker_the_pool_released_is_listed_as_other_work_and_marked()
    {
        OpenBatch Batch(string id, string text, string task) => new(id, T0, "trace", new RunRequest("request/v1", text, new RequestContext(false, "driven", Repository: new RepositoryRef("/srv/repos/app", "c")),
            Driven: new RequestDriven([new DrivenTask(task, Goal: "Fix it", Title: "Answer 404 for a missing user")])), [new TaskEntry(task, null, "Fix it")], []);
        using var retried = new RunHandle("run-2", CancellationToken.None) { IsBatch = true };
        retried.Publish(Event(RunEventKind.SessionProgress, 5) with { RunId = "run-2" });
        using var review = new RunHandle("run-3", CancellationToken.None) { ParentRunId = "run-2" };
        using var ended = new RunHandle("run-4", CancellationToken.None);
        ended.Complete(null!);

        var others = PoolOtherRuns.Of([Batch("run-1", "Pool: example/app api.", "w-9"), Batch("run-2", "Retry of run-0/w-1.", "w-1")], [retried, review, ended],
            new HashSet<string>(StringComparer.Ordinal) { "w-9" }, ["example/app"]);

        var batch = Assert.Single(others, o => o.Kind == "batch");
        Assert.Equal(("run-2", "run-0/w-1", "example/app", "Answer 404 for a missing user", 10L), (batch.RunId, batch.RetryOf, batch.Repository, batch.Title, batch.Reading?.Tokens));
        Assert.Equal("w-1", batch.TaskId);
        Assert.Equal("run-2", Assert.Single(others, o => o.Kind == "single").ParentRunId);
    }

    [Theory]
    [InlineData("/srv/repos/app", "example/app")]
    [InlineData("/srv/work/.checkouts/app-one-72ab6dfd/69dfed8c5", "example/app-one")]
    [InlineData("/srv/repos/unknown", null)]
    [InlineData(null, null)]
    public void A_checkout_is_named_by_its_repository_and_its_path_is_never_shown(string? path, string? name) =>
        Assert.Equal(name, PoolOtherRuns.NameOf(path, ["example/app", "example/app-one"]));

    [Fact]
    public void A_reading_names_the_run_its_milestone_its_model_and_when_it_last_moved()
    {
        using var run = new RunHandle("run-1", CancellationToken.None) { IsBatch = true };
        run.Publish(Event(RunEventKind.ContainerStarted, 0) with { Model = "provider/model" });
        run.Publish(Event(RunEventKind.SessionProgress, 5));
        run.Publish(Event(RunEventKind.SessionProgress, 65));
        // The runner does not answer: a note without numbers, not a sign of life.
        run.Publish(Event(RunEventKind.SessionProgress, 200) with { Tokens = null });

        var reading = PoolLive.Readings([run])["w-1"];

        Assert.Equal("run-1", reading.RunId);
        Assert.Equal(RunEventKind.ContainerStarted, reading.Phase);
        Assert.Equal("provider/model", reading.Model);
        Assert.Equal(T0.AddSeconds(65), reading.LastAt);
        Assert.Equal([T0.AddSeconds(5), T0.AddSeconds(65)], reading.Beats);
    }

    [Fact]
    public async Task A_finished_item_links_to_its_own_run_and_pull_request_and_a_worker_being_checked_stays_listed()
    {
        await using var rig = await ConsoleRig.StartAsync(pool: dir => new TaskPoolSettings(Database: Path.Combine(dir, "pool.db")));
        using var store = SqlitePoolStore.Open(Path.Combine(rig.Root, "pool.db"));
        var pool = new TaskPool(store, new TaskPoolSettings(), [], new Starter(null), rig.Clock);
        var first = await pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "One", "body", 0, null), default);
        var worker = (await pool.TickAsync(default)).Worker!;
        var item = Assert.Single(await pool.ItemsAsync(null, default));
        await PoolJobLinks.RunAsync(pool, [item], "run-1", _ => { });

        await pool.FreeSlotAsync(worker, default);
        var line = await ConsoleRig.Get(rig.Owner, "/v1/pool/items");
        Assert.Empty(line.GetProperty("workers").EnumerateArray());
        Assert.Equal(worker, Assert.Single(line.GetProperty("finishing").EnumerateArray()).GetProperty("id").GetString());

        await PoolJobLinks.OutcomeAsync(pool, [item], [RunStatus.Of("run-1", RunState.Running, RunEventKind.PrOpened) with { PrUrl = "https://github.com/owner/repo/pull/7" }], _ => { });
        await pool.EndAsync(worker, [item.Key], null, default);
        line = await ConsoleRig.Get(rig.Owner, "/v1/pool/items");
        Assert.Empty(line.GetProperty("finishing").EnumerateArray());
        var done = Assert.Single(line.GetProperty("done").EnumerateArray());
        Assert.Equal("run-1", done.GetProperty("run_id").GetString());
        Assert.Equal("owner/repo#7", done.GetProperty("opened").GetString());
        Assert.Null(first.Refusal);
    }

    [Fact]
    public async Task The_last_refusal_of_a_scope_is_kept_in_its_own_words_until_it_starts()
    {
        var dir = Directory.CreateTempSubdirectory("pool-holds-");
        try
        {
            using var store = SqlitePoolStore.Open(Path.Combine(dir.FullName, "pool.db"));
            var starter = new Starter("the checkout has no commit");
            var pool = new TaskPool(store, new TaskPoolSettings(), [], starter, TimeProvider.System);
            Assert.Null((await pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "One", "body", 0, null), default)).Refusal);

            await pool.TickAsync(default);
            var hold = Assert.Single(pool.Holds);
            Assert.Equal((new PoolScope("owner/repo", "docs"), "starter", "the checkout has no commit", false), (hold.Scope, hold.Check, hold.Detail, hold.Every));

            starter.Refusal = null;
            await pool.TickAsync(default);
            Assert.Empty(pool.Holds);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            dir.Delete(recursive: true);
        }
    }

    private sealed class Starter(string? refusal) : IPoolStarter
    {
        public string? Refusal { get; set; } = refusal;

        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult(Refusal);
    }
}
