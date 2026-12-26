using Chargehand.Modules.Gateway.Api;
using Chargehand.Tests;

namespace Chargehand.Modules.Gateway.Tests;

/// <summary>CE-1: <c>context-policy.d/*.toml</c> declares capabilities and policies; thresholds never appear in the data.</summary>
public class ContextPolicyFilesTests
{
    private const string Sample = """
        # Anthropic-class models
        [[model]]
        model = "claude-sonnet-4-6"
        model_class = "frontier"
        window_tokens = 200000
        max_output_tokens = 64000
        context_editing = "native"
        compaction = "native_threshold"
        caching = "explicit_breakpoints"
        input_per_mtok = 3
        output_per_mtok = 15
        cache_read_per_mtok = 0.3
        cache_write_per_mtok = 3.75

        [model.native]
        beta_header_name = "anthropic-beta"
        beta_header_value = "context-management-2025-06-27"
        strategy = "clear_tool_uses_20250919"
        request_field = "context_management"
        edits_field = "edits"

        [[model]]
        model = "qwen3-8b"
        model_class = "local"
        window_tokens = 32768
        max_output_tokens = 4096
        context_editing = "gateway"
        compaction = "none"
        caching = "none"

        [[policy]]
        name = "frontier-keep-2"
        model_class = "frontier"
        keep_tool_uses = 2
        expected_calls = 10
        clear_tool_inputs = true
        exclude_tools = ["Read", "Glob"]
        enabled = true

        [[policy]]
        name = "local-keep-1"
        model = "qwen3-*"
        keep_tool_uses = 1
        expected_calls = 4
        """;

    [Fact]
    public void A_file_declares_models_capabilities_and_policies()
    {
        var loaded = ContextPolicyFiles.Parse("sample.toml", Sample);

        Assert.Empty(loaded.Errors);
        var set = Assert.IsType<ContextPolicySet>(loaded.Set);
        Assert.Equal(2, set.Models.Count);
        var frontier = set.Models[0];
        Assert.Equal("claude-sonnet-4-6", frontier.Model);
        Assert.Equal("frontier", frontier.ModelClass);
        Assert.Equal(200_000, frontier.WindowTokens);
        Assert.Equal(64_000, frontier.MaxOutputTokens);
        Assert.Equal(ContextEditingMode.Native, frontier.ContextEditing);
        Assert.Equal(CompactionMode.NativeThreshold, frontier.Compaction);
        Assert.Equal(CachingStyle.ExplicitBreakpoints, frontier.Caching);
        Assert.Equal(new NativeContextDialect("anthropic-beta", "context-management-2025-06-27", "clear_tool_uses_20250919"), frontier.NativeContextEditing);
        Assert.Equal(3m, frontier.InputPerMtok);
        Assert.Equal(3.75m, frontier.CacheWritePerMtok);
        Assert.Equal("qwen3-8b", set.Models[1].Model);
        Assert.Equal(ContextEditingMode.Gateway, set.Models[1].ContextEditing);
        Assert.Null(set.Models[1].NativeContextEditing);
        Assert.Equal(2, set.Policies.Count);
        var policy = set.Policies[0];
        Assert.Equal("frontier-keep-2", policy.Name);
        Assert.Equal("frontier", policy.Match.ModelClass);
        Assert.Equal(2, policy.KeepToolUses);
        Assert.Equal(10, policy.ExpectedCalls);
        Assert.True(policy.ClearToolInputs);
        Assert.Equal(["Read", "Glob"], policy.ExcludeTools);
        Assert.Equal("qwen3-*", set.Policies[1].Match.Model);
        Assert.Null(set.Policies[1].Match.ModelClass);
        Assert.False(set.Policies[1].ClearToolInputs);
    }

