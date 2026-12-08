using System.Text.Json;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Sessions.Api;
using static Chargehand.Modules.Sessions.Tests.SessionDriverTests;

namespace Chargehand.Modules.Sessions.Tests;

/// <summary>A Codex session through <see cref="SessionDriver"/> with a stand-in program that prints <c>codex exec --json</c> lines (ADR 0109): what it costs in API-key pricing, and how its usage limit
/// reaches <see cref="QuotaWait"/>.</summary>
public class CodexDriverTests
{
    private const string Started = """{"type":"thread.started","thread_id":"cx-1"}""";

    private const string Completed =
        """{"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":400,"output_tokens":50,"reasoning_output_tokens":30}}""";

    /// <summary>Codex's usage is the thread's running total: the second turn's line carries the first turn's tokens again.</summary>
    private const string CompletedAgain =
        """{"type":"turn.completed","usage":{"input_tokens":2000,"cached_input_tokens":800,"output_tokens":100,"reasoning_output_tokens":60}}""";

    private static readonly IReadOnlyDictionary<string, ModelPrice> Prices = new Dictionary<string, ModelPrice> { ["openai/gpt-5-codex"] = new(1m, 10m, 0.1m, 0m) };

    private static string Message(string text) =>
        JsonSerializer.Serialize(new { type = "item.completed", item = new { id = "item_0", type = "agent_message", text } });

    private static SessionOptions Codex(Workspace w, string script, SessionTask task) =>
        Options(w, "", task) with { Command = new SessionCommand("/bin/sh", [w.Dir.Write("codex.sh", script)], CodexAgent.Instance) };

    private static string LimitedThenDone(Workspace w, string limit) =>
        $"""
        echo "$*" | tr '\n' ' ' >> "{w.Dir.Path}/calls.txt"
        echo >> "{w.Dir.Path}/calls.txt"
        if [ ! -f "{w.Dir.Path}/seen" ]; then
          touch "{w.Dir.Path}/seen"
        {Emit(Started, """{"type":"turn.started"}""", JsonSerializer.Serialize(new { type = "error", message = limit }), JsonSerializer.Serialize(new { type = "turn.failed", error = new { message = limit } }))}
          exit 1
        fi
        {Emit(Started, Message("done\n" + Reported), Completed)}
        """;

    private static SessionOptions Waiting(Workspace w, string failure, List<TimeSpan> slept) =>
        Codex(w, LimitedThenDone(w, failure), Task() with { MaxMinutes = 60, QuotaWaitMinutes = null }) with
        {
            Delay = (d, _) =>
            {
                slept.Add(d);
                return System.Threading.Tasks.Task.CompletedTask;
            },
        };

    [Fact]
    public async Task A_codex_turns_tokens_are_priced_with_the_task_model_for_the_dollar_estimate()
    {
        using var w = new Workspace();
        var task = Task() with { Model = "gpt-5-codex", Prices = Prices };

        var outcome = await SessionDriver.RunAsync(Codex(w, Emit(Started, Message("done\n" + Reported), Completed), task), default);

        Assert.Equal(SessionStatus.Completed, outcome.Status);
        // 600 uncached input at 1, 50 output at 10 and 400 cached at 0.1, per million tokens.
        Assert.Equal(0.00114m, outcome.UsdEstimate);
        Assert.Equal(400L, outcome.CacheReadTokens);
    }

    [Fact]
    public async Task Two_codex_turns_are_priced_together()
    {
        using var w = new Workspace();
        var task = Task() with { Model = "gpt-5-codex", Prices = Prices };

        var outcome = await SessionDriver.RunAsync(Codex(w, Emit(Started, Message("partial"), Completed, Message("done\n" + Reported), CompletedAgain), task), default);

        Assert.Equal(0.00228m, outcome.UsdEstimate);
    }

    [Fact]
    public async Task Without_a_task_model_the_estimate_is_unknown_not_zero()
    {
        using var w = new Workspace();

        var outcome = await SessionDriver.RunAsync(Codex(w, Emit(Started, Message("done\n" + Reported), Completed), Task() with { Prices = Prices }), default);

        Assert.Null(outcome.UsdEstimate);
    }

