using Chargehand.Runtimes.ClaudeCode.Api;
using Xunit;

namespace Chargehand.Tests;

/// <summary>The run id travels to a gateway as <c>x-chargehand-run</c>, so the gateway's log can say which run spent a call.</summary>
public sealed class ClaudeCodeRunHeaderTests
{
    [Fact]
    public void The_header_is_added_after_the_subscriptions_lines() =>
        Assert.Equal("x-bf-vk: k1\nx-chargehand-run: run-1", ClaudeCodeWorkerRuntime.WithRunHeader("x-bf-vk: k1", "run-1"));

    [Fact]
    public void On_the_fallback_it_is_the_only_line() =>
        Assert.Equal("x-chargehand-run: run-1", ClaudeCodeWorkerRuntime.WithRunHeader(null, "run-1"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("run-1\nx-bf-vk: stolen")]
    [InlineData("a:b")]
    public void No_run_id_or_an_unsafe_one_adds_nothing(string? runId) =>
        Assert.Equal("x-bf-vk: k1", ClaudeCodeWorkerRuntime.WithRunHeader("x-bf-vk: k1", runId));
}