    [Fact]
    public void A_document_travels_as_one_json_line_and_parses_back_to_the_same_set()
    {
        var set = ContextPolicyFiles.Parse("sample.toml", Sample).Set!;

        var json = ContextPolicyFiles.ToJson(set.Document);

        Assert.DoesNotContain('\n', json);
        var back = ContextPolicyFiles.FromJson(json);
        Assert.Empty(back.Errors);
        Assert.NotNull(back.Set);
        Assert.Equal(set.Models[0], back.Set!.Models[0]);
        Assert.Equal(set.Models[1], back.Set.Models[1]);
        Assert.Equal(set.Policies[0].Name, back.Set.Policies[0].Name);
        Assert.Equal(set.Policies[0].Match, back.Set.Policies[0].Match);
        Assert.Equal(set.Policies[0].KeepToolUses, back.Set.Policies[0].KeepToolUses);
        Assert.Equal(set.Policies[0].ExcludeTools, back.Set.Policies[0].ExcludeTools);
        Assert.True(back.Set.Policies[0].ClearToolInputs);
    }

    [Fact]
    public void A_missing_or_empty_directory_is_no_policy_not_an_error()
    {
        using var dir = new TempDir();
        var missing = ContextPolicyFiles.Load(Path.Combine(dir.Path, "absent"));
        Assert.Empty(missing.Errors);
        Assert.Null(missing.Set);
        var empty = ContextPolicyFiles.Load(dir.Path);
        Assert.Empty(empty.Errors);
        Assert.Null(empty.Set);
    }

    [Fact]
    public void Files_are_read_in_name_order_and_an_edit_applies_on_the_next_load()
    {
        using var dir = new TempDir();
        var a = Path.Combine(dir.Path, "10-models.toml");
        File.WriteAllText(a, """
            [[model]]
            model = "m"
            model_class = "frontier"
            window_tokens = 200000
            max_output_tokens = 8000
            """);
        File.WriteAllText(Path.Combine(dir.Path, "20-policies.toml"), """
            [[policy]]
            name = "p"
            model = "m"
            keep_tool_uses = {0}
            expected_calls = 5
            """.Replace("{0}", "2"));

        var first = ContextPolicyFiles.Load(dir.Path);
        Assert.Empty(first.Errors);
        Assert.Equal(2, first.Set!.Policies[0].KeepToolUses);

        File.WriteAllText(Path.Combine(dir.Path, "20-policies.toml"), """
            [[policy]]
            name = "p"
            model = "m"
            keep_tool_uses = 4
            expected_calls = 5
            """);
        var second = ContextPolicyFiles.Load(dir.Path);
        Assert.Empty(second.Errors);
        Assert.Equal(4, second.Set!.Policies[0].KeepToolUses);
    }

    [Fact]
    public void The_policy_directory_sits_beside_the_profile()
    {
        var dir = ContextPolicyFiles.DirectoryFor("/config/profile.json");
        Assert.Equal(Path.Combine("/config", ContextPolicyFiles.DirectoryName), dir);
    }

