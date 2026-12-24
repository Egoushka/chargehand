using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Modules.Batches.Tests;

/// <summary>Turning a request's <c>driven</c> block into resolved tasks and limits (ADR 0039).</summary>
public class DrivenBatchTests
{
    private sealed class FakeSource(Func<string, string> answer)
    {
        public List<string> Asked { get; } = [];

        public Task<string> ResolveAsync(string @ref, CancellationToken ct)
        {
            Asked.Add(@ref);
            return Task.FromResult(answer(@ref));
        }
    }

    private static RunRequest Request(RequestDriven driven) =>
        new("request/v1", "batch", new RequestContext(false, "driven", Repository: new RepositoryRef("/srv/r", "abc1234")), Driven: driven);

    private static readonly BatchOptions On = new(Enabled: true, MaxParallel: 2);
    private static readonly DrivenPreset Preset = new(MaxTokens: 1_500_000);

    [Fact]
    public async Task Goals_pass_through_and_refs_are_resolved_in_order()
    {
        var source = new FakeSource(r => $"goal for {r}");
        var request = Request(new RequestDriven([new DrivenTask("a", null, "Add a retry"), new DrivenTask("b", "ITEM-12", null), new DrivenTask("c", "ITEM-13", "Own text wins")]));
        var (ready, failed) = await DrivenBatch.PrepareAsync(request, On, source.ResolveAsync, default);
        Assert.Empty(failed);
        Assert.Equal([new ResolvedTask("a", null, "Add a retry"), new ResolvedTask("b", "ITEM-12", "goal for ITEM-12"), new ResolvedTask("c", "ITEM-13", "Own text wins")], ready);
        Assert.Equal(["ITEM-12"], source.Asked);                    // a task with both keeps its goal and does not ask the source
    }

    [Fact]
    public async Task A_ref_the_source_cannot_resolve_fails_that_task_only()
    {
        var source = new FakeSource(r => r == "BAD-1" ? throw new TaskSourceException("no item BAD-1") : $"goal for {r}");
        var request = Request(new RequestDriven([new DrivenTask("a", "OK-1", null), new DrivenTask("b", "BAD-1", null), new DrivenTask("c", null, "g")]));
        var (ready, failed) = await DrivenBatch.PrepareAsync(request, On, source.ResolveAsync, default);
        Assert.Equal(["a", "c"], ready.Select(t => t.Id));
        var failure = Assert.Single(failed);
        Assert.Equal("b", failure.Id);
        Assert.Equal(TaskState.Failed, failure.State);
        Assert.Equal(ErrorCode.InvalidRequest, failure.Error);
        Assert.Contains("no item BAD-1", failure.Detail);
    }

    [Fact]
    public async Task A_ref_with_no_task_source_configured_refuses_the_request_with_the_action()
    {
        var request = Request(new RequestDriven([new DrivenTask("a", "ITEM-1", null)]));
        var e = await Assert.ThrowsAsync<ChargehandException>(() => DrivenBatch.PrepareAsync(request, On, null, default));
        Assert.Equal(ErrorCode.InvalidRequest, e.Code);
        Assert.Contains("driven.task_source", e.Action);
        // goals alone need no source
        var (ready, _) = await DrivenBatch.PrepareAsync(Request(new RequestDriven([new DrivenTask("a", null, "g")])), On, null, default);
        Assert.Single(ready);
    }

    [Fact]
    public async Task Duplicate_ids_and_a_disabled_profile_refuse_the_request()
    {
        var duplicate = Request(new RequestDriven([new DrivenTask("a", null, "g"), new DrivenTask("a", null, "h")]));
        Assert.Equal(ErrorCode.InvalidRequest, (await Assert.ThrowsAsync<ChargehandException>(() => DrivenBatch.PrepareAsync(duplicate, On, null, default))).Code);
        var off = await Assert.ThrowsAsync<ChargehandException>(() => DrivenBatch.PrepareAsync(Request(new RequestDriven([new DrivenTask("a", null, "g")])), new BatchOptions(Enabled: false, MaxParallel: 2), null, default));
        Assert.Contains("driven.enabled", off.Action);
        Assert.Equal(ErrorCode.InvalidRequest, off.Code);
    }

    [Fact]
    public void Parallelism_is_the_smaller_of_the_request_and_the_operators_ceiling_and_with_neither_the_batchs_own_task_count()
    {
        static long Parallel(int? requested, int? profile, int tasks = 40) =>
            DrivenBatch.Limits(Request(new RequestDriven([.. Enumerable.Range(0, tasks).Select(i => new DrivenTask($"t{i}", null, "g"))], MaxParallel: requested, MaxTokensTotal: 1)), On with { MaxParallel = profile }, Preset, 2m, priced: false, null).MaxParallel;
        Assert.Equal(2, Parallel(null, 2));
        Assert.Equal(1, Parallel(1, 3));
        Assert.Equal(3, Parallel(4, 3));
        Assert.Equal(4, Parallel(4, 8));
        Assert.Equal(40, Parallel(null, null));
        Assert.Equal(7, Parallel(null, null, tasks: 7));
        Assert.Equal(32, Parallel(32, null));
    }

