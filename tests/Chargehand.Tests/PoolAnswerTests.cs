using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>A job's end is offered to the session that asked until it is acknowledged (ADR 0114): finished or failed, once per session, and readable afterwards.</summary>
public class PoolAnswerTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class Accepting : IPoolStarter
    {
        public Task<string?> StartAsync(PoolStartRequest request, CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private static async Task WithPool(Func<SqlitePoolStore, TaskPool, Task> test)
    {
        var dir = Directory.CreateTempSubdirectory("pool-answers").FullName;
        try
        {
            using var store = SqlitePoolStore.Open(Path.Combine(dir, "pool.db"));
            await test(store, new TaskPool(store, new TaskPoolSettings(), [], new Accepting(), TimeProvider.System));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static EnqueueRequest Ask(string? replyTo, string? key = null) =>
        new("owner/repo", "docs", "one", "body", IdempotencyKey: key) { ReplyTo = replyTo };

    [Theory]
    [InlineData(null, "finished")]
    [InlineData("failed: the check did not pass", "failed")]
    public async Task An_ended_job_is_offered_until_its_session_has_it(string? reason, string state) => await WithPool(async (_, pool) =>
    {
        var asked = (await pool.EnqueueAsync(Ask("01SESSION"), None)).Item!;
        var worker = (await pool.TickAsync(None)).Worker!;
        Assert.Empty(await pool.PendingAnswersAsync(10, None));

        await pool.RecordResultAsync([asked.Item.Key], "said hello", 1234, None);
        await pool.EndAsync(worker, [asked.Item.Key], reason, None);

        var answer = Assert.Single(await pool.PendingAnswersAsync(10, None));
        Assert.Equal(("answer-" + asked.Job, "01SESSION", state, reason, "said hello", 1234L),
            (answer.Id, answer.ReplyTo, JobMachine.Text(answer.State), answer.Reason, answer.Summary, answer.Tokens));
        Assert.NotNull(answer.Seconds);
        Assert.Equal(answer.Id, Assert.Single(await pool.PendingAnswersAsync(10, None)).Id);
        Assert.False(await pool.AcknowledgeAnswerAsync(asked.Job!, "01OTHER", "session", None));
        Assert.True(await pool.AcknowledgeAnswerAsync(asked.Job!, "01SESSION", "session", None));
        Assert.True(await pool.AcknowledgeAnswerAsync(asked.Job!, "01SESSION", "session", None));
        Assert.Empty(await pool.PendingAnswersAsync(10, None));
        Assert.Equal("said hello", (await pool.AnswerAsync(asked.Item.Key, None))!.Summary);
    });

    [Fact]
    public async Task A_job_put_without_a_session_owes_no_answer_and_a_later_asker_of_the_same_task_is_owed_one() => await WithPool(async (_, pool) =>
    {
        var asked = (await pool.EnqueueAsync(Ask(null, "same"), None)).Item!;
        var worker = (await pool.TickAsync(None)).Worker!;
        await pool.EndAsync(worker, [asked.Item.Key], null, None);
        Assert.Empty(await pool.PendingAnswersAsync(10, None));

        Assert.True((await pool.EnqueueAsync(Ask("01LATE", "same"), None)).Item!.Replayed);
        await pool.EnqueueAsync(Ask("01LATE", "same"), None);

        Assert.Equal("01LATE", Assert.Single(await pool.PendingAnswersAsync(10, None)).ReplyTo);
    });

    [Fact]
    public async Task A_cancelled_job_answers_and_a_reply_to_that_is_no_session_id_is_refused() => await WithPool(async (_, pool) =>
    {
        var asked = (await pool.EnqueueAsync(Ask("01SESSION"), None)).Item!;
        await pool.CancelAsync(asked.Item.Key, "not needed", None);

        Assert.Equal("cancelled", JobMachine.Text(Assert.Single(await pool.PendingAnswersAsync(10, None)).State));
        Assert.Equal("invalid", (await pool.EnqueueAsync(Ask("a session; rm -rf /"), None)).Refusal!.Code);
    });

    [Fact]
    public async Task The_doors_carry_reply_to_and_the_answer_is_read_and_acknowledged_over_http()
    {
        await using var s = await PoolServerTests.StartWithPool([new("bare")]);
        using var http = s.As(TestServer.Key);
        var posted = await http.PostAsJsonAsync("/v1/pool/items", new { repository = "owner/repo", area = "docs", title = "T", body = "B", reply_to = "01SESSION" });
        var reply = JsonDocument.Parse(await posted.Content.ReadAsStringAsync()).RootElement;
        var (key, job) = (reply.GetProperty("key").GetString()!, reply.GetProperty("job").GetString()!);
        Assert.Equal("01SESSION", reply.GetProperty("reply_to").GetString());
        Assert.Empty(ContractSchemas.Validate(ContractSchemas.Enqueue, JsonSerializer.SerializeToElement(new { repository = "o/r", area = "a", title = "t", body = "b", reply_to = "01SESSION" })));

        Assert.Equal(HttpStatusCode.OK, (await http.DeleteAsync($"/v1/pool/items/{key}")).StatusCode);

        var pending = JsonDocument.Parse(await http.GetStringAsync("/v1/pool/answers")).RootElement.GetProperty("answers");
        var answer = Assert.Single(pending.EnumerateArray());
        Assert.Equal(("answer-" + job, "cancelled", true), (answer.GetProperty("id").GetString(), answer.GetProperty("state").GetString(), answer.GetProperty("ended").GetBoolean()));
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync($"/v1/pool/answers/{job}/ack", new { reply_to = "01SESSION", via = "pigeon" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync($"/v1/pool/answers/{job}/ack", new { reply_to = "01SESSION", via = "session" })).StatusCode);
        Assert.Equal("""{"answers":[]}""", await http.GetStringAsync("/v1/pool/answers"));
        Assert.Equal(job, JsonDocument.Parse(await http.GetStringAsync($"/v1/pool/answers/{key}")).RootElement.GetProperty("job").GetString());

        var again = new { repository = "owner/repo", area = "docs", title = "T2", body = "B", idempotency_key = "twice", reply_to = "01SESSION" };
        var first = JsonDocument.Parse(await (await http.PostAsJsonAsync("/v1/pool/items", again)).Content.ReadAsStringAsync()).RootElement;
        Assert.False(first.TryGetProperty("answer", out var _));
        await http.DeleteAsync($"/v1/pool/items/{first.GetProperty("key").GetString()}");
        var second = JsonDocument.Parse(await (await http.PostAsJsonAsync("/v1/pool/items", again)).Content.ReadAsStringAsync()).RootElement;
        var inline = second.GetProperty("answer");
        Assert.Equal(("cancelled", "01SESSION", 1), (inline.GetProperty("state").GetString(), second.GetProperty("reply_to").GetString(), inline.GetProperty("actual").GetProperty("items").GetInt32()));

        await using var mcp = await PoolServerTests.Connect(s, TestServer.Key);
        var call = await mcp.CallToolAsync(EnqueueTool.Name, new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "docs", ["title"] = "T3", ["body"] = "B", ["reply_to"] = "01SESSION" });
        var told = string.Join("", call.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
        Assert.Equal("01SESSION", JsonDocument.Parse(told).RootElement.GetProperty("reply_to").GetString());

        using var account = s.As(s.Keys.Create("bare", null).Key);
        Assert.Equal(HttpStatusCode.Forbidden, (await account.GetAsync("/v1/pool/answers")).StatusCode);
    }
}
