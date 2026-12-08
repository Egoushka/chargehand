using System.Collections.Concurrent;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Modules.Tasks.Api;

public sealed partial class TaskRunner
{
    /// <summary>The session runs Codex (ADR 0109), not Claude Code.</summary>
    private bool IsCodex => string.Equals(settings.Agent, DrivenAgents.Codex, StringComparison.Ordinal);

    /// <summary>The Codex login directory a session mounts; null for a Claude Code session, which never gets one.</summary>
    private string? SessionCodexHome => IsCodex ? settings.CodexHome : null;

    /// <summary>The slot each running Codex session's container holds on its login directory, by run id (CodexHomeSlots).</summary>
    private readonly ConcurrentDictionary<string, IDisposable> _homeLeases = new(StringComparer.Ordinal);

    /// <summary>Takes the session's slot on its Codex login directory, then runs <paramref name="start"/>, which stamps the session's clock and starts its container: the wait for another session
    /// never counts against this one's minutes or its run token. The slot stays held to the container's end (<see cref="ReleaseHome"/>) and is handed on at once if the start fails. A run id
    /// that already holds its slot (a repeated start step) keeps it.</summary>
    private async Task<T> HoldingHomeAsync<T>(string runId, Func<Task<T>> start, CancellationToken ct)
    {
        if (SessionCodexHome is not { } home)
            return await start();
        if (!_homeLeases.ContainsKey(runId))
            _homeLeases[runId] = await CodexHomeSlots.AcquireAsync(home, ct);
        try
        {
            return await start();
        }
        catch
        {
            // A container that did start (the step after its start failed) is removed before the login is handed on, so no second session runs beside it.
            await EndHomeAsync(runId, null);
            ReleaseHome(runId);
            throw;
        }
    }

    /// <summary>A session container this process finds still running after a restart holds its login directory too: the slot table is empty after a restart, so it is taken here before the next session on the directory can start.</summary>
    private async Task HoldAttachedHomeAsync(string runId, CancellationToken ct)
    {
        if (SessionCodexHome is { } home && !_homeLeases.ContainsKey(runId))
            _homeLeases[runId] = await CodexHomeSlots.AcquireAsync(home, ct);
    }

    /// <summary>Hands on the login directory a session's container held; a session that held none, or one already handed on, changes nothing.</summary>
    private void ReleaseHome(string runId)
    {
        if (_homeLeases.TryRemove(runId, out var lease))
            lease.Dispose();
    }

    /// <summary>A session cut short removes its container before another may take the directory, so the task's own next session never waits for the slot a failed one still holds.</summary>
    private async Task EndHomeAsync(string runId, string? container)
    {
        if (!IsCodex)
            return;
        try
        {
            await RemoveSessionAsync(runId, container, CancellationToken.None);
        }
        catch (Exception)
        {
            // The cleanup at the task's end removes it again; the error that cut the session short is the one to report.
        }
    }

    /// <summary>The subagents' model: a Claude Code variable, so a Codex session has none.</summary>
    private void AddSubagentModel(Dictionary<string, string> env, string runId)
    {
        if (!IsCodex && SubagentModel(runId) is { } subagentModel)
            env["CLAUDE_CODE_SUBAGENT_MODEL"] = subagentModel;
    }

    /// <summary>A Codex session's environment: the proxy, the run id, the agent's name and pinned version, and the model credential under the name the caller chose. None of the Claude
    /// variables (the base URL, the gateway token, the subagent model) is set, and the gateway is not used: a Codex session reaches its endpoint through the egress proxy.</summary>
    private Dictionary<string, string> CodexEnvironment(string runId)
    {
        Dictionary<string, string> env = new(settings.ModelEnvironment, StringComparer.Ordinal)
        {
            ["HTTPS_PROXY"] = settings.Network.ProxyUrl(runId),
            ["HTTP_PROXY"] = settings.Network.ProxyUrl(runId),
            ["CHARGEHAND_RUN_ID"] = runId,
            [SessionAgents.Variable] = DrivenAgents.Codex,
        };
        if (settings.AgentVersion is { Length: > 0 } version)
            env[AgentVersion.CodexVariable] = version;
        if (settings.CallbackForwards)
            env["NO_PROXY"] = env["no_proxy"] = $"{settings.Network.ProxyHost},{ContainerTemplate.CallbackAlias}";
        return env;
    }
}
