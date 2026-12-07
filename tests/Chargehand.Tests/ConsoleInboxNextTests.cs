using Chargehand.Contracts;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary><c>GET /v1/next</c> and the <c>next_action</c> and <c>proposal_id</c> of inbox items (chargehand#1142).</summary>
public class ConsoleInboxNextTests
{
    [Fact]
    public async Task Next_serves_only_the_decide_lane_and_each_item_names_its_next_action()
    {
        await using var rig = await ConsoleRig.StartAsync();
        var at = ConsoleRig.Now;
        await ConsoleSeed.BatchAsync(rig.Log, "b-q", null, at.AddHours(-5), new SeedTask("t1", "needs_input", Goal: "Pick a queue", Questions: ["Which queue?"]));
        var failed = ConsoleSeed.Start("run-failed", Runs.DraftRequest(), null, at.AddHours(-7));
        await rig.Log.AppendAsync(failed, default);
        await rig.Log.AppendAsync(ConsoleSeed.Finish(failed, ConsoleSeed.Result("run-failed", ResultStatus.Failed, "over budget", error: new ResultError(ErrorCode.CostCapReached, "over budget", false, "raise it")), at.AddHours(-7)), default);

        var next = await ConsoleRig.Get(rig.Owner, "/v1/next");
        var inbox = await ConsoleRig.Get(rig.Owner, "/v1/inbox");

        Assert.Equal("inbox/v1", next.GetProperty("contract_version").GetString());
        var ids = next.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()).ToList();
        Assert.Equal(["question:b-q:t1"], ids);
        Assert.All(next.GetProperty("items").EnumerateArray(), i => Assert.Equal("decide", i.GetProperty("lane").GetString()));
        Assert.Equal("answer", next.GetProperty("items")[0].GetProperty("next_action").GetString());
        Assert.All(inbox.GetProperty("items").EnumerateArray(), i => Assert.False(string.IsNullOrEmpty(i.GetProperty("next_action").GetString())));
    }

    [Fact]
    public async Task An_item_of_a_run_with_an_origin_carries_its_proposal_id()
    {
        await using var rig = await ConsoleRig.StartAsync();
        var at = ConsoleRig.Now;
        var request = Runs.DraftRequest() with { Origin = new RequestOrigin("kiwi", ProposalId: "p-42") };
        var start = ConsoleSeed.Start("run-p", request, null, at.AddHours(-3));
        await rig.Log.AppendAsync(start, default);
        await rig.Log.AppendAsync(ConsoleSeed.Finish(start, ConsoleSeed.Result("run-p", ResultStatus.Failed, "x", error: new ResultError(ErrorCode.CostCapReached, "x", false, null)), at.AddHours(-3)), default);

        var inbox = await ConsoleRig.Get(rig.Owner, "/v1/inbox");

        var item = inbox.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "failure:run-p");
        Assert.Equal("p-42", item.GetProperty("proposal_id").GetString());
    }
}
