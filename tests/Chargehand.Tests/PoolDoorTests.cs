using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Contracts;

namespace Chargehand.Tests;

/// <summary>The queue's HTTP door, <c>POST /v1/pool/items</c> (ADR 0099): the same write as the MCP tool "enqueue", for launchers with no MCP client.</summary>
public class PoolDoorTests
{
    private static readonly object Task = new { repository = "owner/repo", area = "docs", title = "Fix it", body = "Fix the typo." };

    [Fact]
    public async Task The_owner_queues_a_task_and_gets_its_key_and_place()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        var response = await http.PostAsJsonAsync("/v1/pool/items", Task);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var reply = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(("owner/repo", "docs", 1), (reply.GetProperty("repository").GetString(), reply.GetProperty("area").GetString(), reply.GetProperty("position").GetInt32()));
        Assert.False(string.IsNullOrEmpty(reply.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task A_second_task_of_the_same_area_stands_behind_the_first()
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);
        await http.PostAsJsonAsync("/v1/pool/items", Task);

        var second = JsonDocument.Parse(await (await http.PostAsJsonAsync("/v1/pool/items", Task)).Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(2, second.GetProperty("position").GetInt32());
    }

    [Fact]
    public async Task An_account_key_is_refused()
    {
        await using var s = await PoolServerTests.StartWithPool(accounts: [new("bare")]);
        using var http = s.As(s.Keys.Create("bare", null).Key);

        Assert.Equal(HttpStatusCode.Forbidden, (await http.PostAsJsonAsync("/v1/pool/items", Task)).StatusCode);
    }

    [Theory]
    [InlineData("""{"repository":"owner/repo","area":"docs","title":"T","body":"B","priority":"high"}""")]
    [InlineData("""{"repository":"someone/else","area":"docs","title":"T","body":"B"}""")]
    [InlineData("{}")]
    [InlineData("""{"repository":"owner/repo","area":"docs","title":"T","body":"B","priority":101}""")]
    [InlineData("[1]")]
    [InlineData("not json")]
    public async Task A_body_that_is_not_a_valid_task_is_a_bad_request(string body)
    {
        await using var s = await PoolServerTests.StartWithPool();
        using var http = s.As(TestServer.Key);

        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/v1/pool/items", new StringContent(body, System.Text.Encoding.UTF8, "application/json"))).StatusCode);
    }

    [Fact]
    public async Task With_the_pool_off_there_is_no_door()
    {
        await using var s = await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply));
        using var http = s.As(TestServer.Key);

        Assert.Equal(HttpStatusCode.NotFound, (await http.PostAsJsonAsync("/v1/pool/items", Task)).StatusCode);
    }
}
