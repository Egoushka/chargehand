using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Driven;
using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Tests;

/// <summary>ADR 0109: a batch whose sessions run Codex needs no claude_code block, gives the session Codex's credential and none of Claude Code's, and allows Codex's hosts.</summary>
public sealed class CodexBatchTests
{
    private static readonly string[] ClaudeVariables = ["ANTHROPIC_API_KEY", "ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_SUBAGENT_MODEL"];

    private static readonly Dictionary<string, ModelPrice> CodexPrices = new() { ["gpt-5-codex"] = new(1.25m, 10m, 0.125m, 1.25m) };

    private static async Task<DrivenRunTests.Rig> RunAsync(CodexSettings codex)
    {
        var rig = new DrivenRunTests.Rig(codex: codex, prices: CodexPrices);
        await rig.Run.RunAsync(DrivenRunTests.Request("Add a retry"), "run-batch-codex", DrivenRunTests.Token, default);
        return rig;
    }

    [Fact]
    public async Task An_api_key_session_gets_the_key_as_CODEX_API_KEY_and_no_claude_variable_and_the_api_host()
    {
        using var rig = await RunAsync(new CodexSettings("0.1.0", ApiKeySecret: "codex-key", Model: "gpt-5-codex"));

        var spec = Assert.Single(rig.Engine.Started);
        Assert.Equal("value-of-codex-key", spec.Env["CODEX_API_KEY"]);
        Assert.DoesNotContain(spec.Env.Keys, ClaudeVariables.Contains);
        Assert.Null(spec.CodexHome);
        var egress = Assert.Single(rig.Engine.Egresses);
        Assert.Null(egress.Gateway);
        Assert.Contains("api.openai.com", egress.Allow);
        Assert.DoesNotContain("chatgpt.com", egress.Allow);
    }

    [Fact]
    public async Task A_subscription_home_session_mounts_the_home_with_no_credential_variable_and_the_login_hosts()
    {
        using var rig = await RunAsync(new CodexSettings("0.1.0", Home: "/srv/codex-home"));

        var spec = Assert.Single(rig.Engine.Started);
        Assert.Equal("/srv/codex-home", spec.CodexHome);
        Assert.False(spec.Env.ContainsKey("CODEX_API_KEY"));
        Assert.DoesNotContain(spec.Env.Keys, ClaudeVariables.Contains);
        var egress = Assert.Single(rig.Engine.Egresses);
        Assert.Null(egress.Gateway);
        Assert.Contains("chatgpt.com", egress.Allow);
        Assert.Contains("auth.openai.com", egress.Allow);
        Assert.DoesNotContain("api.openai.com", egress.Allow);
    }

    [Fact]
    public async Task A_claude_batch_allows_none_of_codexs_hosts()
    {
        using var rig = new DrivenRunTests.Rig();
        await rig.Run.RunAsync(DrivenRunTests.Request("Add a retry"), "run-batch-claude", DrivenRunTests.Token, default);

        var egress = Assert.Single(rig.Engine.Egresses);
        Assert.DoesNotContain(egress.Allow, h => h is "api.openai.com" or "chatgpt.com" or "auth.openai.com");
        Assert.True(Assert.Single(rig.Engine.Started).Env.ContainsKey("CLAUDE_CODE_OAUTH_TOKEN"));
    }

    [Fact]
    public async Task Naming_codex_without_a_codex_block_is_refused_at_the_batch_start()
    {
        using var rig = new DrivenRunTests.Rig(agent: DrivenAgents.Codex);

        var result = await rig.Run.RunAsync(DrivenRunTests.Request("Add a retry"), "run-batch-none", DrivenRunTests.Token, default);

        Assert.Equal(ErrorCode.InvalidRequest, result.Error!.Code);
        Assert.Contains("no codex block", result.Error.Message);
        Assert.Empty(rig.Engine.Calls);
    }

    [Fact]
    public void A_codex_session_labels_its_provenance_codex_and_a_claude_session_claude_code()
    {
        Assert.Equal("codex", DrivenTaskInput.LabelOf(DrivenAgents.Codex));
        Assert.Equal("claude-code", DrivenTaskInput.LabelOf(null));
        Assert.Equal("claude-code", DrivenTaskInput.LabelOf(DrivenAgents.ClaudeCode));
    }

