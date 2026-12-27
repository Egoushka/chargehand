using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Sessions.Api;
using static Chargehand.Modules.Sessions.Tests.SessionDriverTests;

namespace Chargehand.Modules.Sessions.Tests;

/// <summary>Claude Code behind <see cref="ISessionAgent"/> (ADR 0109): its arguments, stream fold and limit test are what the driver had before the seam.</summary>
public class ClaudeCodeAgentTests
{
    private const string Tools = "Bash,Read,Edit,Write,Glob,Grep,mcp__chargehand__orchestrate,mcp__chargehand__result,mcp__chargehand__wait";

    private static AgentTurn Turn(SessionTask task, string? settings = "/tmp/settings.json") => new(task, "/opt/plugin", "/tmp/mcp.json", "/tmp/prompt.md", settings, "system text", "http://mcp.example/mcp");

    [Fact]
    public void A_first_turn_is_the_goal_after_the_skill_and_the_fixed_flags()
    {
        var task = Task() with { Model = "claude-sonnet-5-5", MaxUsd = 2.5m };
        string[] expected = ["-p", $"/chargehand:change {task.Goal}", "--plugin-dir", "/opt/plugin", "--permission-mode", "dontAsk", "--allowedTools", Tools,
            "--strict-mcp-config", "--mcp-config", "/tmp/mcp.json", "--append-system-prompt-file", "/tmp/prompt.md", "--output-format", "stream-json", "--verbose",
            "--model", "claude-sonnet-5-5", "--max-budget-usd", "2.5", "--settings", "/tmp/settings.json"];
        Assert.Equal(expected, ClaudeCodeAgent.Instance.FirstTurn(Turn(task)));
        Assert.Equal(expected, SessionDriver.ClaudeArgs(task, "/opt/plugin", "/tmp/mcp.json", "/tmp/prompt.md", "/tmp/settings.json"));
    }

    [Fact]
    public void A_first_turn_without_model_budget_or_settings_leaves_those_flags_out()
    {
        Assert.Equal(["-p", $"/chargehand:change {Task().Goal}", "--plugin-dir", "/opt/plugin", "--permission-mode", "dontAsk", "--allowedTools", Tools,
            "--strict-mcp-config", "--mcp-config", "/tmp/mcp.json", "--append-system-prompt-file", "/tmp/prompt.md", "--output-format", "stream-json", "--verbose"],
            ClaudeCodeAgent.Instance.FirstTurn(Turn(Task(), null)));
    }

    [Fact]
    public void A_resumed_turn_carries_the_prompt_and_ends_with_the_session_id()
    {
        var task = Task() with { Model = "claude-sonnet-5-5" };
        string[] expected = ["-p", "fix the check", "--plugin-dir", "/opt/plugin", "--permission-mode", "dontAsk", "--allowedTools", Tools,
            "--strict-mcp-config", "--mcp-config", "/tmp/mcp.json", "--append-system-prompt-file", "/tmp/prompt.md", "--output-format", "stream-json", "--verbose",
            "--model", "claude-sonnet-5-5", "--settings", "/tmp/settings.json", "--resume", "cc-1"];
        Assert.Equal(expected, ClaudeCodeAgent.Instance.ResumedTurn(Turn(task), "cc-1", "fix the check"));
        Assert.Equal(expected, SessionDriver.ClaudeArgs(task, "/opt/plugin", "/tmp/mcp.json", "/tmp/prompt.md", "/tmp/settings.json", ("cc-1", "fix the check")));
    }

    [Fact]
    public void A_bare_turn_is_the_goal_and_the_tools_for_a_first_and_a_resumed_turn_alike()
    {
        var task = Task() with { Bare = true, MaxUsd = 1m };
        string[] Expected(string prompt) => ["-p", prompt, "--permission-mode", "dontAsk", "--allowedTools", "Bash,Read,Edit,Write,Glob,Grep",
            "--strict-mcp-config", "--mcp-config", "/tmp/mcp.json", "--output-format", "stream-json", "--verbose", "--max-budget-usd", "1"];
        Assert.Equal(Expected(task.Goal), ClaudeCodeAgent.Instance.FirstTurn(Turn(task)));
        Assert.Equal(Expected(task.Goal), ClaudeCodeAgent.Instance.ResumedTurn(Turn(task), "cc-1", "ignored"));
    }

