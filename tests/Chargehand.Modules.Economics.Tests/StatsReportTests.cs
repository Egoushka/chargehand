using Chargehand.Kernel;
using Chargehand.Contracts;
using Chargehand.Modules.Economics.Api;
using Chargehand.Modules.Ledger.Api;
using static Chargehand.Modules.Economics.Tests.Fixtures;

namespace Chargehand.Modules.Economics.Tests;

/// <summary>Slice 1 of the subscription-dollars-and-stats spec: billed dollars, price-table dollars and subscription share per day, model and account.</summary>
public class StatsReportTests
{
    private static readonly PromptChain Chain = new([], new AsSent("v", "a", "m", "d"));

    private static StartRecord Start(string runId, DateTimeOffset started, string? actor) =>
        new(runId, started, new string('0', 32), new RunRequest("request/v1", "goal", new RequestContext(false, "default", Repository: new RepositoryRef("o/r", "abc123"))), 1, Actor: actor);

    private static CallRecord Call(string runId, string model, DateTimeOffset started, decimal? usd, string? credential = null, SubscriptionUsage? usage = null) =>
        new(runId, "n1", "worker", null, null, model, started, 1, new TokenCounts(1, 1, 0, 0, 0), usd, Chain, Credential: credential, SubscriptionUsage: usage);

    private static StatsReport Build(RunLogData data, DateTimeOffset? since = null) => StatsReportBuilder.Build(data, Now, since ?? Now.AddDays(-30));

    [Fact]
    public void An_api_key_call_is_billed_and_counts_at_api_price_the_same()
    {
        var data = new RunLogData([Start("a", Now.AddHours(-1), "alice")], [], [Call("a", "p/small", Now.AddHours(-1), 4m, CredentialKind.ApiKey)], []);

        var row = Build(data).Rows.Single();

        Assert.Equal(("alice", "p/small", 4m, 4m), (row.Account, row.Model, row.BilledUsd, row.UsdAtApiPrice));
        Assert.Null(row.SevenDaySharePts);
        Assert.Null(row.FiveHourSharePts);
    }

    [Fact]
    public void A_subscription_call_is_not_billed_but_still_counts_at_api_price()
    {
        var usage = SubscriptionUsage.Of(null, new UsageWindow(0.10, Now.AddDays(3)));
        var data = new RunLogData([Start("a", Now.AddHours(-1), "alice")], [], [Call("a", "p/small", Now.AddHours(-1), 3m, CredentialKind.Subscription, usage)], []);

        var row = Build(data).Rows.Single();

        Assert.Equal((0m, 3m), (row.BilledUsd, row.UsdAtApiPrice));
        Assert.Null(row.FiveHourSharePts);
    }

    [Fact]
    public void The_seven_day_share_is_the_growth_between_this_models_own_readings_in_the_same_reset()
    {
        var resets = Now.AddDays(3);
        var first = SubscriptionUsage.Of(null, new UsageWindow(0.05, resets));
        var second = SubscriptionUsage.Of(null, new UsageWindow(0.15, resets));
        var data = new RunLogData([Start("a", Now.AddHours(-3), "alice")], [],
            [Call("a", "p/small", Now.AddHours(-3), 1m, CredentialKind.Subscription, first), Call("a", "p/small", Now.AddHours(-1), 1m, CredentialKind.Subscription, second)], []);

        var row = Build(data).Rows.Single();

        Assert.Equal(10m, row.SevenDaySharePts);
    }

    [Fact]
    public void Rows_group_by_day_model_and_account()
    {
        var data = new RunLogData(
            [Start("a", Now.AddHours(-1), "alice"), Start("b", Now.AddHours(-1), "bob")],
            [],
            [
                Call("a", "p/small", Now.AddHours(-1), 1m, CredentialKind.ApiKey),
                Call("a", "p/small", Now.AddHours(-2), 2m, CredentialKind.ApiKey),
                Call("b", "p/small", Now.AddHours(-1), 5m, CredentialKind.ApiKey),
                Call("b", "p/big", Now.AddHours(-1), 7m, CredentialKind.ApiKey),
            ], []);

        var rows = Build(data).Rows;

        Assert.Equal(3, rows.Count);
        Assert.Equal(3m, rows.Single(r => r.Account == "alice" && r.Model == "p/small").BilledUsd);
        Assert.Equal(5m, rows.Single(r => r.Account == "bob" && r.Model == "p/small").BilledUsd);
        Assert.Equal(7m, rows.Single(r => r.Account == "bob" && r.Model == "p/big").BilledUsd);
    }

    [Fact]
    public void A_call_with_no_actor_on_its_start_counts_under_owner_and_one_with_no_start_counts_under_unknown()
    {
        var data = new RunLogData(
            [Start("a", Now.AddHours(-1), null)],
            [],
            [Call("a", "p/small", Now.AddHours(-1), 1m, CredentialKind.ApiKey), Call("missing", "p/small", Now.AddHours(-1), 2m, CredentialKind.ApiKey)], []);

        var rows = Build(data).Rows;

        Assert.Equal(StatsReportBuilder.OwnerAccount, rows.Single(r => r.BilledUsd == 1m).Account);
        Assert.Equal(StatsReportBuilder.UnknownAccount, rows.Single(r => r.BilledUsd == 2m).Account);
    }

    [Fact]
    public void Calls_before_since_are_left_out()
    {
        var data = new RunLogData([Start("a", Now.AddDays(-20), "alice")], [],
            [Call("a", "p/small", Now.AddDays(-20), 4m, CredentialKind.ApiKey), Call("a", "p/small", Now.AddHours(-1), 1m, CredentialKind.ApiKey)], []);

        var rows = Build(data, Now.AddDays(-7)).Rows;

        Assert.Equal(1m, Assert.Single(rows).BilledUsd);
    }

    [Fact]
    public void A_record_with_no_credential_is_billed_as_an_api_key_call()
    {
        var data = new RunLogData([Start("a", Now.AddHours(-1), "alice")], [], [Call("a", "p/small", Now.AddHours(-1), 4m)], []);

        Assert.Equal(4m, Build(data).Rows.Single().BilledUsd);
    }

    [Fact]
    public async Task The_command_prints_a_row_per_group_and_json_on_request()
    {
        var data = new RunLogData([Start("a", Now.AddHours(-1), "alice")], [], [Call("a", "p/small", Now.AddHours(-1), 4m, CredentialKind.ApiKey)], []);
        var output = new StringWriter();

        var code = await StatsCli.RunAsync(["--since", "2026-10-01"], data, output, new StringWriter(), Now, _ => "", default);

        Assert.Equal(0, code);
        Assert.Contains("alice", output.ToString(), StringComparison.Ordinal);
        var jsonOutput = new StringWriter();
        Assert.Equal(0, await StatsCli.RunAsync(["--since", "2026-10-01", "--json"], data, jsonOutput, new StringWriter(), Now,
            report => System.Text.Json.JsonSerializer.Serialize(report, ContractJson.Options), default));
        Assert.Contains("stats/v1", jsonOutput.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_since_is_a_usage_error()
    {
        Assert.Equal(2, await StatsCli.RunAsync(["--since", "not a time"], new RunLogData([], [], [], []), new StringWriter(), new StringWriter(), Now, _ => "", default));
    }
}
