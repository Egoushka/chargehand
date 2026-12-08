using Chargehand.Contracts;
using Chargehand.Kernel;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>The agents <c>driven.agent</c> can name (ADR 0109); the same names <see cref="SessionAgents"/> and <c>CHARGEHAND_AGENT</c> use.</summary>
public static class DrivenAgents
{
    public const string ClaudeCode = "claude_code";
    public const string Codex = "codex";

    /// <summary>Every name <c>driven.agent</c> accepts.</summary>
    public static readonly IReadOnlyList<string> All = [ClaudeCode, Codex];

    /// <summary>Throws an invalid_request error naming the key when <paramref name="agent"/> is set to a name outside <see cref="All"/>.</summary>
    public static void Validate(string? agent)
    {
        if (agent is not null && !All.Contains(agent, StringComparer.Ordinal))
            throw new ChargehandException(ErrorCode.InvalidRequest, $"driven.agent '{agent}' must be one of {string.Join(", ", All)}",
                "Fix driven.agent in the profile, or leave it out for Claude Code.");
    }
}

/// <summary>ADR 0109: the Codex CLI as the driven sessions' agent (<c>driven.agent: codex</c>). Exactly one credential: <paramref name="Home"/> (the owner's ChatGPT
/// subscription: the directory a <c>codex login</c> left its <c>auth.json</c> in) or <paramref name="ApiKeySecret"/> (per-token billing).</summary>
/// <param name="Version">The Codex CLI version the session image carries.</param>
/// <param name="Home">A directory on the runner's host holding <c>auth.json</c>; mounted into the session. Its path shape is checked when the profile loads; its existence and <c>auth.json</c> only by doctor.</param>
/// <param name="ApiKeySecret">Secret item holding the API key; the session receives it as <c>CODEX_API_KEY</c>.</param>
/// <param name="Model">The model Codex runs; null: the CLI's own default.</param>
public sealed record CodexSettings(string? Version = null, string? Home = null, string? ApiKeySecret = null, string? Model = null)
{
    /// <summary>True when the credential is the owner's subscription login (<see cref="Home"/>) rather than an API key.</summary>
    public bool IsSubscription => Home is not null;

    /// <summary>Throws an invalid_request error naming the key when <paramref name="codex"/> and <paramref name="agent"/> (<c>driven.agent</c>) cannot work together.</summary>
    public static void Check(CodexSettings? codex, string? agent)
    {
        DrivenAgents.Validate(agent);
        if (codex is null)
        {
            if (agent == DrivenAgents.Codex)
                throw Invalid("driven.agent is codex but the profile has no codex block", "Add codex (version, and home or api_key_secret) to the profile, or set driven.agent to claude_code.");
            return;
        }
        if (string.IsNullOrWhiteSpace(codex.Version))
            throw Invalid("codex.version is required", "Set codex.version to the Codex CLI version the session image carries.");
        if (codex.Home is not null && codex.ApiKeySecret is not null)
            throw Invalid("codex sets both home and api_key_secret: use one credential", "Keep home (the subscription login) or api_key_secret (per-token billing), not both.");
        if (string.IsNullOrWhiteSpace(codex.Home ?? codex.ApiKeySecret))
            throw Invalid("codex needs a credential: home or api_key_secret", "Set codex.home to the directory of a `codex login`, or codex.api_key_secret to a secret item name.");
    }

    private static ChargehandException Invalid(string message, string action) => new(ErrorCode.InvalidRequest, message, action);
}
