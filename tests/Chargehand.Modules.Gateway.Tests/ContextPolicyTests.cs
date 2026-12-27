using System.Text;
using System.Text.Json;
using Chargehand.Modules.Gateway.Api;

namespace Chargehand.Modules.Gateway.Tests;

/// <summary>CE-1/CE-2/CE-3 first slice: declared capabilities select native fields or the gateway fallback; no provider name is hardcoded.</summary>
public class ContextPolicyTests
{
    private const string Model = "m";

    private static readonly NativeContextDialect AnthropicDialect = new("anthropic-beta", "context-management-2025-06-27", "clear_tool_uses_20250919");

    private static ModelCapabilities Capabilities(ContextEditingMode editing = ContextEditingMode.Native, NativeContextDialect? dialect = null, decimal cacheRead = 0.3m, decimal cacheWrite = 3.75m, decimal input = 3m) =>
        new(Model, "frontier", 200_000, 8_000, editing, CompactionMode.NativeThreshold, CachingStyle.ExplicitBreakpoints,
            dialect ?? (editing == ContextEditingMode.Native ? AnthropicDialect : null), input, 15m, cacheRead, cacheWrite);

    private static ContextPolicy Policy(int keep = 2, int expectedCalls = 10, bool clearToolInputs = false, params string[] exclude) =>
        new("test-policy", new ContextPolicyMatch(Model: Model), keep, expectedCalls, clearToolInputs, exclude);

    private const string ToolBody = """
        {"model":"m","messages":[
          {"role":"assistant","content":[
            {"type":"tool_use","id":"u1","name":"Read","input":{"path":"a"}},
            {"type":"tool_use","id":"u2","name":"Bash","input":{"cmd":"ls"}},
            {"type":"tool_use","id":"u3","name":"Read","input":{"path":"b"}}
          ]},
          {"role":"user","content":[
            {"type":"tool_result","tool_use_id":"u1","content":"result one"},
            {"type":"tool_result","tool_use_id":"u2","content":[{"type":"text","text":"result two"}]},
            {"type":"tool_result","tool_use_id":"u3","content":"result three"}
          ]}
        ]}
        """;

    [Fact]
    public void The_trigger_is_derived_from_the_model_window_and_max_output()
    {
        var usage = new ContextUsage(0, 195_000, 0);

        var plan = ContextPolicyEngine.Derive(Capabilities(), Policy(), usage);

        Assert.NotNull(plan);
        Assert.Equal(ContextEditingMode.Native, plan!.Mode);
        Assert.Equal(192_000, plan.TriggerTokens);
        Assert.Equal(2, plan.KeepToolUses);
        Assert.True(plan.ClearAtLeastTokens > 0);
        Assert.Equal(AnthropicDialect, plan.Dialect);
    }

    [Fact]
    public void A_context_below_the_derived_trigger_is_left_alone()
    {
        Assert.Null(ContextPolicyEngine.Derive(Capabilities(), Policy(), new ContextUsage(0, 191_999, 0)));
    }

    [Fact]
    public void Clear_at_least_is_positive_only_when_saved_tokens_beat_the_cache_rewrite()
    {
        var caps = Capabilities(cacheRead: 0.3m, cacheWrite: 3.75m, input: 0m);
        var usage = new ContextUsage(0, 195_000, 0);

        Assert.Equal(108_334, ContextPolicyEngine.DeriveClearAtLeast(caps, Policy(expectedCalls: 10), usage));
        Assert.Equal(0, ContextPolicyEngine.DeriveClearAtLeast(caps, Policy(expectedCalls: 0), usage));
        Assert.Equal(0, ContextPolicyEngine.DeriveClearAtLeast(Capabilities(cacheRead: 0m, input: 0m), Policy(), usage));
        Assert.Equal(0, ContextPolicyEngine.DeriveClearAtLeast(caps, Policy(expectedCalls: 10), new ContextUsage(0, 0, 0)));
    }

