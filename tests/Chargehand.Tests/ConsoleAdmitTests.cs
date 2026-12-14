using System.Net;
using Chargehand.Modules.Accounts.Api;

namespace Chargehand.Tests;

/// <summary><c>GET /v1/admit</c>: one admission answer in the homelab governor's shape (<c>admit</c>, <c>limit</c>, <c>detail</c>), read from the live probes; owner only; it peeks and counts nothing.</summary>
public class ConsoleAdmitTests
{
    [Fact]
    public async Task The_owner_gets_admit_limit_and_the_request_echoed_and_asking_counts_no_run()
    {
        await using var rig = await ConsoleRig.StartAsync();

        var body = await ConsoleRig.Get(rig.Owner, "/v1/admit?class=interactive&mem=1610612736");

        Assert.True(body.GetProperty("admit").ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False);
        Assert.Equal("interactive", body.GetProperty("class").GetString());
        Assert.Equal(1536, body.GetProperty("request_mb").GetInt32());
        Assert.Equal(0, body.GetProperty("running").GetInt32());
        if (body.GetProperty("admit").GetBoolean())
            Assert.Equal("none", body.GetProperty("limit").GetString());
        var again = await ConsoleRig.Get(rig.Owner, "/v1/admit");
        Assert.Equal(0, again.GetProperty("running").GetInt32());
    }

    [Fact]
    public async Task A_halted_server_is_held_with_the_halt_limit()
    {
        await using var rig = await ConsoleRig.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await rig.Owner.PostAsync("/v1/halt", null)).StatusCode);

        var body = await ConsoleRig.Get(rig.Owner, "/v1/admit");

        Assert.False(body.GetProperty("admit").GetBoolean());
        Assert.Equal("halt", body.GetProperty("limit").GetString());
    }

    [Fact]
    public async Task A_mem_that_is_not_a_number_is_a_bad_request()
    {
        await using var rig = await ConsoleRig.StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, await ConsoleRig.Status(rig.Owner, "/v1/admit?mem=lots"));
    }

    [Fact]
    public async Task A_mem_with_a_sign_is_a_bad_request_because_bytes_are_never_negative()
    {
        await using var rig = await ConsoleRig.StartAsync();

        Assert.Equal(HttpStatusCode.BadRequest, await ConsoleRig.Status(rig.Owner, "/v1/admit?mem=-5"));
    }

    [Fact]
    public async Task An_account_key_is_refused()
    {
        await using var rig = await ConsoleRig.StartAsync(accounts: [new AccountSettings("alice", Driven: true, AllowServerCredential: true)]);

        Assert.Equal(HttpStatusCode.Forbidden, await ConsoleRig.Status(rig.As("alice"), "/v1/admit"));
    }
}
