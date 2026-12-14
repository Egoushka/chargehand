using System.Net;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Economics.Api;

namespace Chargehand.Tests;

/// <summary><c>GET /v1/route</c> (route/v1): what the budget router decides for one call, as a peek; owner only; off without a pools block.</summary>
public class ConsoleRouteTests
{
    private static readonly PoolsSettings Block = new(Enabled: true, DefaultTier: "cheap", Tiers: [new("cheap", ["free/small"]), new("big", ["paid/large"])],
        Routes: new Dictionary<string, string> { ["driven"] = "cheap", ["review/L"] = "big" },
        Order: [new("free", PoolKinds.Free, ["free/small"], NoTrainingModels: ["*"])]);

    [Fact]
    public async Task A_kind_with_a_pool_for_its_tier_gets_the_pool_and_model()
    {
        await using var rig = await ConsoleRig.StartAsync(profile: dir => Runs.Profile(dir) with { Pools = Block });

        var body = await ConsoleRig.Get(rig.Owner, "/v1/route?kind=driven");

        Assert.Equal("route/v1", body.GetProperty("contract_version").GetString());
        Assert.Equal("choice", body.GetProperty("decision").GetString());
        Assert.Equal("cheap", body.GetProperty("tier").GetString());
        Assert.Equal("free", body.GetProperty("pool").GetString());
        Assert.Equal("free/small", body.GetProperty("model").GetString());
        Assert.Equal("restricted", body.GetProperty("data_class").GetString());
    }

    [Fact]
    public async Task A_tier_no_pool_pays_for_is_a_wait_or_a_block_and_names_the_tier()
    {
        await using var rig = await ConsoleRig.StartAsync(profile: dir => Runs.Profile(dir) with { Pools = Block });

        var body = await ConsoleRig.Get(rig.Owner, "/v1/route?kind=review&size=L&data_class=public");

        Assert.NotEqual("choice", body.GetProperty("decision").GetString());
        Assert.Equal("big", body.GetProperty("tier").GetString());
        Assert.False(body.TryGetProperty("model", out _));
    }

    [Fact]
    public async Task A_profile_without_pools_answers_off_so_the_caller_keeps_its_own_model()
    {
        await using var rig = await ConsoleRig.StartAsync();

        var body = await ConsoleRig.Get(rig.Owner, "/v1/route?kind=driven");

        Assert.Equal("off", body.GetProperty("decision").GetString());
    }

    [Fact]
    public async Task A_missing_kind_or_an_unknown_data_class_is_a_bad_request()
    {
        await using var rig = await ConsoleRig.StartAsync(profile: dir => Runs.Profile(dir) with { Pools = Block });

        Assert.Equal(HttpStatusCode.BadRequest, await ConsoleRig.Status(rig.Owner, "/v1/route"));
        Assert.Equal(HttpStatusCode.BadRequest, await ConsoleRig.Status(rig.Owner, "/v1/route?kind=driven&data_class=secret"));
    }

    [Fact]
    public async Task An_account_key_is_refused()
    {
        await using var rig = await ConsoleRig.StartAsync(accounts: [new AccountSettings("alice", Driven: true, AllowServerCredential: true)]);

        Assert.Equal(HttpStatusCode.Forbidden, await ConsoleRig.Status(rig.As("alice"), "/v1/route?kind=driven"));
    }
}