    [Fact]
    public void Native_fields_are_selected_from_the_declared_dialect_not_a_provider_name()
    {
        var custom = new NativeContextDialect("x-context-beta", "ctx-v9", "clear_old_tools_v9", "ctx_edit", "ops");
        var caps = Capabilities(dialect: custom);
        var plan = ContextPolicyEngine.Derive(caps, Policy(clearToolInputs: true, exclude: ["Read"]), new ContextUsage(0, 195_000, 0));
        Assert.NotNull(plan);

        var applied = ContextPolicyEngine.Apply(plan!, Encoding.UTF8.GetBytes("""{"model":"m","messages":[]}"""), caps);

        Assert.NotNull(applied);
        Assert.Equal(ContextEditingMode.Native, applied!.Mode);
        Assert.Equal("ctx-v9", applied.Headers["x-context-beta"]);
        using var doc = JsonDocument.Parse(applied.Body);
        var edit = doc.RootElement.GetProperty("ctx_edit").GetProperty("ops")[0];
        Assert.Equal("clear_old_tools_v9", edit.GetProperty("type").GetString());
        Assert.Equal(192_000, edit.GetProperty("trigger").GetProperty("value").GetInt64());
        Assert.Equal(2, edit.GetProperty("keep").GetProperty("value").GetInt32());
        Assert.Equal(plan.ClearAtLeastTokens, edit.GetProperty("clear_at_least").GetProperty("value").GetInt64());
        Assert.True(edit.GetProperty("clear_tool_inputs").GetBoolean());
        Assert.Equal("Read", edit.GetProperty("exclude_tools")[0].GetString());
    }

    [Fact]
    public void A_client_set_context_management_is_never_overridden()
    {
        var caps = Capabilities();
        var plan = ContextPolicyEngine.Derive(caps, Policy(), new ContextUsage(0, 195_000, 0))!;
        var body = Encoding.UTF8.GetBytes("""{"model":"m","messages":[],"context_management":{"edits":[]}}""");

        Assert.Null(ContextPolicyEngine.Apply(plan, body, caps));
    }

    [Fact]
    public void The_fallback_clears_old_tool_results_and_keeps_the_newest()
    {
        var caps = Capabilities(ContextEditingMode.Gateway);
        var plan = ContextPolicyEngine.Derive(caps, Policy(keep: 1, clearToolInputs: true), new ContextUsage(0, 195_000, 0));
        Assert.NotNull(plan);

        var applied = ContextPolicyEngine.Apply(plan!, Encoding.UTF8.GetBytes(ToolBody), caps);

        Assert.NotNull(applied);
        Assert.Equal(ContextEditingMode.Gateway, applied!.Mode);
        Assert.Equal(2, applied.ClearedToolUses);
        Assert.Empty(applied.Headers);
        using var doc = JsonDocument.Parse(applied.Body);
        var messages = doc.RootElement.GetProperty("messages");
        var uses = messages[0].GetProperty("content");
        Assert.Empty(uses[0].GetProperty("input").EnumerateObject());
        Assert.Empty(uses[1].GetProperty("input").EnumerateObject());
        Assert.Equal("b", uses[2].GetProperty("input").GetProperty("path").GetString());
        var results = messages[1].GetProperty("content");
        Assert.Equal("[cleared tool result: u1]", results[0].GetProperty("content").GetString());
        Assert.Equal("[cleared tool result: u2]", results[1].GetProperty("content").GetString());
        Assert.Equal("result three", results[2].GetProperty("content").GetString());
    }

