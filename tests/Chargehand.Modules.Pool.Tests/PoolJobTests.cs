using Chargehand.Modules.Pool.Api;
using Microsoft.Data.Sqlite;

namespace Chargehand.Modules.Pool.Tests;

/// <summary>The job of an ask (ADR 0113): one id through workers, waits and continuations, a state that follows the pool's items, and evidence before a claim of success.</summary>
public class PoolJobTests
{
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string Digest = "sha256:" + new string('a', 64);

    private static async Task<Enqueued> AskAsync(PoolKit kit, EnqueueRequest request)
    {
        var result = await kit.Pool.EnqueueAsync(request, None);
        Assert.Null(result.Refusal);
        return result.Item!;
    }

    private static EnqueueRequest Request(string title = "one") => new("owner/repo", "docs", title, "body");

    private static async Task<JobEnvelope> JobAsync(PoolKit kit, string id)
    {
        var job = await kit.Pool.JobAsync(id, None);
        Assert.NotNull(job);
        return job;
    }

    private static async Task<IEnumerable<string>> PathAsync(PoolKit kit, string id) => (await kit.Pool.JobEventsAsync(id, None)).Select(e => JobMachine.Text(e.To));

    private static IEnumerable<string> Values(JobEnvelope job, string kind) => job.Links.Where(l => l.Kind == kind).Select(l => l.Value);

    [Fact]
    public async Task An_ask_gets_one_job_with_its_origin_and_the_same_key_again_answers_the_same_job()
    {
        using var kit = new PoolKit();
        var request = new EnqueueRequest("owner/repo", "docs", "Fix it", "body", PullRequest: 8, IdempotencyKey: "k") { Ask = "message-1", Acceptance = "dotnet test" };

        var first = await AskAsync(kit, request);
        var again = await AskAsync(kit, request);

        Assert.True(again.Replayed);
        Assert.Equal(first.Job, again.Job);
        var job = await JobAsync(kit, first.Job!);
        Assert.Equal(("enqueue", "message-1", "owner/repo", "Fix it", "dotnet test", JobState.Queued), (job.Source, job.Ask, job.Repository, job.Goal, job.Acceptance, job.State));
        Assert.Equal([first.Item.Key], Values(job, JobLink.Item));
        Assert.Equal(["owner/repo#8"], Values(job, JobLink.PullRequest));
        Assert.Equal(["queued"], await PathAsync(kit, job.Id));
    }

    [Fact]
    public async Task An_item_for_an_issue_names_the_issue_as_its_ask()
    {
        using var kit = new PoolKit();
        var item = await kit.AddAsync("a", "one", repository: "owner/repo", issue: 7);
        Assert.Equal("owner/repo#7", (await kit.Pool.JobOfItemAsync(item.Key, None))!.Ask);
    }

    [Fact]
    public async Task A_wait_and_a_second_worker_keep_the_job()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        var one = (await kit.Pool.TickAsync(None)).Worker!;
        Assert.True(await kit.Pool.WaitAsync(one, ask.Item.Key, new WaitCondition("pr", "owner/repo#8"), new ResumeCard("d", "l", "s"), None));
        Assert.Equal(JobState.WaitingEvent, (await JobAsync(kit, ask.Job!)).State);
        await kit.Pool.ReleaseAsync(one, null, None);

        var next = await kit.Pool.ResolveWaitAsync(ask.Item.Key, "go on", None);
        var two = (await kit.Pool.TickAsync(None)).Worker!;
        await kit.Pool.DoneAsync([next!.Key], null, None);

