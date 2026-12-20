using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Chargehand.Contracts;

namespace Chargehand.Tests;

/// <summary>The owner's control of the pool over HTTP: <c>/v1/pool/control</c>, the scope endpoints and an item's priority.</summary>
public class PoolControlDoorTests
{
    private static readonly object Task = new { repository = "owner/repo", area = "docs", title = "Fix it", body = "Fix the typo." };
    private static readonly object Scope = new { repository = "owner/repo", area = "docs" };

    private static async Task<JsonElement> Read(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static StringContent Body(string json) => new(json, Encoding.UTF8, "application/json");

    [Fact]
    public async Task The_owner_pauses_and_rations_and_reads_the_state_with_the_log()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        var set = await http.PutAsJsonAsync("/v1/pool/control", new { paused = true, ration_percent = 40 });
        var state = await Read(await http.GetAsync("/v1/pool/control"));

        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        Assert.True(state.GetProperty("paused").GetBoolean());
        Assert.Equal(40, state.GetProperty("ration_percent").GetInt32());
        Assert.False(state.GetProperty("auto").GetBoolean());
        Assert.Contains("paused by the owner", state.GetProperty("why").GetString());
        Assert.Equal(["ration_percent", "paused"], state.GetProperty("log").EnumerateArray().Select(c => c.GetProperty("field").GetString()));

        await http.PutAsJsonAsync("/v1/pool/control", new { ration_percent = (int?)null });
        var auto = await Read(await http.GetAsync("/v1/pool/control"));
        Assert.True(auto.GetProperty("auto").GetBoolean());
        Assert.False(auto.TryGetProperty("ration_percent", out _));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"paused":"yes"}""")]
    [InlineData("""{"ration_percent":101}""")]
    [InlineData("""{"ration_percent":-1}""")]
    [InlineData("""{"ration_percent":"half"}""")]
    [InlineData("[1]")]
    [InlineData("not json")]
    public async Task A_control_body_that_is_not_valid_is_a_bad_request(string body)
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PutAsync("/v1/pool/control", Body(body))).StatusCode);
    }

    [Fact]
    public async Task An_area_is_held_listed_and_released()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        await http.PutAsJsonAsync("/v1/pool/control", new { paused = true });
        await http.PostAsJsonAsync("/v1/pool/items", Task);

        var hold = await http.PostAsJsonAsync("/v1/pool/scopes/hold", Scope);
        var held = (await Read(await http.GetAsync("/v1/pool/control"))).GetProperty("held");
        var release = await http.PostAsJsonAsync("/v1/pool/scopes/release", Scope);

        Assert.Equal(HttpStatusCode.OK, hold.StatusCode);
        Assert.Equal(("owner/repo", "docs"), (held[0].GetProperty("repository").GetString(), held[0].GetProperty("area").GetString()));
        Assert.Equal(HttpStatusCode.OK, release.StatusCode);
        Assert.Equal(0, (await Read(await http.GetAsync("/v1/pool/control"))).GetProperty("held").GetArrayLength());
    }

    [Theory]
    [InlineData("/v1/pool/scopes/hold")]
    [InlineData("/v1/pool/scopes/release")]
    [InlineData("/v1/pool/scopes/run-now")]
    public async Task A_scope_with_nothing_queued_is_not_found(string path)
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync(path, Scope)).StatusCode);
    }

    [Theory]
    [InlineData("/v1/pool/scopes/hold", "{}")]
    [InlineData("/v1/pool/scopes/hold", """{"repository":"owner/repo"}""")]
    [InlineData("/v1/pool/scopes/priority", """{"repository":"owner/repo","area":"docs"}""")]
    [InlineData("/v1/pool/scopes/priority", """{"repository":"owner/repo","area":"docs","priority":101}""")]
    [InlineData("/v1/pool/scopes/run-now", "not json")]
    public async Task A_scope_body_that_is_not_valid_is_a_bad_request(string path, string body)
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync(path, Body(body))).StatusCode);
    }

    [Fact]
    public async Task An_area_and_an_item_take_a_priority_and_an_unknown_item_is_not_found()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        await http.PutAsJsonAsync("/v1/pool/control", new { paused = true });
        var key = (await Read(await http.PostAsJsonAsync("/v1/pool/items", Task))).GetProperty("key").GetString();

        var area = await http.PostAsJsonAsync("/v1/pool/scopes/priority", new { repository = "owner/repo", area = "docs", priority = 70 });
        var item = await http.PutAsJsonAsync($"/v1/pool/items/{key}/priority", new { priority = 80 });
        var missing = await http.PutAsJsonAsync("/v1/pool/items/no-such-key/priority", new { priority = 80 });
        var bad = await http.PutAsJsonAsync($"/v1/pool/items/{key}/priority", new { priority = 500 });

        Assert.Equal(HttpStatusCode.OK, area.StatusCode);
        Assert.Equal(80, (await Read(item)).GetProperty("priority").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }

    [Fact]
    public async Task An_account_key_reaches_nothing_here()
    {
        await using var s = await PoolServerTests.StartWithPool(accounts: [new("bare")]);
        using var http = s.As(s.Keys.Create("bare", null).Key);

        Assert.Equal(HttpStatusCode.Forbidden, (await http.GetAsync("/v1/pool/control")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PutAsJsonAsync("/v1/pool/control", new { paused = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/v1/pool/scopes/run-now", Scope)).StatusCode);
    }

    [Fact]
    public async Task With_the_pool_off_there_is_no_control()
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply));
        using var http = s.As(TestServer.Key);

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/v1/pool/control")).StatusCode);
    }
}