    [Fact]
    public void The_fallback_keeps_excluded_tools()
    {
        var caps = Capabilities(ContextEditingMode.Gateway);
        var plan = ContextPolicyEngine.Derive(caps, Policy(keep: 0, exclude: ["Bash"]), new ContextUsage(0, 195_000, 0))!;

        var applied = ContextPolicyEngine.Apply(plan, Encoding.UTF8.GetBytes(ToolBody), caps);

        Assert.NotNull(applied);
        Assert.Equal(2, applied!.ClearedToolUses);
        using var doc = JsonDocument.Parse(applied.Body);
        var results = doc.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal("[cleared tool result: u1]", results[0].GetProperty("content").GetString());
        Assert.Equal("result two", results[1].GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal("[cleared tool result: u3]", results[2].GetProperty("content").GetString());
    }

    [Fact]
    public void The_editor_is_selected_by_editing_mode_for_every_provider()
    {
        Assert.Same(NativeContextEditor.Instance, ContextEditors.For(ContextEditingMode.Native));
        Assert.Same(EmulatedContextEditor.Instance, ContextEditors.For(ContextEditingMode.Gateway));
        Assert.Same(NoContextEditor.Instance, ContextEditors.For(ContextEditingMode.None));
        Assert.Equal(ContextEditingMode.Native, NativeContextEditor.Instance.Mode);
        Assert.Equal(ContextEditingMode.Gateway, EmulatedContextEditor.Instance.Mode);
        Assert.Equal(ContextEditingMode.None, NoContextEditor.Instance.Mode);
    }

    [Fact]
    public void The_emulated_editor_rewrites_requests_for_providers_without_native_editing()
    {
        var caps = Capabilities(ContextEditingMode.Gateway);
        var plan = new ContextEditPlan(ContextEditingMode.Gateway, 192_000, 1, 1, true, [], null);

        var applied = EmulatedContextEditor.Instance.Apply(plan, Encoding.UTF8.GetBytes(ToolBody), caps);

        Assert.NotNull(applied);
        Assert.Equal(ContextEditingMode.Gateway, applied!.Mode);
        Assert.Equal(2, applied.ClearedToolUses);
        Assert.Contains("[cleared tool result: u1]", Encoding.UTF8.GetString(applied.Body));
    }

    [Fact]
    public void The_native_editor_only_emits_fields_when_the_plan_has_its_dialect()
    {
        var caps = Capabilities();
        var withoutDialect = new ContextEditPlan(ContextEditingMode.Native, 192_000, 2, 1, false, [], null);

        Assert.Null(NativeContextEditor.Instance.Apply(withoutDialect, Encoding.UTF8.GetBytes(ToolBody), caps));
    }

    [Fact]
    public void The_none_editor_leaves_a_request_untouched()
    {
        var caps = Capabilities(ContextEditingMode.None);
        var plan = new ContextEditPlan(ContextEditingMode.None, 192_000, 2, 1, false, [], null);

        Assert.Null(NoContextEditor.Instance.Apply(plan, Encoding.UTF8.GetBytes(ToolBody), caps));
    }

    [Fact]
    public void Native_without_a_dialect_falls_back_to_gateway_clearing()
    {
        var caps = new ModelCapabilities(Model, "frontier", 200_000, 8_000, ContextEditingMode.Native, CompactionMode.NativeThreshold,
            CachingStyle.ExplicitBreakpoints, null, 3m, 15m, 0.3m, 3.75m);
        var plan = ContextPolicyEngine.Derive(caps, Policy(keep: 1), new ContextUsage(0, 195_000, 0));

        Assert.NotNull(plan);
        Assert.Equal(ContextEditingMode.Gateway, plan!.Mode);
        Assert.Null(plan.Dialect);
    }

    [Fact]
    public async Task The_gateway_emits_native_context_management_and_merges_the_beta_header()
    {
        await using var rig = new ModelGatewayTests.Rig(_ => UsageAnswer(195_000), contextPolicy: PolicySet(Capabilities()));
        var token = ModelGatewayTests.Rig.Token();

        await (await rig.Post(token, body: """{"model":"m","messages":[]}""")).Content.ReadAsStringAsync();
        var second = await rig.Post(token, body: """{"model":"m","messages":[]}""", beta: "oauth-2025-04-20");
        await second.Content.ReadAsStringAsync();

        Assert.Equal(2, rig.Upstream.Calls.Count);
        Assert.DoesNotContain("context_management", rig.Upstream.Calls[0].Body);
        using var doc = JsonDocument.Parse(rig.Upstream.Calls[1].Body);
        Assert.Equal("clear_tool_uses_20250919", doc.RootElement.GetProperty("context_management").GetProperty("edits")[0].GetProperty("type").GetString());
        var beta = rig.Upstream.Calls[1].Request.Headers.GetValues("anthropic-beta").Single();
        Assert.Contains("oauth-2025-04-20", beta);
        Assert.Contains("context-management-2025-06-27", beta);
    }

    [Fact]
    public async Task The_gateway_preserves_a_client_set_context_management()
    {
        const string body = """{"model":"m","messages":[],"context_management":{"edits":[]}}""";
        await using var rig = new ModelGatewayTests.Rig(_ => UsageAnswer(195_000), contextPolicy: PolicySet(Capabilities()));
        var token = ModelGatewayTests.Rig.Token();

        await (await rig.Post(token)).Content.ReadAsStringAsync();
        await (await rig.Post(token, body: body)).Content.ReadAsStringAsync();

        Assert.Equal(body, rig.Upstream.Calls[1].Body);
        Assert.False(rig.Upstream.Calls[1].Request.Headers.Contains("anthropic-beta"));
    }

    [Fact]
    public async Task The_gateway_rewrites_tool_results_when_the_capability_has_no_native_editing()
    {
        await using var rig = new ModelGatewayTests.Rig(_ => UsageAnswer(195_000), contextPolicy: PolicySet(Capabilities(ContextEditingMode.Gateway)));
        var token = ModelGatewayTests.Rig.Token();

        await (await rig.Post(token)).Content.ReadAsStringAsync();
        await (await rig.Post(token, body: ToolBody)).Content.ReadAsStringAsync();

        Assert.Equal(2, rig.Upstream.Calls.Count);
        Assert.False(rig.Upstream.Calls[1].Request.Headers.Contains("anthropic-beta"));
        Assert.Contains("[cleared tool result: u1]", rig.Upstream.Calls[1].Body);
        Assert.Contains("result three", rig.Upstream.Calls[1].Body);
    }

    [Fact]
    public async Task Applied_edits_from_the_response_are_read_into_the_gateway_event()
    {
        const string stream =
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"id\":\"m1\",\"usage\":{\"input_tokens\":120,\"output_tokens\":1,\"cache_read_input_tokens\":195000}}}\n\n"
            + "event: message_delta\ndata: {\"type\":\"message_delta\",\"usage\":{\"output_tokens\":3},\"context_management\":{\"applied_edits\":[{\"type\":\"clear_tool_uses_20250919\",\"cleared_tool_uses\":4,\"cleared_input_tokens\":38000}]}}\n\n";
        await using var rig = new ModelGatewayTests.Rig(_ =>
            new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(stream, Encoding.UTF8, "text/event-stream") }, contextPolicy: PolicySet(Capabilities()));
        var token = ModelGatewayTests.Rig.Token();

        await (await rig.Post(token)).Content.ReadAsStringAsync();

        var e = Assert.Single(rig.Log);
        Assert.Equal(1, e.AppliedEdits);
        Assert.Equal(38_000, e.ClearedTokens);
        Assert.Equal(4, e.ClearedToolUses);
    }

