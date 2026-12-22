using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Modules.Events.Api;
using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>The server's side of a job (ADR 0113): the door answers its id, <c>GET /v1/pool/jobs/{id}</c> reads it, a run's links reach it, and its state changes reach the event log once.</summary>
public class PoolJobDoorTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(SqlitePoolStore Store, TaskPool Pool, Enqueued Ask)> PoolAsync(string dir)
    {
        var store = SqlitePoolStore.Open(Path.Combine(dir, "pool.db"));
        var pool = new TaskPool(store, new TaskPoolSettings(), [], new Accepting(), TimeProvider.System);
        return (store, pool, (await pool.EnqueueAsync(new EnqueueRequest("owner/repo", "docs", "one", "body") { Ask = "work/private" }, None)).Item!);
    }

    private sealed class Accepting : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task The_door_answers_the_job_and_the_read_matches_the_published_schema()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var posted = await http.PostAsJsonAsync("/v1/pool/items", new { repository = "owner/repo", area = "docs", title = "T", body = "B", ask = "message-1", acceptance = "dotnet test" });
        Assert.Equal(HttpStatusCode.Created, posted.StatusCode);
        var id = JsonDocument.Parse(await posted.Content.ReadAsStringAsync()).RootElement.GetProperty("job").GetString();

        var job = JsonDocument.Parse(await http.GetStringAsync($"/v1/pool/jobs/{id}")).RootElement;

        Assert.Empty(ContractSchemas.Validate(ContractSchemas.Job, job));
        Assert.Equal((id, "message-1", "dotnet test", "queued"),
            (job.GetProperty("id").GetString(), job.GetProperty("ask").GetString(), job.GetProperty("acceptance").GetString(), job.GetProperty("state").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1/pool/jobs/job-none")).StatusCode);
    }

    [Fact]
    public async Task An_account_key_may_not_read_a_job()
    {
        await using var s = await PoolServerTests.StartWithPool([new("bare")]);
        using var http = s.As(s.Keys.Create("bare", null).Key);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/v1/pool/jobs/job-none")).StatusCode);
    }

    [Fact]
    public async Task State_changes_reach_the_event_log_once_with_the_job_as_correlation_and_without_the_ask()
    {
        var dir = Directory.CreateTempSubdirectory("pool-job-events").FullName;
        try
        {
            var (store, pool, ask) = await PoolAsync(dir);
            using var _ = store;
            using var log = SqliteEventLog.Open(Path.Combine(dir, "events.db"));
            var publisher = new JobEventPublisher(store, log, line => Assert.Fail(line));
            await publisher.PublishAsync(None);
            await pool.TickAsync(None);
            await publisher.PublishAsync(None);
            await publisher.PublishAsync(None);

            var stored = await log.ReadAsync(new EventFilter(Correlation: ask.Job), None);
            Assert.Equal([JobEventPublisher.CreatedType, JobEventPublisher.StateChangedType], stored.Select(e => e.Type));
            Assert.Equal("running", JsonDocument.Parse(stored[1].Json).RootElement.GetProperty("data").GetProperty("to").GetString());
            Assert.All(stored, e => Assert.DoesNotContain("work/private", e.Json, StringComparison.Ordinal));
            Assert.Empty(await store.UnpublishedJobEventsAsync(10, None));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task A_change_the_log_did_not_take_is_sent_again()
    {
        var dir = Directory.CreateTempSubdirectory("pool-job-retry").FullName;
        try
        {
            var (store, _, _) = await PoolAsync(dir);
            using var owned = store;

            await Assert.ThrowsAsync<IOException>(() => new JobEventPublisher(store, new RefusingLog(), _ => { }).PublishAsync(None));

            Assert.Single(await store.UnpublishedJobEventsAsync(10, None));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task A_run_ties_its_id_branch_and_pull_request_to_the_jobs_of_its_items()
    {
        var dir = Directory.CreateTempSubdirectory("pool-job-links").FullName;
        try
        {
            var (store, pool, ask) = await PoolAsync(dir);
            using var _ = store;
            var lines = new List<string>();

            await PoolJobLinks.RunAsync(pool, [ask.Item], "run-1", lines.Add);
            await PoolJobLinks.OutcomeAsync(pool, [ask.Item],
                [new RunStatus("run-status/v1", "run-1", RunState.Running, Branch: "feat/x"), new RunStatus("run-status/v1", "run-1", RunState.Running, PrUrl: "https://example.com/owner/repo/pull/8")], lines.Add);

            var links = (await pool.JobAsync(ask.Job!, None))!.Links.Select(l => (l.Kind, l.Value));
            Assert.Equal([("item", ask.Item.Key), ("run", "run-1"), ("branch", "feat/x"), ("pull_request", "owner/repo#8")], links);
            Assert.Empty(lines);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private sealed class RefusingLog : IEventLog
    {
        public EventSignal Signal { get; } = new();

        public Task<IReadOnlyList<long>> AppendAsync(IReadOnlyList<NewEvent> batch, CancellationToken ct) => throw new IOException("disk");

        public Task<IReadOnlyList<StoredEvent>> ReadAsync(EventFilter filter, CancellationToken ct) => throw new IOException("disk");
    }
}