    [Fact]
    public async Task An_api_key_run_whose_model_has_no_price_is_refused_as_uncapped_before_anything_is_created()
    {
        using var rig = new DrivenRunTests.Rig(codex: new CodexSettings("0.1.0", ApiKeySecret: "codex-key", Model: "gpt-unpriced"), prices: CodexPrices);

        var result = await rig.Run.RunAsync(DrivenRunTests.Request("Add a retry"), "run-batch-uncapped", DrivenRunTests.Token, default);

        Assert.Equal(ErrorCode.RuntimeUncapped, result.Error!.Code);
        Assert.Contains("gpt-unpriced", result.Error.Message);
        Assert.Empty(rig.Engine.Calls);
    }

    [Fact]
    public async Task An_api_key_run_without_a_model_is_refused_as_uncapped()
    {
        using var rig = new DrivenRunTests.Rig(codex: new CodexSettings("0.1.0", ApiKeySecret: "codex-key"), prices: CodexPrices);

        var result = await rig.Run.RunAsync(DrivenRunTests.Request("Add a retry"), "run-batch-nomodel", DrivenRunTests.Token, default);

        Assert.Equal(ErrorCode.RuntimeUncapped, result.Error!.Code);
        Assert.Empty(rig.Engine.Calls);
    }

    [Fact]
    public async Task A_home_run_is_never_refused_for_a_missing_price()
    {
        using var rig = new DrivenRunTests.Rig(codex: new CodexSettings("0.1.0", Home: "/srv/codex-home", Model: "gpt-unpriced"), prices: CodexPrices);

        var result = await rig.Run.RunAsync(DrivenRunTests.Request("Add a retry"), "run-batch-home", DrivenRunTests.Token, default);

        Assert.Null(result.Error);
        Assert.Single(rig.Engine.Started);
    }

    [Fact]
    public void A_home_caps_the_batch_to_one_session_per_distinct_home_and_an_api_key_does_not()
    {
        var request = DrivenRunTests.Request("a", "b", "c");
        var options = new BatchOptions(true, 4);

        var home = DrivenBatch.Limits(request, CodexBatch.Limit(options, new CodexSettings("0.1.0", Home: "/srv/codex-home")), new DrivenPreset(), 1m, false, null);
        var key = DrivenBatch.Limits(request, CodexBatch.Limit(options, new CodexSettings("0.1.0", ApiKeySecret: "k")), new DrivenPreset(), 1m, true, null);

        Assert.Equal(1, home.MaxParallel);
        Assert.Equal(3, key.MaxParallel);
        Assert.Single(CodexBatch.Homes(new CodexSettings("0.1.0", Home: "/srv/codex-home")));
        Assert.Empty(CodexBatch.Homes(new CodexSettings("0.1.0", ApiKeySecret: "k")));
    }

    [Fact]
    public void Best_of_N_is_not_wrapped_on_a_home_but_is_on_an_api_key_and_on_claude()
    {
        Assert.False(CodexBatch.WrapsBestOfN(new CodexSettings("0.1.0", Home: "/srv/codex-home")));
        Assert.True(CodexBatch.WrapsBestOfN(new CodexSettings("0.1.0", ApiKeySecret: "k")));
        Assert.True(CodexBatch.WrapsBestOfN(null));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_codex_batch_has_no_model_gateway_route_and_no_token_exchange(bool home)
    {
        var codex = home ? new CodexSettings("0.1.0", Home: "/srv/codex-home") : new CodexSettings("0.1.0", ApiKeySecret: "k");
        var setup = new BatchSetup(null!, new DrivenSettings(true), null, "registry.test/session:latest", new DrivenPreset(), "", null, !home, null!, null, new Dictionary<string, string>(),
            [new RunnerSite(new DrivenRunnerEntry("box", "http://box.internal:4310", "runner-key-item"), null!, null!, null!)], null, null, codex, codex.Version);

        var route = Assert.Single(SiteRoute.Of(setup, home ? "run-token-key" : null));

        Assert.Null(route.Model);
        Assert.Null(route.Exchange);
    }
}