    [Fact]
    public async Task Applied_edits_in_a_plain_json_response_are_read_too()
    {
        const string json = """{"id":"m1","usage":{"input_tokens":120,"output_tokens":3},"context_management":{"applied_edits":[{"type":"clear_tool_uses_20250919","cleared_tool_uses":7,"cleared_input_tokens":60000}]}}""";
        await using var rig = new ModelGatewayTests.Rig(_ =>
            new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }, contextPolicy: PolicySet(Capabilities()));
        var token = ModelGatewayTests.Rig.Token();

        await (await rig.Post(token)).Content.ReadAsStringAsync();

        var e = Assert.Single(rig.Log);
        Assert.Equal(1, e.AppliedEdits);
        Assert.Equal(60_000, e.ClearedTokens);
        Assert.Equal(7, e.ClearedToolUses);
    }

    [Fact]
    public async Task A_gateway_side_clearing_counts_one_applied_edit_and_its_cleared_tool_uses()
    {
        const string toolBody = """{"model":"m","messages":[{"role":"assistant","content":[{"type":"tool_use","id":"u1","name":"Read","input":{"path":"a"}},{"type":"tool_use","id":"u2","name":"Read","input":{"path":"b"}}]},{"role":"user","content":[{"type":"tool_result","tool_use_id":"u1","content":"result one"},{"type":"tool_result","tool_use_id":"u2","content":"result two"}]}]}""";
        await using var rig = new ModelGatewayTests.Rig(_ => UsageAnswer(195_000), contextPolicy: PolicySet(Capabilities(ContextEditingMode.Gateway)));
        var token = ModelGatewayTests.Rig.Token();

        await (await rig.Post(token)).Content.ReadAsStringAsync();
        await (await rig.Post(token, body: toolBody)).Content.ReadAsStringAsync();

        var e = rig.Log[1];
        Assert.Equal(1, e.AppliedEdits);
        Assert.Equal(1, e.ClearedToolUses);
        Assert.Equal(0, e.ClearedTokens);
        Assert.Contains("[cleared tool result: u1]", rig.Upstream.Calls[1].Body);
    }

    private static ContextPolicySet PolicySet(ModelCapabilities capabilities) =>
        new([Policy(keep: 1, expectedCalls: 10, clearToolInputs: true)], [capabilities]);

    private static HttpResponseMessage UsageAnswer(long cacheRead) =>
        new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent($$"""{"id":"m","usage":{"input_tokens":0,"cache_read_input_tokens":{{cacheRead}},"output_tokens":1} }""", Encoding.UTF8, "application/json"),
        };
}
