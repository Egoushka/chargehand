using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Modules.Sessions.Tests;

/// <summary>Reading the reset time out of Codex's usage-limit text (wording from openai/codex <c>format_retry_timestamp</c>).</summary>
public class CodexUsageLimitTests
{
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("You’ve hit your usage limit. Try again at 3:04 PM.", "2026-12-08T15:04:00+02:00")]
    [InlineData("You’ve hit your usage limit. Upgrade to Plus to continue using Codex (https://chatgpt.com/explore/plus), or try again at Dec 9th, 2026 3:04 PM.", "2026-12-09T15:04:00+02:00")]
    [InlineData("You’ve hit your usage limit. Try again at Jan 1st, 2027 12:00 AM.", "2027-01-01T00:00:00+02:00")]
    [InlineData("You’ve hit your usage limit. Try again at Dec 22nd, 2026 11:59 PM.", "2026-12-22T23:59:00+02:00")]
    [InlineData("You’ve hit your usage limit. Try again at Dec 13th, 2026 9:30 AM.", "2026-12-13T09:30:00+02:00")]
    public void An_absolute_time_is_read_in_the_zone_of_the_process_that_wrote_it(string text, string expected) =>
        Assert.Equal(DateTimeOffset.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), CodexUsageLimit.ResetsAt(text, Now, Zone));

    [Theory]
    [InlineData("rate limit reached. Please try again in 2 days 3 hours", 51 * 3600)]
    [InlineData("rate limit reached. Please try again in 6m0s.", 360)]
    [InlineData("Rate limit. Try again in 1 hour, 5 minutes and 30 seconds.", 3930)]
    [InlineData("Rate limit. Try again in 1.5s", 1.5)]
    public void A_duration_is_added_to_now(string text, double seconds) =>
        Assert.Equal(Now + TimeSpan.FromSeconds(seconds), CodexUsageLimit.ResetsAt(text, Now, Zone));

    [Theory]
    [InlineData("You’ve hit your usage limit. Try again later.")]
    [InlineData("exceeded retry limit, last status: 429 Too Many Requests")]
    [InlineData("")]
    [InlineData(null)]
    public void Text_without_a_reset_gives_none(string? text) => Assert.Null(CodexUsageLimit.ResetsAt(text, Now, Zone));

    [Fact]
    public void The_agent_reads_codexs_wording_and_falls_back_to_a_gateways_retry_after()
    {
        Assert.NotNull(CodexAgent.Instance.ResetsAt("You’ve hit your usage limit. Try again at Dec 9th, 2026 3:04 PM.", Now));
        Assert.Equal(Now.AddSeconds(30), CodexAgent.Instance.ResetsAt("429 retry-after: 30", Now));
    }
}
