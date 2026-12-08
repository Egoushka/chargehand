using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Modules.Sessions.Tests;

/// <summary>ADR 0109: a Codex session starts only on the binary version the profile pinned.</summary>
public class AgentVersionTests
{
    private static AgentVersion Probe(string output, List<int>? calls = null) =>
        new(_ =>
        {
            calls?.Add(1);
            return Task.FromResult(output);
        });

    private static Func<string, string?> Read(Dictionary<string, string?> env) => name => env.TryGetValue(name, out var value) ? value : null;

    [Theory]
    [InlineData("codex-cli 0.46.0\n", "0.46.0")]
    [InlineData("codex-cli 0.47.0-alpha.1", "0.47.0-alpha.1")]
    [InlineData("0.46.0", "0.46.0")]
    [InlineData("codex-cli", null)]
    [InlineData("", null)]
    [InlineData("command not found", null)]
    public void Parse_reads_the_version_number_out_of_the_output(string text, string? expected) =>
        Assert.Equal(expected, AgentVersion.Parse(text));

    [Fact]
    public async Task The_pinned_version_passes()
    {
        var refusal = await Probe("codex-cli 0.46.0\n").RefusalAsync(CodexAgent.Instance, "0.46.0", default);

        Assert.Null(refusal);
    }

    [Fact]
    public async Task A_pin_written_with_the_program_name_still_matches()
    {
        Assert.Null(await Probe("codex-cli 0.46.0").RefusalAsync(CodexAgent.Instance, " codex-cli 0.46.0 ", default));
    }

    [Fact]
    public async Task Another_version_is_refused_naming_both()
    {
        var refusal = await Probe("codex-cli 0.45.2").RefusalAsync(CodexAgent.Instance, "0.46.0", default);

        Assert.NotNull(refusal);
        Assert.Contains("0.45.2", refusal);
        Assert.Contains("0.46.0", refusal);
    }

    [Fact]
    public async Task A_prerelease_is_not_the_release_it_precedes()
    {
        Assert.NotNull(await Probe("codex-cli 0.46.0-alpha.1").RefusalAsync(CodexAgent.Instance, "0.46.0", default));
    }

    [Theory]
    [InlineData("")]
    [InlineData("codex: command not found")]
    public async Task Output_with_no_version_is_refused(string output)
    {
        var refusal = await Probe(output).RefusalAsync(CodexAgent.Instance, "0.46.0", default);

        Assert.NotNull(refusal);
        Assert.Contains("0.46.0", refusal);
    }

    [Fact]
    public async Task A_binary_that_cannot_run_is_refused()
    {
        var probe = new AgentVersion(_ => throw new System.ComponentModel.Win32Exception("No such file or directory"));

        var refusal = await probe.RefusalAsync(CodexAgent.Instance, "0.46.0", default);

        Assert.NotNull(refusal);
        Assert.Contains("--version", refusal);
    }

    [Fact]
    public async Task A_pin_that_is_not_a_version_is_refused_before_the_binary_runs()
    {
        var calls = new List<int>();

        var refusal = await Probe("codex-cli 0.46.0", calls).RefusalAsync(CodexAgent.Instance, "latest", default);

        Assert.NotNull(refusal);
        Assert.Empty(calls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Nothing_pinned_means_no_check_and_no_probe(string? pinned)
    {
        var calls = new List<int>();

        Assert.Null(await Probe("codex-cli 9.9.9", calls).RefusalAsync(CodexAgent.Instance, pinned, default));
        Assert.Empty(calls);
    }

    [Fact]
    public async Task Claude_code_is_never_checked()
    {
        var calls = new List<int>();

        var refusal = await Probe("2.1.303 (Claude Code)", calls).RefusalAsync(ClaudeCodeAgent.Instance, "0.46.0", default);

        Assert.Null(refusal);
        Assert.Empty(calls);
    }

    [Fact]
    public async Task The_session_command_picks_the_agent_and_refuses_a_codex_binary_that_is_not_the_pinned_one()
    {
        var env = new Dictionary<string, string?> { [SessionAgents.Variable] = "codex", [AgentVersion.CodexVariable] = "0.46.0" };

        var (agent, refusal) = await SessionCli.PickAgentAsync(Read(env), Probe("codex-cli 0.45.0"), default);

        Assert.Null(agent);
        Assert.Contains("0.45.0", refusal);
        Assert.Contains("0.46.0", refusal);
    }

    [Fact]
    public async Task The_session_command_starts_codex_on_the_pinned_version_and_claude_without_a_check()
    {
        var codex = new Dictionary<string, string?> { [SessionAgents.Variable] = "codex", [AgentVersion.CodexVariable] = "0.46.0" };
        var claude = new Dictionary<string, string?> { [AgentVersion.CodexVariable] = "0.46.0" };

        Assert.Same(CodexAgent.Instance, (await SessionCli.PickAgentAsync(Read(codex), Probe("codex-cli 0.46.0"), default)).Agent);
        Assert.Same(ClaudeCodeAgent.Instance, (await SessionCli.PickAgentAsync(Read(claude), Probe("nonsense"), default)).Agent);
    }

    [Fact]
    public async Task An_unknown_agent_is_refused_with_the_known_names()
    {
        var env = new Dictionary<string, string?> { [SessionAgents.Variable] = "gemini" };

        var (agent, refusal) = await SessionCli.PickAgentAsync(Read(env), null, default);

        Assert.Null(agent);
        Assert.Contains("codex", refusal);
    }
}