    [Theory]
    [InlineData("[[model]]\nmodel = \"m\"\nmodel_class = \"c\"\nwindow_tokens = 200000\nmax_output_tokens = 8000\ntrigger = 190000\n", "unknown key 'trigger'")]
    [InlineData("[[model]]\nmodel = \"m\"\nmodel_class = \"c\"\nwindow_tokens = 200000\nmax_output_tokens = 8000\ncontext_editing = \"magic\"\n", "context_editing must be one of")]
    [InlineData("[[model]]\nmodel = \"m\"\nmodel_class = \"c\"\nwindow_tokens = 0\nmax_output_tokens = 8000\n", "window_tokens must be above 0")]
    [InlineData("[[model]]\nmodel = \"m\"\nmodel_class = \"c\"\nwindow_tokens = 100\nmax_output_tokens = 100\n", "max_output_tokens must be 0 up to window_tokens")]
    [InlineData("[[model]]\nmodel = \"m\"\nmodel_class = \"c\"\nwindow_tokens = 200000\nmax_output_tokens = 8000\n\n[[model]]\nmodel = \"m\"\nmodel_class = \"c\"\nwindow_tokens = 100000\nmax_output_tokens = 4000\n", "declared more than once")]
    [InlineData("[[policy]]\nname = \"p\"\nkeep_tool_uses = 2\nexpected_calls = 10\n", "needs at least one match")]
    [InlineData("[[policy]]\nname = \"p\"\nmodel = \"m\"\nkeep_tool_uses = 2\n", "expected_calls is required")]
    [InlineData("[[policy]]\nname = \"p\"\nmodel = \"m\"\nkeep_tool_uses = 2\nexpected_calls = 10\nclear_at_least = 50000\n", "unknown key 'clear_at_least'")]
    [InlineData("[[policy]]\nname = \"p\"\nmodel = \"m\"\nkeep_tool_uses = 2\nexpected_calls = 10\n\n[[policy]]\nname = \"p\"\nmodel = \"m\"\nkeep_tool_uses = 1\nexpected_calls = 3\n", "declared more than once")]
    [InlineData("[other]\nkey = \"value\"\n", "unknown table")]
    [InlineData("# only a comment\n", "no [[model]] or [[policy]] row")]
    [InlineData("[[model]]\nmodel = \"m\"\nmodel_class = \"c\"\nwindow_tokens = 200000\nmax_output_tokens = 8000\n\n[model.native]\nbeta_header_name = \"x\"\n", "beta_header_value is required")]
    public void Invalid_policy_data_is_refused_with_the_reason(string text, string expected)
    {
        var loaded = ContextPolicyFiles.Parse("bad.toml", text);

        Assert.Null(loaded.Set);
        Assert.Contains(loaded.Errors, e => e.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void An_invalid_file_refuses_the_whole_batch_of_files()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "a.toml"), """
            [[model]]
            model = "m"
            model_class = "frontier"
            window_tokens = 200000
            max_output_tokens = 8000
            """);
        File.WriteAllText(Path.Combine(dir.Path, "b.toml"), "[[policy]]\nname = \"broken\"\nkeep_tool_uses = 1\n");

        var loaded = ContextPolicyFiles.Load(dir.Path);

        Assert.Null(loaded.Set);
        Assert.Contains(loaded.Errors, e => e.Contains("b.toml", StringComparison.Ordinal));
    }

    [Fact]
    public void Invalid_json_from_the_environment_is_refused_with_a_reason()
    {
        var loaded = ContextPolicyFiles.FromJson("{not json");
        Assert.Null(loaded.Set);
        Assert.NotEmpty(loaded.Errors);
        var empty = ContextPolicyFiles.FromJson("null");
        Assert.Null(empty.Set);
        Assert.NotEmpty(empty.Errors);
    }

    [Fact]
    public void The_environment_policy_is_read_when_set_and_validated()
    {
        var set = ContextPolicyFiles.Parse("sample.toml", Sample).Set!;
        var json = ContextPolicyFiles.ToJson(set.Document);

        var ok = EgressCli.ContextPolicyFromEnvironment(name => name == EgressCli.ContextPolicyVariable ? json : null, TextWriter.Null, out var valid);
        Assert.True(valid);
        Assert.NotNull(ok);
        Assert.Equal(2, ok!.Policies.Count);

        var unset = EgressCli.ContextPolicyFromEnvironment(_ => null, TextWriter.Null, out var unsetValid);
        Assert.True(unsetValid);
        Assert.Null(unset);

        var error = new StringWriter();
        var bad = EgressCli.ContextPolicyFromEnvironment(name => name == EgressCli.ContextPolicyVariable ? "{bad" : null, error, out var badValid);
        Assert.False(badValid);
        Assert.Null(bad);
        Assert.Contains(EgressCli.ContextPolicyVariable, error.ToString());
    }
}
