using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Chargehand.Modules.Pool.Api;
using Microsoft.Data.Sqlite;

namespace Chargehand.Tests;

/// <summary>Queue v2 on the pool door: an idempotency key on <c>POST /v1/pool/items</c>, <c>DELETE /v1/pool/items/{key}</c> for a queued item, and the session an item ran on.</summary>
public class PoolQueueV2Tests
{
    private static object Task(string title, string? key = null, string area = "docs") =>
        new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = area, ["title"] = title, ["body"] = "B", ["idempotency_key"] = key };

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Post(HttpClient http, object task)
    {
        var response = await http.PostAsJsonAsync("/v1/pool/items", task);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement);
    }

    private static async Task<JsonElement> Get(HttpClient http, string path) => JsonDocument.Parse(await http.GetStringAsync(path)).RootElement;

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task The_same_key_twice_writes_one_item_and_the_second_call_answers_the_first_key()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        var first = await Post(http, Task("one", "k-1"));
        var again = await Post(http, Task("one", "k-1"));
        var other = await Post(http, Task("two", "k-2"));

        Assert.Equal((HttpStatusCode.Created, false), (first.Status, first.Body.GetProperty("replayed").GetBoolean()));
        Assert.Equal((HttpStatusCode.OK, true), (again.Status, again.Body.GetProperty("replayed").GetBoolean()));
        Assert.Equal(first.Body.GetProperty("key").GetString(), again.Body.GetProperty("key").GetString());
        Assert.Equal(1, again.Body.GetProperty("position").GetInt32());
        Assert.Equal(2, other.Body.GetProperty("position").GetInt32());
        Assert.Equal(2, (await Get(http, "/v1/pool/items")).GetProperty("queue").GetArrayLength());
    }

    [Fact]
    public async Task A_call_without_a_key_always_writes_and_a_bad_key_is_a_bad_request()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        var one = await Post(http, Task("one"));
        var two = await Post(http, Task("one"));

        Assert.NotEqual(one.Body.GetProperty("key").GetString(), two.Body.GetProperty("key").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, Task("x", ""))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, Task("x", " pad "))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, Task("x", new string('k', 201)))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/v1/pool/items", Body("""{"repository":"owner/repo","area":"a","title":"t","body":"b","idempotency_key":7}"""))).StatusCode);
    }

    [Fact]
    public async Task A_replay_after_the_item_finished_still_answers_the_first_item_and_writes_nothing()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var first = await Post(http, Task("one", "k-1"));
        var key = first.Body.GetProperty("key").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await http.DeleteAsync($"/v1/pool/items/{key}")).StatusCode);

        var again = await Post(http, Task("one", "k-1"));

        Assert.Equal((HttpStatusCode.OK, key, 0), (again.Status, again.Body.GetProperty("key").GetString(), again.Body.GetProperty("position").GetInt32()));
        Assert.Equal(0, (await Get(http, "/v1/pool/items")).GetProperty("queue").GetArrayLength());
    }

    [Fact]
    public async Task The_store_scopes_a_key_to_its_source_and_answers_a_replay_even_when_the_queue_is_full()
    {
        using var store = SqlitePoolStore.Open(Path.Combine(Path.GetTempPath(), $"pool-v2-{Guid.NewGuid():N}.db"));
        var now = DateTimeOffset.UtcNow;
        var a = await store.EnqueueAsync(new EnqueueRequest("o/r", "a", "t", "b", Source: "one", IdempotencyKey: "k"), 1, now, CancellationToken.None);
        var replay = await store.EnqueueAsync(new EnqueueRequest("o/r", "a", "t", "b", Source: "one", IdempotencyKey: "k"), 1, now, CancellationToken.None);
        var full = await store.EnqueueAsync(new EnqueueRequest("o/r", "a", "t", "b", Source: "two", IdempotencyKey: "k"), 1, now, CancellationToken.None);

        Assert.Equal((false, true), (a!.Replayed, replay!.Replayed));
        Assert.Equal(a.Item.Key, replay.Item.Key);
        Assert.Null(full);
    }

    [Fact]
    public async Task A_queued_item_is_cancelled_ends_cancelled_with_reason_cancelled_and_a_retry_is_safe()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var key = (await Post(http, Task("one"))).Body.GetProperty("key").GetString()!;
        var kept = (await Post(http, Task("two"))).Body.GetProperty("key").GetString()!;

        var first = await http.DeleteAsync($"/v1/pool/items/{key}");
        var retry = await http.DeleteAsync($"/v1/pool/items/{key}");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(JsonDocument.Parse(await first.Content.ReadAsStringAsync()).RootElement.GetProperty("cancelled").GetBoolean());
        Assert.False(JsonDocument.Parse(await retry.Content.ReadAsStringAsync()).RootElement.GetProperty("cancelled").GetBoolean());
        var item = await Get(http, $"/v1/pool/items/{key}");
        Assert.Equal(("cancelled", "cancelled", true), (item.GetProperty("state").GetString(), item.GetProperty("reason").GetString(), item.GetProperty("finished").GetBoolean()));
        Assert.Equal([kept], (await Get(http, "/v1/pool/items")).GetProperty("queue").EnumerateArray().Select(i => i.GetProperty("key").GetString()));
        Assert.Equal(1, (await Get(http, $"/v1/pool/items/{kept}")).GetProperty("position").GetInt32());
    }

    [Fact]
    public async Task An_item_a_worker_holds_or_one_that_finished_otherwise_is_not_cancelled_and_an_unknown_key_is_not_found()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var key = (await Post(http, Task("one"))).Body.GetProperty("key").GetString()!;
        var finished = (await Post(http, Task("two", area: "api"))).Body.GetProperty("key").GetString()!;
        using (var store = SqlitePoolStore.Open(Path.Combine(s.WorkerRoot, "pool.db")))
        {
            await store.StartWorkerAsync(new PoolScope("owner/repo", "docs"), "w-test", 1 << 20, DateTimeOffset.UtcNow, CancellationToken.None);
            await store.DoneAsync([finished], "merged", DateTimeOffset.UtcNow, CancellationToken.None);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await http.DeleteAsync($"/v1/pool/items/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await http.DeleteAsync($"/v1/pool/items/{finished}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync("/v1/pool/items/p-nothing")).StatusCode);
        Assert.Equal("claimed", (await Get(http, $"/v1/pool/items/{key}")).GetProperty("state").GetString());
    }

    [Fact]
    public async Task The_session_an_item_ran_on_is_recorded_and_shown_on_the_item_and_the_line()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var key = (await Post(http, Task("one"))).Body.GetProperty("key").GetString()!;
        var bare = (await Post(http, Task("two"))).Body.GetProperty("key").GetString()!;
        Assert.False((await Get(http, $"/v1/pool/items/{key}")).TryGetProperty("session", out _));

        var put = await http.PutAsync($"/v1/pool/items/{key}/session", Body("""{"session":"01SESSION"}"""));

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("01SESSION", (await Get(http, $"/v1/pool/items/{key}")).GetProperty("session").GetString());
        var line = (await Get(http, "/v1/pool/items")).GetProperty("queue").EnumerateArray().ToDictionary(i => i.GetProperty("key").GetString()!);
        Assert.Equal("01SESSION", line[key].GetProperty("session").GetString());
        Assert.False(line[bare].TryGetProperty("session", out _));
        Assert.Equal(HttpStatusCode.OK, (await http.PutAsync($"/v1/pool/items/{key}/session", Body("""{"session":"01OTHER"}"""))).StatusCode);
        Assert.Equal("01OTHER", (await Get(http, $"/v1/pool/items/{key}")).GetProperty("session").GetString());
    }

    [Fact]
    public async Task A_session_item_is_listed_never_claimed_by_the_pool_and_the_done_route_finishes_it()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var body = new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "docs", ["title"] = "by hand", ["body"] = "B", ["kind"] = "session" };
        var made = await Post(http, body);
        var key = made.Body.GetProperty("key").GetString()!;
        var plain = (await Post(http, Task("pool item"))).Body.GetProperty("key").GetString()!;

        var item = await Get(http, $"/v1/pool/items/{key}");
        Assert.Equal("session", item.GetProperty("kind").GetString());
        Assert.Equal("queued", item.GetProperty("state").GetString());
        var notSession = await http.PostAsync($"/v1/pool/items/{plain}/done", Body("{}"));
        Assert.Equal(HttpStatusCode.Conflict, notSession.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsync("/v1/pool/items/nope/done", Body("{}"))).StatusCode);

        var done = await http.PostAsync($"/v1/pool/items/{key}/done", Body("""{"reason":"merged"}"""));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        var answer = JsonDocument.Parse(await done.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("done", answer.GetProperty("state").GetString());
        Assert.True(answer.GetProperty("finished").GetBoolean());
        var after = await Get(http, $"/v1/pool/items/{key}");
        Assert.Equal("done", after.GetProperty("state").GetString());
        Assert.Equal("merged", after.GetProperty("reason").GetString());
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsync($"/v1/pool/items/{key}/done", Body("{}"))).StatusCode);
    }

    [Fact]
    public async Task A_session_item_may_name_a_repository_no_worker_starts_on_and_its_body_is_read_back_on_request()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var body = new Dictionary<string, object?> { ["repository"] = "local/scratch", ["area"] = "general", ["title"] = "by hand", ["body"] = "the brief", ["kind"] = "session" };

        var made = await Post(http, body);
        body.Remove("kind");
        var pooled = await Post(http, body);

        Assert.Equal(HttpStatusCode.Created, made.Status);
        Assert.Equal(HttpStatusCode.BadRequest, pooled.Status);
        var key = made.Body.GetProperty("key").GetString()!;
        Assert.False((await Get(http, $"/v1/pool/items/{key}")).TryGetProperty("body", out _));
        var full = await Get(http, $"/v1/pool/items/{key}?body=1");
        Assert.Equal("the brief", full.GetProperty("body").GetString());
        Assert.Equal(key, full.GetProperty("item").GetProperty("key").GetString());
        Assert.Equal("local/scratch", full.GetProperty("item").GetProperty("repository").GetString());
    }

    [Fact]
    public async Task The_starter_never_sees_a_session_item_not_as_a_startable_scope_and_not_in_a_claim()
    {
        using var store = SqlitePoolStore.Open(Path.Combine(Path.GetTempPath(), $"pool-kind-{Guid.NewGuid():N}.db"));
        var now = DateTimeOffset.UtcNow;
        var scope = new PoolScope("o/r", "a");
        var session = await store.EnqueueAsync(new EnqueueRequest("o/r", "a", "t", "b", Kind: PoolItem.SessionKind), 10, now, CancellationToken.None);
        Assert.Empty(await store.StartableAsync(CancellationToken.None));

        var plain = await store.EnqueueAsync(new EnqueueRequest("o/r", "a", "t2", "b"), 10, now, CancellationToken.None);
        Assert.Equal([scope], await store.StartableAsync(CancellationToken.None));
        var claim = await store.StartWorkerAsync(scope, "w1", 1_000_000, now, CancellationToken.None);
        Assert.Equal([plain!.Item.Key], claim.Items.Select(i => i.Key));
        Assert.DoesNotContain(await store.ClaimAsync("w1", 1_000_000, now, CancellationToken.None), i => i.Key == session!.Item.Key);
        Assert.Equal(PoolFinish.Done, await store.FinishSessionAsync(session!.Item.Key, "ok", now, CancellationToken.None));
    }

    [Fact]
    public async Task One_worker_serves_a_repository_across_its_areas_and_a_start_claims_every_queued_area()
    {
        using var store = SqlitePoolStore.Open(Path.Combine(Path.GetTempPath(), $"pool-shared-{Guid.NewGuid():N}.db"));
        var now = DateTimeOffset.UtcNow;
        var docs = await store.EnqueueAsync(new EnqueueRequest("o/r", "docs", "t1", "b"), 10, now, CancellationToken.None);
        var api = await store.EnqueueAsync(new EnqueueRequest("o/r", "api", "t2", "b"), 10, now, CancellationToken.None);
        var other = await store.EnqueueAsync(new EnqueueRequest("o/x", "docs", "t3", "b"), 10, now, CancellationToken.None);

        var claim = await store.StartWorkerAsync(new PoolScope("o/r", "docs"), "w1", 1_000_000, now, CancellationToken.None);
        Assert.Equal(new[] { docs!.Item.Key, api!.Item.Key }.Order(), claim.Items.Select(i => i.Key).Order());
        Assert.Equal(["o/x"], (await store.StartableAsync(CancellationToken.None)).Select(s => s.Repository));

        await store.EnqueueAsync(new EnqueueRequest("o/r", "ui", "t4", "b"), 10, now, CancellationToken.None);
        Assert.DoesNotContain(await store.StartableAsync(CancellationToken.None), s => s.Repository == "o/r");
        await Assert.ThrowsAnyAsync<Exception>(() => store.StartWorkerAsync(new PoolScope("o/r", "ui"), "w2", 1_000_000, now, CancellationToken.None));
        Assert.NotNull(other);
    }

    [Fact]
    public async Task A_session_item_cannot_carry_an_unknown_kind()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var body = new Dictionary<string, object?> { ["repository"] = "owner/repo", ["area"] = "docs", ["title"] = "t", ["body"] = "B", ["kind"] = "robot" };
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, body)).Status);
    }

    [Fact]
    public async Task A_session_put_with_a_bad_body_is_a_bad_request_and_an_unknown_item_is_not_found()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var key = (await Post(http, Task("one"))).Body.GetProperty("key").GetString()!;

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PutAsync($"/v1/pool/items/{key}/session", Body("""{"session":""}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PutAsync($"/v1/pool/items/{key}/session", Body("not json"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PutAsync("/v1/pool/items/p-nothing/session", Body("""{"session":"x"}"""))).StatusCode);
    }

    [Fact]
    public async Task An_account_key_reaches_neither_the_cancel_nor_the_session_write()
    {
        await using var s = await PoolServerTests.StartWithPool(accounts: [new("bare")]);
        using var owner = s.As(TestServer.Key);
        using var account = s.As(s.Keys.Create("bare", null).Key);
        var key = (await Post(owner, Task("one"))).Body.GetProperty("key").GetString()!;

        Assert.Equal(HttpStatusCode.Forbidden, (await account.DeleteAsync($"/v1/pool/items/{key}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await account.PutAsync($"/v1/pool/items/{key}/session", Body("""{"session":"x"}"""))).StatusCode);
        Assert.Equal("queued", (await Get(owner, $"/v1/pool/items/{key}")).GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_version_3_file_opens_gains_the_columns_and_keeps_its_items()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pool-v3-{Guid.NewGuid():N}.db");
        using (var old = new SqliteConnection($"Data Source={path}"))
        {
            old.Open();
            using var cmd = old.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE items (key TEXT PRIMARY KEY, source TEXT NOT NULL, repository TEXT NOT NULL, area TEXT NOT NULL, title TEXT NOT NULL, body TEXT NOT NULL,
                    priority INTEGER NOT NULL, pull_request INTEGER NULL, enqueued_at TEXT NOT NULL, status TEXT NOT NULL, worker TEXT NULL, reason TEXT NULL,
                    claimed_at TEXT NULL, done_at TEXT NULL, issue INTEGER, size TEXT);
                INSERT INTO items VALUES ('p-old', 'enqueue', 'o/r', 'a', 'old', 'b', 0, NULL, '2026-12-01T00:00:00.0000000+00:00', 'queued', NULL, NULL, NULL, NULL, NULL, NULL);
                PRAGMA user_version = 3;
                """;
            cmd.ExecuteNonQuery();
        }

        using var store = SqlitePoolStore.Open(path);
        var added = await store.EnqueueAsync(new EnqueueRequest("o/r", "a", "new", "b", IdempotencyKey: "k"), 10, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(2, added!.Position);
        Assert.Equal(["p-old", added.Item.Key], (await store.ItemsAsync(null, CancellationToken.None)).Select(i => i.Key));
        Assert.True(await store.SetSessionAsync("p-old", "s-1", DateTimeOffset.UtcNow, CancellationToken.None));
        Assert.Equal("s-1", (await store.SessionsAsync(["p-old"], CancellationToken.None))["p-old"]);
    }
}
