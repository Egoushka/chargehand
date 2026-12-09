using Chargehand.Modules.Pool.Api;

namespace Chargehand.Modules.Pool.Tests;

/// <summary>A finished research or read item's answer is reused by repository, commit and normalised question (issue 1194).</summary>
public sealed class PoolResearchCacheTests
{
    private static readonly CancellationToken None = CancellationToken.None;

    [Fact]
    public async Task A_second_identical_item_at_the_same_commit_is_answered_without_a_worker()
    {
        using var kit = new PoolKit();
        var first = await kit.AddAsync("research", "Which files hold the pool's SQL?", kind: "research", commit: "abc1234");

        var tick = await kit.Pool.TickAsync(None);
        Assert.NotNull(tick.Worker);
        Assert.Single(kit.Starter.Requests);
        await kit.Pool.DoneAsync([first.Key], null, None, "the pool's SQL lives in SqlitePoolStore.cs");
        await kit.Pool.ReleaseAsync(tick.Worker!, null, None);

        var second = await kit.AddAsync("research", "Which files hold the pool's SQL?", kind: "research", commit: "abc1234");

        Assert.Equal(PoolStatus.Done, second.Status);
        Assert.Equal("cached", second.Reason);
        Assert.Equal("the pool's SQL lives in SqlitePoolStore.cs", second.Result);
        Assert.Single(kit.Starter.Requests);
        Assert.Equal("empty", (await kit.Pool.TickAsync(None)).Reason);
    }

    [Fact]
    public async Task The_same_question_at_another_commit_starts_a_worker()
    {
        using var kit = new PoolKit();
        var first = await kit.AddAsync("research", "Which files hold the pool's SQL?", kind: "research", commit: "abc1234");
        var firstTick = await kit.Pool.TickAsync(None);
        Assert.NotNull(firstTick.Worker);
        await kit.Pool.DoneAsync([first.Key], null, None, "the pool's SQL lives in SqlitePoolStore.cs");
        await kit.Pool.ReleaseAsync(firstTick.Worker!, null, None);

        await kit.AddAsync("research", "Which files hold the pool's SQL?", kind: "research", commit: "def5678");
        var second = await kit.Pool.TickAsync(None);

        Assert.NotNull(second.Worker);
        Assert.Equal(2, kit.Starter.Requests.Count);
    }

    [Fact]
    public async Task A_read_item_does_not_reuse_a_research_item_s_answer()
    {
        using var kit = new PoolKit();
        var research = await kit.AddAsync("research", "Which files hold the pool's SQL?", kind: "research", commit: "abc1234");
        var tick = await kit.Pool.TickAsync(None);
        await kit.Pool.DoneAsync([research.Key], null, None, "an answer");
        await kit.Pool.ReleaseAsync(tick.Worker!, null, None);

        var read = await kit.AddAsync("research", "Which files hold the pool's SQL?", kind: "read", commit: "abc1234");

        Assert.Equal(PoolStatus.Queued, read.Status);
        Assert.NotNull((await kit.Pool.TickAsync(None)).Worker);
        Assert.Equal(2, kit.Starter.Requests.Count);
    }

    [Fact]
    public void A_bad_kind_or_commit_is_refused()
    {
        Assert.Equal("invalid", new EnqueueRequest("owner/repo", "a", "t", "b", Kind: "build").Validate()?.Code);
        Assert.Equal("invalid", new EnqueueRequest("owner/repo", "a", "t", "b", Kind: "research").Validate()?.Code);
        Assert.Equal("invalid", new EnqueueRequest("owner/repo", "a", "t", "b", Kind: "research", Commit: "xyz").Validate()?.Code);
        Assert.Equal("invalid", new EnqueueRequest("owner/repo", "a", "t", "b", Commit: "abc1234").Validate()?.Code);
        Assert.Null(new EnqueueRequest("owner/repo", "a", "t", "b", Kind: "research", Commit: "abc1234").Validate());
    }
}
