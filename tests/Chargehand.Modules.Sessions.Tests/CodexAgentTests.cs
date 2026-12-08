using System.Text.Json;
using Chargehand.Kernel;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Sessions.Tests;

/// <summary>The Codex agent (ADR 0109): its argument lists, how its JSONL stream folds into the tally, and how its usage limit reads.</summary>
public class CodexAgentTests
{
    private const string Skill = "---\nname: change\ndescription: how to change\n---\nWork on: $ARGUMENTS\nHelpers live in ${CLAUDE_PLUGIN_ROOT}/bin\n";
    private const string Url = "http://chargehand.example:8080/mcp";
    private static readonly string[] Fixed = ["exec", "--json", "--skip-git-repo-check", "--dangerously-bypass-approvals-and-sandbox"];

    private static SessionTask Task(string? model = null, bool bare = false) =>
        new("run1", "Add a retry to the fetch client", "chargehand/run1", MaxTurns: 80, MaxMinutes: 5, NoProgressSeconds: 60, Model: model, Bare: bare);

    private static AgentTurn Turn(string pluginDir, string? model = null, string? mcpUrl = Url, bool bare = false) =>
        new(Task(model, bare), pluginDir, "/unused/mcp.json", "/unused/prompt.txt", null, "Report with REPORT markers.", mcpUrl);

    private static string PluginWithSkill(TempDir dir)
    {
        dir.Write("plugin/skills/change/SKILL.md", Skill);
        return Path.Combine(dir.Path, "plugin");
    }

    private static string ExpectedPrompt(string pluginDir) =>
        $"Work on: Add a retry to the fetch client\nHelpers live in {pluginDir}/bin\n\nReport with REPORT markers.";

    private static string[] Mcp => ["-c", $"mcp_servers.chargehand.url=\"{Url}\"", "-c", "mcp_servers.chargehand.bearer_token_env_var=\"CHARGEHAND_RUN_TOKEN\""];

    private const string AuthJson = """
        {"auth_mode":"chatgpt","OPENAI_API_KEY":null,"tokens":{"id_token":"eyJhbGciOiJSUzI1NiJ9.idpayload.idsig","access_token":"eyJhbGciOiJSUzI1NiJ9.accesspayload.accesssig","refresh_token":"rt_refresh-fixture-of-the-login","account_id":"0a1b"},"last_refresh":"2026-12-01T10:00:00Z"}
        """;

    [Fact]
    public void A_home_logins_tokens_are_secrets_and_its_short_markers_are_not()
    {
        using var dir = new TempDir();
        dir.Write("home/auth.json", AuthJson);

        var secrets = CodexAgent.Instance.FileSecrets(n => n == "CODEX_HOME" ? Path.Combine(dir.Path, "home") : null);

        Assert.Equal(3, secrets.Count);
        Assert.Contains("rt_refresh-fixture-of-the-login", secrets);
        Assert.DoesNotContain("chatgpt", secrets);
        Assert.DoesNotContain("0a1b", secrets);
        Assert.DoesNotContain("2026-12-01T10:00:00Z", secrets);
    }

    [Fact]
    public void A_refresh_token_in_a_diff_or_a_stream_line_is_caught_and_redacted()
    {
        using var dir = new TempDir();
        dir.Write("home/auth.json", AuthJson);
        var secrets = CodexAgent.Instance.FileSecrets(n => n == "CODEX_HOME" ? Path.Combine(dir.Path, "home") : null);
        const string leaked = "{\"text\":\"token is rt_refresh-fixture-of-the-login\"}";

        Assert.DoesNotContain("rt_refresh-fixture-of-the-login", SessionDriver.Redact(leaked, secrets), StringComparison.Ordinal);
        Assert.NotEmpty(DiffScan.ScanText(leaked, secrets));
    }

    [Fact]
    public void A_missing_or_unreadable_login_gives_no_secrets_and_claude_has_none_in_files()
    {
        using var dir = new TempDir();

        Assert.Empty(CodexAgent.Instance.FileSecrets(_ => null));
        Assert.Empty(CodexAgent.Instance.FileSecrets(_ => dir.Path));
        dir.Write("auth.json", "not json");
        Assert.Empty(CodexAgent.Instance.FileSecrets(_ => dir.Path));
        Assert.Empty(((ISessionAgent)ClaudeCodeAgent.Instance).FileSecrets(_ => dir.Path));
    }