    [Fact]
    public void The_agent_names_its_program_its_secrets_and_that_it_takes_the_reminder()
    {
        var agent = ClaudeCodeAgent.Instance;
        Assert.Equal(("claude_code", "claude"), (agent.Name, agent.Binary));
        Assert.Equal(["ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "CHARGEHAND_RUN_TOKEN"], agent.SecretVariables);
        Assert.True(agent.SupportsGoalReminder);
    }

    [Fact]
    public void A_429_or_a_usage_limit_text_is_a_usage_limit_and_nothing_else_is()
    {
        var agent = ClaudeCodeAgent.Instance;
        Assert.True(agent.IsUsageLimit(null, 429));
        Assert.True(agent.IsUsageLimit("Claude AI usage limit reached|1760000000", null));
        Assert.False(agent.IsUsageLimit("tests failed", 500));
        Assert.False(agent.IsUsageLimit(null, null));
    }

    [Fact]
    public void The_stream_folds_into_the_tally_calls_the_old_tally_made()
    {
        var tally = new RecordingTally();
        foreach (var line in new[]
        {
            """{"type":"system","subtype":"init","session_id":"s-1","model":"m-1"}""",
            """{"type":"assistant","session_id":"s-1","message":{"id":"a1","model":"m-1","usage":{"input_tokens":10,"output_tokens":5,"cache_read_input_tokens":3,"cache_creation_input_tokens":2},"content":[{"type":"text","text":"hello"},{"type":"tool_use","name":"Bash"}]}}""",
            """{"type":"assistant","message":{"id":"a2","usage":{"input_tokens":0,"output_tokens":0},"content":[{"type":"text","text":"synthetic"}]}}""",
            """{"type":"result","is_error":true,"api_error_status":429,"total_cost_usd":0.25,"result":"limit","usage":{"input_tokens":11,"output_tokens":6,"cache_read_input_tokens":4,"cache_creation_input_tokens":1},"modelUsage":{"m-1":{"inputTokens":11,"outputTokens":6,"cacheReadInputTokens":4,"cacheCreationInputTokens":1}}}""",
            "[1]",
        })
            ClaudeCodeAgent.Instance.Fold(JsonDocument.Parse(line).RootElement, tally);
        Assert.Equal(["session s-1", "model m-1", "session s-1", "usage a1 m-1 10/5/3/2", "text hello", "text synthetic", "result True 429 0.25 11/6/4/1 m-1 limit"], tally.Calls);
    }

    [Fact]
    public void An_unknown_agent_name_is_refused_by_name_and_the_default_is_Claude_Code()
    {
        Assert.Same(ClaudeCodeAgent.Instance, SessionAgents.ByName(null));
        Assert.Same(ClaudeCodeAgent.Instance, SessionAgents.ByName(""));
        Assert.Same(ClaudeCodeAgent.Instance, SessionAgents.ByName("claude_code"));
        var e = Assert.Throws<ChargehandException>(() => SessionAgents.ByName("gemini"));
        Assert.Equal(ErrorCode.InvalidRequest, e.Code);
        Assert.Contains("unknown session agent 'gemini'", e.Message);
        Assert.Contains("claude_code", e.Message);
    }

    [Fact]
    public void A_command_without_an_agent_is_Claude_Code()
    {
        Assert.Same(ClaudeCodeAgent.Instance, new SessionCommand("/bin/sh", ["x.sh"]).Agent);
        Assert.Same(ClaudeCodeAgent.Instance, SessionCommand.Claude.Agent);
    }

    private sealed class RecordingTally : ISessionTally
    {
        public List<string> Calls { get; } = [];

        public string? LastText => null;

        public void SetSessionId(string id) => Calls.Add($"session {id}");

        public void SetModel(string model) => Calls.Add($"model {model}");

        public void AddMessageUsage(string id, string? model, TokenCounts t) => Calls.Add($"usage {id} {model} {t.Input}/{t.Output}/{t.CacheRead}/{t.CacheWrite}");

        public void AddText(string text) => Calls.Add($"text {text}");

        public void SetResult(AgentResult r) =>
            Calls.Add($"result {r.IsError} {r.ApiStatus} {r.CostUsd} {r.Totals!.Input}/{r.Totals.Output}/{r.Totals.CacheRead}/{r.Totals.CacheWrite} {string.Join(",", r.ModelUsage!.Keys)} {r.Text}");
    }
}
