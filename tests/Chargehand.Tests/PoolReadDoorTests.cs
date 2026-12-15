using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Modules.Pool.Api;

namespace Chargehand.Tests;

/// <summary>The queue's read side, <c>GET /v1/pool/items</c> and <c>GET /v1/pool/items/{key}</c>: the line with state, place and holder, and a finished flag per item.</summary>
public class PoolReadDoorTests
{
    private static object Task(string title, string area = "docs") => new { repository = "owner/repo", area, title, body = "B" };

    private static async Task<string> Put(HttpClient http, object task) =>
        JsonDocument.Parse(await (await http.PostAsJsonAsync("/v1/pool/items", task)).Content.ReadAsStringAsync()).RootElement.GetProperty("key").GetString()!;

    private static async Task<JsonElement> Get(HttpClient http, string path) =>
        JsonDocument.Parse(await http.GetStringAsync(path)).RootElement;

    [Fact]
    public async Task The_line_lists_queued_items_with_their_place_per_scope_and_no_body()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var first = await Put(http, Task("one"));
        var second = await Put(http, Task("two"));
        var other = await Put(http, Task("three", "api"));

        var line = await Get(http, "/v1/pool/items");

        var queue = line.GetProperty("queue").EnumerateArray().ToList();
        Assert.Equal([first, second, other], queue.Select(i => i.GetProperty("key").GetString()));
        Assert.Equal([1, 2, 1], queue.Select(i => i.GetProperty("position").GetInt32()));
        Assert.All(queue, i => Assert.Equal("queued", i.GetProperty("state").GetString()));
        Assert.All(queue, i => Assert.False(i.TryGetProperty("body", out _)));
        Assert.Equal(0, line.GetProperty("done").GetArrayLength());
    }

    [Fact]
    public async Task A_finished_item_leaves_the_queue_and_carries_the_finished_flag()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var key = await Put(http, Task("one"));
        var kept = await Put(http, Task("two"));
        Assert.False((await Get(http, $"/v1/pool/items/{key}")).GetProperty("finished").GetBoolean());

        using (var store = SqlitePoolStore.Open(Path.Combine(s.WorkerRoot, "pool.db")))
            await store.DoneAsync([key], "merged", DateTimeOffset.UtcNow, CancellationToken.None);

        var one = await Get(http, $"/v1/pool/items/{key}");
        Assert.Equal(("done", true), (one.GetProperty("state").GetString(), one.GetProperty("finished").GetBoolean()));
        Assert.Equal(JsonValueKind.String, one.GetProperty("done_at").ValueKind);
        var line = await Get(http, "/v1/pool/items");
        Assert.Equal([kept], line.GetProperty("queue").EnumerateArray().Select(i => i.GetProperty("key").GetString()));
        Assert.Equal([key], line.GetProperty("done").EnumerateArray().Select(i => i.GetProperty("key").GetString()));
        Assert.Equal(1, (await Get(http, $"/v1/pool/items/{kept}")).GetProperty("position").GetInt32());
    }

    [Fact]
    public async Task Done_since_moves_the_window_and_a_bad_time_is_a_bad_request()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        var key = await Put(http, Task("one"));
        using (var store = SqlitePoolStore.Open(Path.Combine(s.WorkerRoot, "pool.db")))
            await store.DoneAsync([key], null, DateTimeOffset.UtcNow.AddDays(-3), CancellationToken.None);

        Assert.Equal(0, (await Get(http, "/v1/pool/items")).GetProperty("done").GetArrayLength());
        Assert.Equal(1, (await Get(http, $"/v1/pool/items?done_since={Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-5).ToString("O"))}")).GetProperty("done").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/v1/pool/items?done_since=yesterday-ish")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_key_is_not_found_and_an_account_key_is_refused()
    {
        await using var s = await PoolServerTests.StartWithPool(accounts: [new("bare")]);
        using var owner = s.As(TestServer.Key);
        using var account = s.As(s.Keys.Create("bare", null).Key);

        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync("/v1/pool/items/p-nothing")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await account.GetAsync("/v1/pool/items")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await account.GetAsync("/v1/pool/items/p-nothing")).StatusCode);
    }

    [Fact]
    public async Task The_triage_groups_the_queue_and_says_the_window_is_not_holding_when_no_forecast_closes()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        await Put(http, Task("same", "issue-1"));
        await Put(http, Task("same", "issue-2"));
        await Put(http, Task("other", "docs"));

        var triage = await Get(http, "/v1/pool/triage");

        Assert.Equal(3, triage.GetProperty("queued").GetInt32());
        var groups = triage.GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal(["issue", "docs"], groups.Select(g => g.GetProperty("area").GetString()));
        Assert.Equal(2, groups[0].GetProperty("count").GetInt32());
        Assert.Equal("same", groups[0].GetProperty("duplicate_titles")[0].GetProperty("title").GetString());
        Assert.True(groups[0].GetProperty("oldest_age_seconds").GetInt64() >= 0);
        Assert.False(triage.GetProperty("window").GetProperty("holding").GetBoolean());
        var idle = triage.GetProperty("idle");
        Assert.Equal(0, idle.GetProperty("running").GetArrayLength());
        Assert.Equal("owner/repo/issue-1", idle.GetProperty("next").GetProperty("key").GetString());
    }

    [Fact]
    public async Task The_triage_is_for_the_owner_only_and_needs_the_pool()
    {
        await using var s = await PoolServerTests.StartWithPool(accounts: [new("bare")]);
        using var owner = s.As(TestServer.Key);
        using var account = s.As(s.Keys.Create("bare", null).Key);

        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/v1/pool/triage")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await account.GetAsync("/v1/pool/triage")).StatusCode);
        await using var off = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply));
        using var http = off.As(TestServer.Key);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1/pool/triage")).StatusCode);
    }

    [Fact]
    public async Task With_the_pool_off_there_is_no_read()
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply));
        using var http = s.As(TestServer.Key);

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1/pool/items")).StatusCode);
    }
}