    [Fact]
    public void A_first_turn_without_a_model_has_the_options_the_mcp_server_and_the_prompt_last()
    {
        using var dir = new TempDir();
        var plugin = PluginWithSkill(dir);

        var args = CodexAgent.Instance.FirstTurn(Turn(plugin));

        Assert.Equal([.. Fixed, .. Mcp, ExpectedPrompt(plugin)], args);
    }

    [Fact]
    public void A_first_turn_with_a_model_passes_it_before_the_mcp_overrides()
    {
        using var dir = new TempDir();
        var plugin = PluginWithSkill(dir);

        var args = CodexAgent.Instance.FirstTurn(Turn(plugin, model: "gpt-5-codex"));

        Assert.Equal([.. Fixed, "--model", "gpt-5-codex", .. Mcp, ExpectedPrompt(plugin)], args);
    }

    [Fact]
    public void A_resumed_turn_puts_every_option_before_resume_then_the_thread_and_the_prompt()
    {
        using var dir = new TempDir();
        var plugin = PluginWithSkill(dir);

        var args = CodexAgent.Instance.ResumedTurn(Turn(plugin), "thread-1", "Fix the failing check.");

        Assert.Equal([.. Fixed, .. Mcp, "resume", "thread-1", "Fix the failing check."], args);
    }

    [Fact]
    public void A_resumed_turn_with_a_model_keeps_the_model_before_resume()
    {
        using var dir = new TempDir();
        var plugin = PluginWithSkill(dir);

        var args = CodexAgent.Instance.ResumedTurn(Turn(plugin, model: "gpt-5-codex"), "thread-1", "Continue.");

        Assert.Equal([.. Fixed, "--model", "gpt-5-codex", .. Mcp, "resume", "thread-1", "Continue."], args);
    }

    [Fact]
    public void A_turn_without_an_mcp_address_has_no_mcp_overrides()
    {
        using var dir = new TempDir();
        var plugin = PluginWithSkill(dir);

        var first = CodexAgent.Instance.FirstTurn(Turn(plugin, mcpUrl: null));
        var resumed = CodexAgent.Instance.ResumedTurn(Turn(plugin, mcpUrl: null), "thread-1", "Continue.");

        Assert.Equal([.. Fixed, ExpectedPrompt(plugin)], first);
        Assert.Equal([.. Fixed, "resume", "thread-1", "Continue."], resumed);
    }

    [Fact]
    public void The_bare_arm_sends_the_goal_alone()
    {
        using var dir = new TempDir();
        var plugin = PluginWithSkill(dir);

        var args = CodexAgent.Instance.FirstTurn(Turn(plugin, mcpUrl: null, bare: true));

        Assert.Equal([.. Fixed, "Add a retry to the fetch client"], args);
    }

    [Fact]
    public void An_mcp_address_with_a_quote_is_written_as_a_toml_string()
    {
        using var dir = new TempDir();

        var args = CodexAgent.Instance.FirstTurn(Turn(PluginWithSkill(dir), mcpUrl: "http://x.example/a\"b\\c"));

        Assert.Contains("mcp_servers.chargehand.url=\"http://x.example/a\\\"b\\\\c\"", args);
    }

    [Fact]
    public void A_missing_skill_leaves_the_goal_and_the_system_prompt()
    {
        using var dir = new TempDir();

        var args = CodexAgent.Instance.FirstTurn(Turn(dir.Path, mcpUrl: null));

        Assert.Equal([.. Fixed, "Add a retry to the fetch client\n\nReport with REPORT markers."], args);
    }

    [Fact]
    public void The_agent_names_itself_and_its_secrets()
    {
        Assert.Equal("codex", CodexAgent.Instance.Name);
        Assert.Equal("codex", CodexAgent.Instance.Binary);
        Assert.Equal(["CODEX_API_KEY", "CHARGEHAND_RUN_TOKEN"], CodexAgent.Instance.SecretVariables);
        Assert.False(CodexAgent.Instance.SupportsGoalReminder);
    }

