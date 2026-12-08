using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Modules.Tasks.Tests;

public class TaskRunnerCodexTests
{
    private static readonly string[] ClaudeOnly = ["ANTHROPIC_BASE_URL", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_SUBAGENT_MODEL", "CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"];

    [Fact]
    public async Task A_session_with_no_agent_or_claude_code_is_the_session_it_always_was()
    {
        using var plain = new TaskRunnerRig();
        using var named = new TaskRunnerRig(agent: "claude_code");
        await plain.RunAsync("Add a retry");
        await named.RunAsync("Add a retry");

        var (a, b) = (plain.Engine.Started.Single(), named.Engine.Started.Single());
        Assert.Null(a.CodexHome);
        Assert.Null(b.CodexHome);
        Assert.False(a.Env.ContainsKey(SessionAgents.Variable));
        Assert.False(b.Env.ContainsKey(SessionAgents.Variable));
        Assert.False(b.Env.ContainsKey(AgentVersion.CodexVariable));
        Assert.Equal("value-of-claude-code-oauth-token", b.Env["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.Equal(a.Env.Keys.Order(), b.Env.Keys.Order());
    }

    [Fact]
    public async Task A_codex_session_names_its_agent_version_and_home_and_carries_no_claude_variable()
    {
        using var rig = new TaskRunnerRig(agent: "codex", codexHome: "/srv/codex/a", agentVersion: "0.77.0",
            modelEnvironment: new Dictionary<string, string> { ["CODEX_API_KEY"] = "value-of-codex-api-key" });
        await rig.RunAsync("Add a retry");

        var spec = rig.Engine.Started.Single();
        Assert.Equal("/srv/codex/a", spec.CodexHome);
        Assert.Equal("codex", spec.Env[SessionAgents.Variable]);
        Assert.Equal("0.77.0", spec.Env[AgentVersion.CodexVariable]);
        Assert.Equal("value-of-codex-api-key", spec.Env["CODEX_API_KEY"]);
        Assert.Equal(spec.RunId, spec.Env["CHARGEHAND_RUN_ID"]);
        Assert.StartsWith("http://", spec.Env["HTTPS_PROXY"]);
        foreach (var name in ClaudeOnly)
            Assert.False(spec.Env.ContainsKey(name), name);
        // The engine and the remote runner write the env file through this: a name outside AllowedEnv would stop every Codex session from starting.
        Assert.Contains($"{AgentVersion.CodexVariable}=0.77.0", ContainerTemplate.EnvFileLines(spec.Env));
    }

    [Fact]
    public async Task A_codex_session_without_a_pinned_version_or_home_sets_neither()
    {
        using var rig = new TaskRunnerRig(agent: "codex", modelEnvironment: new Dictionary<string, string> { ["CODEX_API_KEY"] = "value-of-codex-api-key" });
        await rig.RunAsync("Add a retry");

        var spec = rig.Engine.Started.Single();
        Assert.Null(spec.CodexHome);
        Assert.False(spec.Env.ContainsKey(AgentVersion.CodexVariable));
    }
}