        var job = await JobAsync(kit, ask.Job!);
        Assert.Equal(JobState.Finished, job.State);
        Assert.Equal([ask.Item.Key, next.Key], Values(job, JobLink.Item));
        Assert.Equal([one, two], Values(job, JobLink.Worker));
        Assert.Equal(job.Id, (await kit.Pool.JobOfItemAsync(next.Key, None))!.Id);
        Assert.Equal(["queued", "running", "waiting_event", "queued", "running", "finished"], await PathAsync(kit, job.Id));
    }

    [Fact]
    public async Task A_lost_worker_puts_the_job_back_in_the_queue_with_the_reason()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        await kit.Pool.TickAsync(None);

        await kit.Pool.ReleaseLostAsync(new HashSet<string>(), None);

        var job = await JobAsync(kit, ask.Job!);
        Assert.Equal((JobState.Queued, "lost"), (job.State, job.Reason));
    }

    [Fact]
    public async Task Finished_is_not_proved_until_a_proof_is_recorded_and_landed_needs_the_proof()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        await kit.Pool.TickAsync(None);
        await kit.Pool.DoneAsync([ask.Item.Key], null, None);

        Assert.Equal("no_proof", (await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Landing, "landing-1"), None))!.Code);
        Assert.Equal(JobState.Finished, (await JobAsync(kit, ask.Job!)).State);

        Assert.Null(await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Proof, Digest), None));
        Assert.Equal(JobState.Proved, (await JobAsync(kit, ask.Job!)).State);
        Assert.Null(await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Landing, "landing-1"), None));
        Assert.Null(await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Landing, "landing-1"), None));

        var job = await JobAsync(kit, ask.Job!);
        Assert.Equal(JobState.Landed, job.State);
        Assert.Single(Values(job, JobLink.Landing));
        Assert.Equal(["queued", "running", "finished", "proved", "landed"], await PathAsync(kit, job.Id));
    }

    [Fact]
    public async Task Evidence_recorded_while_the_work_runs_counts_when_it_ends()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request() with { Kind = PoolItem.SessionKind });
        Assert.True(await kit.Pool.SetSessionAsync(ask.Item.Key, "s-1", None));
        Assert.Null(await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Proof, Digest), None));
        Assert.Equal(JobState.Queued, (await JobAsync(kit, ask.Job!)).State);

        Assert.Equal(PoolFinish.Done, await kit.Pool.FinishSessionAsync(ask.Item.Key, "merged", None));

        var job = await JobAsync(kit, ask.Job!);
        Assert.Equal(JobState.Proved, job.State);
        Assert.Equal(["s-1"], Values(job, JobLink.Session));
        Assert.Equal(["queued", "finished", "proved"], await PathAsync(kit, job.Id));
    }

    [Fact]
    public async Task A_failed_or_cancelled_job_takes_no_proof()
    {
        using var kit = new PoolKit();
        var failed = await AskAsync(kit, Request("one"));
        await kit.Pool.TickAsync(None);
        await kit.Pool.DoneAsync([failed.Item.Key], "failed: lost", None);
        var cancelled = await AskAsync(kit, Request("two"));
        await kit.Pool.CancelAsync(cancelled.Item.Key, "not needed", None);

        Assert.Equal(JobState.Failed, (await JobAsync(kit, failed.Job!)).State);
        Assert.Equal(JobState.Cancelled, (await JobAsync(kit, cancelled.Job!)).State);
        foreach (var id in new[] { failed.Job!, cancelled.Job! })
            Assert.Equal("job_ended", (await kit.Pool.LinkJobAsync(id, new JobLink(JobLink.Proof, Digest), None))!.Code);
    }

    [Theory]
    [InlineData("item", "p-1")]
    [InlineData("worker", "w-1")]
    [InlineData("note", "x")]
    [InlineData("branch", "")]
    [InlineData("branch", " feat/x")]
    [InlineData("branch", "a\nb")]
    [InlineData("proof", "tests pass")]
    [InlineData("proof", "sha256:abc")]
    [InlineData("pull_request", "8")]
    public async Task A_link_a_caller_may_not_write_is_refused_and_not_stored(string kind, string value)
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());

        Assert.Equal((400, "invalid"), await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(kind, value), None) is { } r ? (r.Status, r.Code) : default);

        Assert.Single((await JobAsync(kit, ask.Job!)).Links);
        Assert.Equal("unknown_job", (await kit.Pool.LinkJobAsync("job-none", new JobLink(JobLink.Branch, "b"), None))!.Code);
    }

    [Fact]
    public async Task A_credential_in_the_ask_the_acceptance_or_a_link_is_refused_without_quoting_it()
    {
        using var kit = new PoolKit();
        var secret = "ghp_" + string.Concat(Enumerable.Repeat("a1B2c3", 6));
        var ask = await AskAsync(kit, Request());

        foreach (var refusal in new[]
        {
            (await kit.Pool.EnqueueAsync(Request() with { Ask = secret }, None)).Refusal,
            (await kit.Pool.EnqueueAsync(Request() with { Acceptance = "run with " + secret }, None)).Refusal,
            await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Branch, secret), None),
        })
        {
            Assert.Equal((422, "secret"), (refusal!.Status, refusal.Code));
            Assert.DoesNotContain(secret, refusal.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Open_items_written_by_a_build_without_jobs_get_one_when_the_file_opens_and_only_once()
    {
        using var kit = new PoolKit();
        var ended = await kit.AddAsync("ended", "ended");
        await kit.Pool.DoneAsync([ended.Key], null, None);
        var open = await kit.AddAsync("a", "open", issue: 7);
        var claimed = await kit.AddAsync("a", "claimed");
        await kit.Pool.TickAsync(None);
        Execute(kit, "DROP TABLE jobs; DROP TABLE job_links; DROP TABLE job_events;");

        kit.Reopen();
        kit.Reopen();
        await kit.Pool.ReleaseLostAsync((await kit.Pool.WorkersAsync(None)).Select(w => w.Id).ToHashSet(), None);

        Assert.Null(await kit.Pool.JobOfItemAsync(ended.Key, None));
        var job = (await kit.Pool.JobOfItemAsync(open.Key, None))!;
        Assert.Equal((JobState.Running, open.Repository + "#7"), (job.State, job.Ask));
        Assert.Equal(["queued", "running"], await PathAsync(kit, job.Id));
        Assert.NotEqual(job.Id, (await kit.Pool.JobOfItemAsync(claimed.Key, None))!.Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("failed: lost")]
    public async Task A_worker_that_ends_after_it_declared_a_wait_leaves_the_job_waiting_and_the_continuation_goes_on(string? reason)
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        var other = await AskAsync(kit, Request("two"));
        var worker = (await kit.Pool.TickAsync(None)).Worker!;
        Assert.True(await kit.Pool.WaitAsync(worker, ask.Item.Key, new WaitCondition("merge", "owner/repo#8"), new ResumeCard("d", "l", "s"), None));

        await kit.Pool.EndAsync(worker, [ask.Item.Key, other.Item.Key], reason, None);
        await kit.Pool.ReleaseAsync(worker, null, None);

        Assert.Equal(JobState.WaitingEvent, (await JobAsync(kit, ask.Job!)).State);
        Assert.Equal(reason is null ? JobState.Finished : JobState.Failed, (await JobAsync(kit, other.Job!)).State);
        Assert.Equal(ask.Item.Key, Assert.Single(await kit.Pool.WaitingAsync(None)).Item.Key);
        var next = await kit.Pool.ResolveWaitAsync(ask.Item.Key, "go on", None);
        Assert.Equal(ask.Job, (await kit.Pool.JobOfItemAsync(next!.Key, None))!.Id);
        Assert.Equal(["queued", "running", "waiting_event", "queued"], await PathAsync(kit, ask.Job!));
    }

    [Fact]
    public async Task A_worker_cannot_end_an_item_another_worker_holds_now()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        var lost = (await kit.Pool.TickAsync(None)).Worker!;
        await kit.Pool.ReleaseLostAsync(new HashSet<string>(), None);
        var holder = (await kit.Pool.TickAsync(None)).Worker!;

        await kit.Pool.EndAsync(lost, [ask.Item.Key], "failed: lost", None);
        Assert.Equal(JobState.Running, (await JobAsync(kit, ask.Job!)).State);

        await kit.Pool.EndAsync(holder, [ask.Item.Key], null, None);
        Assert.Equal(JobState.Finished, (await JobAsync(kit, ask.Job!)).State);
    }

    [Fact]
    public async Task A_version_6_file_with_an_open_wait_becomes_version_7_and_its_ask_goes_on_as_one_job()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        var worker = (await kit.Pool.TickAsync(None)).Worker!;
        Assert.True(await kit.Pool.WaitAsync(worker, ask.Item.Key, new WaitCondition("merge", "owner/repo#8"), new ResumeCard("d", "l", "s"), None));
        // Version 6 had neither the owner's control tables nor jobs.
        Execute(kit, "DROP TRIGGER items_into_held_area; DROP TABLE holds; DROP TABLE control; DROP TABLE control_log; DROP TABLE jobs; DROP TABLE job_links; DROP TABLE job_events; PRAGMA user_version = 6;");

        kit.Reopen();
        var next = await kit.Pool.ResolveWaitAsync(ask.Item.Key, "go on", None);

        var job = (await kit.Pool.JobOfItemAsync(next!.Key, None))!;
        Assert.Equal(ask.Job, job.Id);
        Assert.Equal([ask.Item.Key, next.Key], Values(job, JobLink.Item));
        Assert.Equal(JobState.Queued, job.State);
        Assert.Equal(7L, Scalar(kit, "PRAGMA user_version;"));
    }

    [Fact]
    public async Task Continuations_queued_by_a_build_without_jobs_join_the_job_when_the_file_opens()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        var worker = (await kit.Pool.TickAsync(None)).Worker!;
        Assert.True(await kit.Pool.WaitAsync(worker, ask.Item.Key, new WaitCondition("merge", "owner/repo#8"), new ResumeCard("d", "l", "s"), None));
        // What a rolled-back build writes for two waits in a row: it knows items only.
        Execute(kit, $"""
            UPDATE items SET status = 'done', reason = 'waited', done_at = '2030-01-01T00:00:00.0000000Z' WHERE key = '{ask.Item.Key}';
            INSERT INTO items (key, source, repository, area, title, body, priority, enqueued_at, status, reason, done_at)
                VALUES ('p-second', 'continuation', 'owner/repo', 'docs', 'Continue: one', 'b', 0, '2030-01-01T00:00:00.0000000Z', 'done', 'waited', '2030-01-02T00:00:00.0000000Z');
            INSERT INTO items (key, source, repository, area, title, body, priority, enqueued_at, status)
                VALUES ('p-third', 'continuation', 'owner/repo', 'docs', 'Continue: Continue: one', 'b', 0, '2030-01-02T00:00:00.0000000Z', 'queued');
            """);

        kit.Reopen();
        kit.Reopen();
        await kit.Pool.ReleaseLostAsync(new HashSet<string>(), None);

        var job = await JobAsync(kit, ask.Job!);
        Assert.Equal(JobState.Queued, job.State);
        Assert.Equal([ask.Item.Key, "p-second", "p-third"], Values(job, JobLink.Item));
        Assert.Equal(job.Id, (await kit.Pool.JobOfItemAsync("p-third", None))!.Id);
        Assert.Null(await kit.Pool.JobAsync("job-third", None));
        await kit.Pool.DoneAsync(["p-third"], null, None);
        Assert.Equal(["queued", "running", "waiting_event", "queued", "finished"], await PathAsync(kit, ask.Job!));
    }

    [Fact]
    public async Task A_status_changed_behind_the_jobs_back_is_caught_up_by_the_next_write()
    {
        using var kit = new PoolKit();
        var ask = await AskAsync(kit, Request());
        Execute(kit, "UPDATE items SET status = 'done', reason = NULL;");

        Assert.Null(await kit.Pool.LinkJobAsync(ask.Job!, new JobLink(JobLink.Proof, Digest), None));

        Assert.Equal(["queued", "finished", "proved"], await PathAsync(kit, ask.Job!));
    }

    [Fact]
    public void The_machine_ends_from_every_state_and_leaves_no_final_state()
    {
        foreach (var start in Enum.GetValues<JobState>())
            foreach (var item in Enum.GetValues<PoolStatus>())
                foreach (var bits in Enumerable.Range(0, 8))
                {
                    var facts = new JobFacts(item, (bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0);
                    var state = start;
                    var steps = 0;
                    while (JobMachine.Next(state, facts) is { } next)
                    {
                        Assert.True(++steps < 4, $"{start} {facts}");
                        state = next;
                    }
                    if (start is JobState.Failed or JobState.Cancelled or JobState.Landed)
                        Assert.Equal(start, state);
                    if (state is JobState.Proved && start != state)
                        Assert.True(facts.Proof);
                    if (state is JobState.Landed && start != state)
                        Assert.True(facts.Landing);
                }
    }

    private static object? Scalar(PoolKit kit, string sql)
    {
        using var raw = new SqliteConnection($"Data Source={kit.DbPath};Pooling=False");
        raw.Open();
        using var cmd = raw.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static void Execute(PoolKit kit, string sql)
    {
        using var raw = new SqliteConnection($"Data Source={kit.DbPath};Pooling=False");
        raw.Open();
        using var cmd = raw.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