    [Fact]
    public void A_two_turn_stream_folds_to_the_session_id_the_summed_tokens_and_the_last_message()
    {
        var tally = new Tally();
        Fold(tally,
            """{"type":"thread.started","thread_id":"thread-9"}""",
            """{"type":"turn.started"}""",
            """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"first answer"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":400,"output_tokens":50,"reasoning_output_tokens":30}}""",
            """{"type":"turn.started"}""",
            """{"type":"item.completed","item":{"id":"i2","type":"command_execution","command":"ls","aggregated_output":"not text"}}""",
            """{"type":"item.completed","item":{"id":"i3","type":"agent_message","text":"second answer"}}""",
            """{"type":"turn.completed","usage":{"input_tokens":300,"cached_input_tokens":500,"cache_write_input_tokens":7,"output_tokens":20,"reasoning_output_tokens":0}}""");

        Assert.Equal("thread-9", tally.SessionId);
        Assert.Equal(["first answer", "second answer"], tally.Texts);
        Assert.Equal(2, tally.Results.Count);
        Assert.Equal("first answer", tally.Results[0].Text);
        Assert.Equal("second answer", tally.Results[1].Text);
        Assert.All(tally.Results, r => Assert.False(r.IsError));
        Assert.All(tally.Results, r => Assert.Null(r.CostUsd));
        Assert.Equal(new TokenCounts(600, 70, 0, 900, 7), tally.Sum());
    }

    [Fact]
    public void A_resumed_turn_that_repeats_the_threads_running_total_counts_only_what_is_new()
    {
        var tally = new Tally();
        Fold(tally,
            """{"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":400,"output_tokens":50,"reasoning_output_tokens":30}}""",
            """{"type":"turn.completed","usage":{"input_tokens":1500,"cached_input_tokens":700,"output_tokens":90,"reasoning_output_tokens":45}}""");

        Assert.Equal(new TokenCounts(800, 90, 0, 700, 0), tally.Sum());
    }

    [Fact]
    public void An_all_zero_total_does_not_make_the_next_turn_count_its_running_total_twice()
    {
        var tally = new Tally();
        Fold(tally,
            """{"type":"turn.completed","usage":{"input_tokens":0,"cached_input_tokens":0,"output_tokens":0,"reasoning_output_tokens":0}}""",
            """{"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":400,"output_tokens":50,"reasoning_output_tokens":30}}""",
            """{"type":"turn.completed","usage":{"input_tokens":1500,"cached_input_tokens":700,"output_tokens":90,"reasoning_output_tokens":45}}""");

        Assert.Equal(new TokenCounts(800, 90, 0, 700, 0), tally.Sum());
    }

    [Fact]
    public void Non_cached_input_never_goes_below_zero()
    {
        var tally = new Tally();
        Fold(tally, """{"type":"turn.completed","usage":{"input_tokens":10,"cached_input_tokens":25,"output_tokens":3}}""");

        Assert.Equal(new TokenCounts(0, 3, 0, 25, 0), tally.Results.Single().Totals);
    }

    [Fact]
    public void A_failed_turn_is_an_error_result_with_its_message()
    {
        var tally = new Tally();
        Fold(tally,
            """{"type":"thread.started","thread_id":"thread-3"}""",
            """{"type":"turn.started"}""",
            """{"type":"turn.failed","error":{"message":"the stream broke"}}""");

        var result = Assert.Single(tally.Results);
        Assert.True(result.IsError);
        Assert.Equal("the stream broke", result.Text);
        Assert.Null(result.Totals);
        Assert.Null(result.CostUsd);
    }

    [Fact]
    public void A_stream_error_event_is_an_error_result_with_its_message()
    {
        var tally = new Tally();
        Fold(tally, """{"type":"error","message":"model not found"}""");

        var result = Assert.Single(tally.Results);
        Assert.True(result.IsError);
        Assert.Equal("model not found", result.Text);
    }

