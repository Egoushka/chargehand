using Chargehand.Bench;

namespace Chargehand.Tests;

/// <summary><c>bench-arms/v1</c> (ADR 0087, decision 6): the axes an arm may name, what it refuses, and which arms the runner can build.</summary>
public class ArmsSchemaTests
{
    private static BenchArmsFile? Load(string arms, out List<string> problems, params string[] servers) =>
        BenchArmsFile.Load($$"""{ "schema": "bench-arms/v1", "arms": [ {{arms}} ] }""", servers.ToHashSet(StringComparer.Ordinal), out problems);

    [Fact]
    public void Runtime_model_preset_mcp_set_and_container_runtime_are_accepted()
    {
        var file = Load("""
            { "id": "bare", "runtime": "claude_code" },
            { "id": "gvisor", "runtime": "claude_code", "model": "m", "preset": "code", "mcp": ["code-intel"], "container_runtime": "runsc" },
            { "id": "oc", "runtime": "opencode" }, { "id": "zed", "runtime": "acp:zed" }
            """, out var problems, "code-intel");
        Assert.Empty(problems);
        Assert.Equal(4, file!.Arms.Count);
        Assert.Equal("runsc", file.Arms[1].ContainerRuntime);
    }

    [Fact]
    public void An_unknown_member_is_refused()
    {
        Assert.Null(Load("""{ "id": "a", "runtime": "claude_code", "temperature": 0 }""", out var problems));
        Assert.Contains("not a bench-arms/v1 file", Assert.Single(problems));
    }

    [Theory]
    [InlineData("""{ "id": "a", "runtime": "gemini" }""", "runtime 'gemini'")]
    [InlineData("""{ "id": "a", "runtime": "claude_code", "container_runtime": "kata" }""", "container_runtime 'kata'")]
    [InlineData("""{ "id": "a", "runtime": "claude_code", "mcp": ["nope"] }""", "mcp 'nope'")]
    [InlineData("""{ "id": "a", "runtime": "claude_code" }, { "id": "a", "runtime": "opencode" }""", "appears twice")]
    [InlineData("""{ "id": "bare", "runtime": "opencode" }""", "control arm")]
    [InlineData("""{ "id": "a b", "runtime": "claude_code" }""", "must be letters")]
    public void A_bad_arm_names_its_problem(string arm, string expected)
    {
        Assert.Null(Load(arm, out var problems));
        Assert.Contains(problems, p => p.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void An_arm_that_cannot_be_built_says_why_and_a_plain_one_is_built()
    {
        Assert.NotNull(new BenchArmSpec("oc", "opencode").NotBuilt);
        Assert.NotNull(new BenchArmSpec("z", "acp:zed").NotBuilt);
        Assert.NotNull(new BenchArmSpec("m", "claude_code", Model: "x").NotBuilt);
        Assert.NotNull(new BenchArmSpec("g", "claude_code", ContainerRuntime: "runsc").NotBuilt);
        Assert.Null(new BenchArmSpec("bare", "claude_code").NotBuilt);
        Assert.Null(new BenchArmSpec("chargehand", "claude_code", ContainerRuntime: "runc").NotBuilt);
    }

    [Fact]
    public void The_shorthand_is_a_file_of_one_arm_and_round_trips()
    {
        var file = BenchArmsFile.Shorthand("bare");
        var back = BenchArmsFile.Load(file.ToJson(), null, out var problems);
        Assert.Empty(problems);
        Assert.True(back!.Arms[0].IsBare);
    }
}