    [Fact]
    public async Task Without_a_price_table_there_is_no_estimate()
    {
        using var w = new Workspace();

        var outcome = await SessionDriver.RunAsync(Codex(w, Emit(Started, Message("done\n" + Reported), Completed), Task() with { Model = "gpt-5-codex" }), default);

        Assert.Null(outcome.UsdEstimate);
    }

    [Theory]
    [InlineData("You’ve hit your usage limit. Upgrade to Plus to continue using Codex (https://chatgpt.com/explore/plus), or try again later.")]
    [InlineData("You’ve hit your usage limit for GPT-5-Codex. Switch to another model now, or try again later.")]
    [InlineData("exceeded retry limit, last status: 429 Too Many Requests, request id: req_1")]
    public async Task A_codex_usage_limit_waits_then_resumes_the_same_thread_with_codexs_resume_command(string limit)
    {
        using var w = new Workspace();
        var slept = new List<TimeSpan>();

        var outcome = await SessionDriver.RunAsync(Waiting(w, limit, slept), default);

        Assert.Equal(SessionStatus.Completed, outcome.Status);
        // No reset time in the text: the default backoff.
        Assert.Equal([UsageLimit.DefaultBackoff + QuotaWait.Margin], slept);
        var calls = File.ReadAllLines(Path.Combine(w.Dir.Path, "calls.txt"));
        Assert.Equal(2, calls.Length);
        Assert.DoesNotContain("resume", calls[0]);
        Assert.Contains("resume cx-1 " + QuotaWait.ResumePrompt, calls[1]);
    }

    [Fact]
    public async Task A_codex_usage_limit_that_names_its_reset_waits_until_then_not_for_the_default_backoff()
    {
        using var w = new Workspace();
        var slept = new List<TimeSpan>();
        var reset = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow.AddMinutes(25), TimeZoneInfo.Local);
        var stamp = reset.Date == TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.Local).Date
            ? reset.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)
            : $"{reset:MMM} {reset.Day}{Ordinal(reset.Day)}, {reset:yyyy} {reset.ToString("h:mm tt", System.Globalization.CultureInfo.InvariantCulture)}";

        var outcome = await SessionDriver.RunAsync(Waiting(w, $"You’ve hit your usage limit. Try again at {stamp}.", slept), default);

        Assert.Equal(SessionStatus.Completed, outcome.Status);
        var wait = Assert.Single(slept);
        Assert.InRange(wait, TimeSpan.FromMinutes(23), TimeSpan.FromMinutes(26) + QuotaWait.Margin);
    }

    private static string Ordinal(int day) => day is >= 11 and <= 13 ? "th" : (day % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" };

    [Theory]
    [InlineData("Quota exceeded. Check your plan and billing details.")]
    [InlineData("Your API key has reached its spend limit.")]
    [InlineData("Your workspace is out of credits. Add credits to continue.")]
    public async Task A_codex_billing_or_spend_failure_does_not_wait(string failure)
    {
        using var w = new Workspace();
        var slept = new List<TimeSpan>();

        var outcome = await SessionDriver.RunAsync(Waiting(w, failure, slept), default);

        Assert.NotEqual(SessionStatus.Completed, outcome.Status);
        Assert.Empty(slept);
        Assert.Single(File.ReadAllLines(Path.Combine(w.Dir.Path, "calls.txt")));
    }

    [Fact]
    public void The_hosts_a_codex_session_reaches_depend_on_the_login_and_claude_adds_none()
    {
        Assert.Equal(["chatgpt.com", "auth.openai.com"], CodexAgent.Instance.EgressHosts(true));
        Assert.Equal(["api.openai.com"], CodexAgent.Instance.EgressHosts(false));
        Assert.Empty(ClaudeCodeAgent.Instance.EgressHosts(true));
        Assert.Empty(ClaudeCodeAgent.Instance.EgressHosts(false));
    }
}