    [Fact]
    public void A_priced_batch_needs_a_dollar_cap()
    {
        var noCap = Request(new RequestDriven([new DrivenTask("a", null, "g")]));
        var usd = Assert.Throws<ChargehandException>(() => DrivenBatch.Limits(noCap, On, Preset, 2m, priced: true, null));
        Assert.Contains("max_usd_total", usd.Message);

        var withTokens = DrivenBatch.Limits(Request(new RequestDriven([new DrivenTask("a", null, "g")], MaxTokensTotal: 4_000_000)), On, Preset, 2m, priced: false, null);
        Assert.Equal(4_000_000, withTokens.MaxTokensTotal);
        Assert.Null(withTokens.MaxUsdTotal);
        Assert.Equal(new TaskLimits(1_500_000, null), withTokens.PerTask);          // subscription: no dollar cap per task either

        var withUsd = DrivenBatch.Limits(Request(new RequestDriven([new DrivenTask("a", null, "g")], MaxUsdTotal: 6m, MaxTokensTotal: 9_000_000)), On, Preset, 2m, priced: true, null);
        Assert.Equal(6m, withUsd.MaxUsdTotal);
        Assert.Equal(9_000_000, withUsd.MaxTokensTotal);                             // the token cap still applies when given
        Assert.Equal(new TaskLimits(1_500_000, 2m), withUsd.PerTask);
    }

    /// <summary>A scheduled batch names no token cap; on a subscription it gets the per-task cap once per task, which is what the
    /// scheduler reserves for each task before it starts one anyway.</summary>
    [Fact]
    public void A_subscription_batch_without_a_token_cap_gets_the_per_task_cap_for_each_task()
    {
        var two = Request(new RequestDriven([new DrivenTask("a", null, "g"), new DrivenTask("b", null, "h")]));
        var limits = DrivenBatch.Limits(two, On, Preset, 2m, priced: false, null);
        Assert.Equal(3_000_000, limits.MaxTokensTotal);
        Assert.Null(limits.MaxUsdTotal);
        Assert.Equal(new TaskLimits(1_500_000, null), limits.PerTask);
        Assert.Equal(2 * DrivenBatch.DefaultTaskTokens, DrivenBatch.Limits(two, On, new DrivenPreset(), 2m, priced: false, null).MaxTokensTotal);
    }

    /// <summary>The scheduler reserves a whole per-task cap before it starts a task, so a batch whose token cap is below it could never start one: the
    /// per-task cap shrinks to the batch's (a pool worker sends its token ceiling as the batch cap, ADR 0099).</summary>
    [Fact]
    public void A_batch_cap_below_the_per_task_cap_becomes_the_per_task_cap()
    {
        var one = Request(new RequestDriven([new DrivenTask("a", null, "g")], MaxTokensTotal: 150_000));

        Assert.Equal(new TaskLimits(150_000, null), DrivenBatch.Limits(one, On, Preset, 2m, priced: false, null).PerTask);
        Assert.Equal(new TaskLimits(150_000, null), DrivenBatch.Limits(one, On, new DrivenPreset(), 2m, priced: false, null).PerTask);
    }

    [Fact]
    public void A_chain_shares_what_the_stalled_task_left_and_never_more_than_the_batchs_caps()
    {
        TaskOutcome[] ended = [new("t1", TaskState.Failed, Usd: 0.4m, Tokens: 30_000)];

        var chain = DrivenBatch.ForChain(new BatchLimits(1, 150_000, 1m, new TaskLimits(150_000, 1m)), ended, 3);
        Assert.Equal((120_000L, 0.6m, new TaskLimits(40_000, 0.2m)), (chain.MaxTokensTotal, chain.MaxUsdTotal, chain.PerTask));

        var spent = DrivenBatch.ForChain(new BatchLimits(1, 30_000, null, new TaskLimits(30_000, null)), ended, 3);
        Assert.Equal((0L, new TaskLimits(30_000, null)), (spent.MaxTokensTotal, spent.PerTask));     // nothing left: no link fits, so none starts

        var open = DrivenBatch.ForChain(new BatchLimits(1, null, null, new TaskLimits(150_000, null)), ended, 3);
        Assert.Equal(new BatchLimits(1, null, null, new TaskLimits(150_000, null)), open);
    }
}
