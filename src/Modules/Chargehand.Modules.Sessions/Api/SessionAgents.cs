using Chargehand.Contracts;
using Chargehand.Kernel;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>The agents a driven session can run, by the name a profile and the <c>CHARGEHAND_AGENT</c> variable use (ADR 0109).</summary>
public static class SessionAgents
{
    /// <summary>The variable the session container's agent is named in; absent or empty: Claude Code.</summary>
    public const string Variable = "CHARGEHAND_AGENT";

    private static readonly ISessionAgent[] Known =
    [
        ClaudeCodeAgent.Instance,
        CodexAgent.Instance,
    ];

    public static ISessionAgent ByName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return ClaudeCodeAgent.Instance;
        foreach (var agent in Known)
            if (string.Equals(agent.Name, name.Trim(), StringComparison.Ordinal))
                return agent;
        throw new ChargehandException(ErrorCode.InvalidRequest, $"unknown session agent '{name}'; known: {string.Join(", ", Known.Select(a => a.Name))}");
    }
}
