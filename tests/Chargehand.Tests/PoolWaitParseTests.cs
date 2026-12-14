using Chargehand.Modules.Pool.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

public sealed class PoolWaitParseTests
{
    [Theory]
    [InlineData("""{"state":"MERGED"}""", "merged")]
    [InlineData("""{"state":"CLOSED"}""", "closed without a merge")]
    [InlineData("""{"state":"OPEN"}""", null)]
    public void A_pull_request_ends_a_wait_when_it_is_merged_or_closed(string json, string? expected) =>
        Assert.Equal(expected, PoolWaitProbe.MergeOutcome(json));

    [Theory]
    [InlineData("""{"status":"in_progress","conclusion":""}""", null)]
    [InlineData("""{"status":"completed","conclusion":"success"}""", "completed, success")]
    [InlineData("""{"status":"completed","conclusion":"failure"}""", "completed, failure")]
    public void A_run_ends_a_wait_when_it_completes(string json, string? expected) =>
        Assert.Equal(expected, PoolWaitProbe.RunOutcome(json));

    [Fact]
    public void The_planner_action_becomes_the_advice_and_anything_else_is_none()
    {
        Assert.Equal(new WakeAdvice(true, "warm cache"), WsWakePlanner.Parse("""{"action":"resume","why":"warm cache","resume_usd":0.1}"""));
        Assert.Equal(new WakeAdvice(false, "cold"), WsWakePlanner.Parse("""{"action":"fresh","why":"cold"}"""));
        Assert.Null(WsWakePlanner.Parse("""{"action":"sleep"}"""));
        Assert.Null(WsWakePlanner.Parse("{}"));
    }

    [Theory]
    [InlineData("--repo=x#1")]
    [InlineData("owner/repo")]
    [InlineData("owner/repo#1 --web")]
    public async Task A_key_that_is_not_owner_repo_number_is_never_passed_to_gh(string key) =>
        await Assert.ThrowsAsync<ArgumentException>(() => new PoolWaitProbe("gh", TimeSpan.FromSeconds(1)).OutcomeAsync(new WaitCondition("merge", key), CancellationToken.None));
}
