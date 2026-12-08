using System.Text.Json;
using Chargehand.Kernel;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Modules.Sessions.Tests;

/// <summary>A <c>codex exec --json</c> stream, line by line as the CLI prints it, folded by the agent (ADR 0109).</summary>
public class CodexStreamFixtureTests
{
    // Shapes read from openai/codex at commit 04710249572b1a54fd7a1cf568d53cc34e9c13a3 (2026-12-08), in codex-rs/exec/src/exec_events.rs and
    // codex-rs/exec/tests/suite/completion_backfill_tests.rs: a ThreadEvent is tagged by its "type", a ThreadItem carries its id next to the
    // item's own fields, Usage has input, cached input, cache write, output and reasoning output tokens, and a failed turn carries an error with a message.
    // Ids and text are synthetic.
    private static readonly string[] Success =
    [
        """{"type":"thread.started","thread_id":"0199a213-81c0-7800-8aa1-bbab2a035a53"}""",
        """{"type":"turn.started"}""",
        """{"type":"item.started","item":{"id":"item_0","type":"command_execution","command":"bash -lc ls","aggregated_output":"","exit_code":null,"status":"in_progress"}}""",
        """{"type":"item.completed","item":{"id":"item_0","type":"command_execution","command":"bash -lc ls","aggregated_output":"src\nREADME.md\n","exit_code":0,"status":"completed"}}""",
        """{"type":"item.completed","item":{"id":"item_1","type":"reasoning","text":"Looking at the tree."}}""",
        """{"type":"item.completed","item":{"id":"item_2","type":"agent_message","text":"Added the retry.\n```json\n{\"summary\":\"s\",\"claims\":[]}\n```"}}""",
        """{"type":"turn.completed","usage":{"input_tokens":24763,"cached_input_tokens":24448,"cache_write_input_tokens":0,"output_tokens":122,"reasoning_output_tokens":64}}""",
    ];

    [Fact]
    public void A_successful_turn_folds_to_the_thread_id_the_agents_last_message_and_the_turns_tokens()
    {
        var tally = Fold(Success);

        Assert.Equal("0199a213-81c0-7800-8aa1-bbab2a035a53", tally.SessionId);
        Assert.Equal(["Added the retry.\n```json\n{\"summary\":\"s\",\"claims\":[]}\n```"], tally.Texts);
        var result = Assert.Single(tally.Results);
        Assert.False(result.IsError);
        Assert.Equal(tally.Texts[0], result.Text);
        Assert.Equal(new TokenCounts(24763 - 24448, 122, 0, 24448, 0), result.Totals);
    }

    [Fact]
    public void Command_and_reasoning_items_and_the_turn_markers_add_no_text_and_no_result()
    {
        var tally = Fold(Success[..5]);

        Assert.Equal("0199a213-81c0-7800-8aa1-bbab2a035a53", tally.SessionId);
        Assert.Empty(tally.Texts);
        Assert.Empty(tally.Results);
        Assert.Empty(tally.Usage);
    }

    [Fact]
    public void A_completed_turn_prices_its_tokens_as_one_message_without_a_model_so_the_tally_uses_the_task_model()
    {
        var tally = Fold(Success);

        var (id, model, tokens) = Assert.Single(tally.Usage);
        Assert.StartsWith("codex-turn-", id);
        Assert.Null(model);
        Assert.Equal(new TokenCounts(315, 122, 0, 24448, 0), tokens);
    }

    [Fact]
    public void Two_turns_are_two_messages_with_their_own_ids()
    {
        var tally = Fold(Success[5..]);
        Fold(tally, Success[5..]);

        Assert.Equal(2, tally.Usage.Select(u => u.Id).Distinct().Count());
        Assert.Equal(2, tally.Results.Count);
    }

    [Fact]
    public void A_failed_turn_is_an_error_result_with_the_message_and_no_usage()
    {
        var tally = Fold(
            """{"type":"thread.started","thread_id":"t-1"}""",
            """{"type":"turn.started"}""",
            """{"type":"error","message":"Unknown model"}""",
            """{"type":"turn.failed","error":{"message":"Unknown model"}}""");

        Assert.Equal(2, tally.Results.Count);
        Assert.All(tally.Results, r => Assert.True(r.IsError));
        Assert.All(tally.Results, r => Assert.Equal("Unknown model", r.Text));
        Assert.All(tally.Results, r => Assert.Null(r.Totals));
        Assert.Empty(tally.Usage);
    }

    [Fact]
    public void A_usage_limit_failure_is_an_error_result_the_agent_reads_as_a_usage_limit()
    {
        var tally = Fold(
            """{"type":"thread.started","thread_id":"t-2"}""",
            """{"type":"turn.started"}""",
            """{"type":"error","message":"You\u2019ve hit your usage limit. Upgrade to Plus to continue using Codex (https://chatgpt.com/explore/plus), or try again at Dec 9th, 2026 3:04 PM."}""");

        var result = Assert.Single(tally.Results);
        Assert.True(result.IsError);
        Assert.True(CodexAgent.Instance.IsUsageLimit(result.Text, result.ApiStatus));
    }

    private static Tally Fold(params string[] lines) => Fold(new Tally(), lines);

    private static Tally Fold(Tally tally, params string[] lines)
    {
        foreach (var raw in lines)
        {
            using var doc = JsonDocument.Parse(raw);
            CodexAgent.Instance.Fold(doc.RootElement, tally);
        }

        return tally;
    }

    private sealed class Tally : ISessionTally
    {
        public string? LastText { get; private set; }

        public string? SessionId { get; private set; }

        public List<string> Texts { get; } = [];

        public List<AgentResult> Results { get; } = [];

        public List<(string Id, string? Model, TokenCounts Tokens)> Usage { get; } = [];

        public void SetSessionId(string id) => SessionId = id;

        public void SetModel(string model)
        {
        }

        public void AddMessageUsage(string id, string? model, TokenCounts tokens) => Usage.Add((id, model, tokens));

        public void AddText(string text)
        {
            LastText = text;
            Texts.Add(text);
        }

        public void SetResult(AgentResult result) => Results.Add(result);
    }
}