    [Fact]
    public void An_unknown_event_changes_nothing()
    {
        var tally = new Tally();
        Fold(tally,
            """{"type":"mystery.event","thread_id":"not-a-thread","text":"not text","usage":{"input_tokens":5}}""",
            """{"type":"item.started","item":{"type":"agent_message","text":"half"}}""",
            """{"no_type":true}""");

        Assert.Null(tally.SessionId);
        Assert.Empty(tally.Texts);
        Assert.Empty(tally.Results);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"text\"")]
    [InlineData("""{"type":5}""")]
    [InlineData("""{"type":"thread.started","thread_id":7}""")]
    [InlineData("""{"type":"item.completed","item":"not an object"}""")]
    [InlineData("""{"type":"item.completed","item":{"type":"agent_message"}}""")]
    [InlineData("""{"type":"turn.completed","usage":"many"}""")]
    public void A_line_of_the_wrong_shape_does_not_throw(string json)
    {
        var tally = new Tally();

        var thrown = Record.Exception(() => Fold(tally, json));

        Assert.Null(thrown);
        Assert.Null(tally.SessionId);
        Assert.Empty(tally.Texts);
    }

    [Fact]
    public void A_malformed_line_between_good_ones_is_skipped_and_the_rest_still_folds()
    {
        var tally = new Tally();
        foreach (var raw in new[] { """{"type":"thread.started","thread_id":"thread-5"}""", """{"type":"turn.com""", """{"type":"turn.completed","usage":{"input_tokens":9,"output_tokens":1}}""" })
        {
            if (TryParse(raw, out var line))
            {
                CodexAgent.Instance.Fold(line, tally);
            }
        }

        Assert.Equal("thread-5", tally.SessionId);
        Assert.Equal(new TokenCounts(9, 1, 0, 0, 0), tally.Sum());
    }

    [Theory]
    [InlineData("You’ve hit your usage limit. Try again at Dec 9th, 2026 3:04 PM.")]
    [InlineData("You've hit your usage limit. Try again later.")]
    [InlineData("You’ve hit your usage limit for GPT-5-Codex. Switch to another model now, or try again later.")]
    public void Codexs_usage_limit_wording_is_a_usage_limit_with_either_apostrophe(string text) =>
        Assert.True(CodexAgent.Instance.IsUsageLimit(text, null));

    [Fact]
    public void An_http_429_is_a_usage_limit_whatever_the_text_says()
    {
        Assert.True(CodexAgent.Instance.IsUsageLimit(null, 429));
        Assert.True(CodexAgent.Instance.IsUsageLimit("something else", 429));
    }

    [Theory]
    [InlineData("Selected model is at capacity. Please try a different model.", null)]
    [InlineData("Selected model is at capacity. Please try a different model.", 503)]
    [InlineData("the stream broke", null)]
    [InlineData(null, null)]
    [InlineData("", 500)]
    public void A_capacity_message_or_another_failure_is_not_a_usage_limit(string? text, int? status) =>
        Assert.False(CodexAgent.Instance.IsUsageLimit(text, status));

    private static bool TryParse(string raw, out JsonElement line)
    {
        try
        {
            line = JsonDocument.Parse(raw).RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            line = default;
            return false;
        }
    }

    private static void Fold(Tally tally, params string[] lines)
    {
        foreach (var raw in lines)
        {
            using var doc = JsonDocument.Parse(raw);
            CodexAgent.Instance.Fold(doc.RootElement, tally);
        }
    }

    /// <summary>Records what the agent writes, and sums the per-turn totals the way the session's tally does.</summary>
    private sealed class Tally : ISessionTally
    {
        public string? LastText { get; private set; }

        public string? SessionId { get; private set; }

        public List<string> Texts { get; } = [];

        public List<AgentResult> Results { get; } = [];

        public void SetSessionId(string id) => SessionId = id;

        public void SetModel(string model)
        {
        }

        public void AddMessageUsage(string id, string? model, TokenCounts tokens)
        {
        }

        public void AddText(string text)
        {
            LastText = text;
            Texts.Add(text);
        }

        public void SetResult(AgentResult result) => Results.Add(result);

        public TokenCounts Sum() => Results.Where(r => r.Totals is not null).Select(r => r.Totals!).Aggregate(
            new TokenCounts(0, 0, 0, 0, 0),
            (a, t) => new TokenCounts(a.Input + t.Input, a.Output + t.Output, a.Reasoning + t.Reasoning, a.CacheRead + t.CacheRead, a.CacheWrite + t.CacheWrite));
    }
}
