using System.Text.Json;
using Chargehand.Kernel;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>The command-line coding agent a driven session runs (ADR 0109): how it is started, how its stream is read and how its usage limit reads. Claude Code is the first, Codex the second;
/// everything after the agent stops (bundle, checks, report) does not ask which one ran.</summary>
public interface ISessionAgent
{
    /// <summary>The wire name a task and a profile use: <c>claude_code</c> or <c>codex</c>.</summary>
    string Name { get; }

    /// <summary>The program's file name, looked up on the session image's PATH.</summary>
    string Binary { get; }

    /// <summary>Environment variables whose values are replaced by <c>[redacted]</c> in everything the driver stores.</summary>
    IReadOnlyList<string> SecretVariables { get; }

    /// <summary>Secret values the agent keeps in files rather than in environment variables (a subscription login's tokens), read at session start so they are redacted and scanned for like the variables' values.</summary>
    /// <param name="environment">Reads an environment variable of the session's container; null when unset.</param>
    IReadOnlyList<string> FileSecrets(Func<string, string?> environment) => [];

    /// <summary>Whether the agent can run the goal reminder's hook (<see cref="GoalReminder"/>); a session on an agent that cannot is never reminded, only re-prompted by the check gate.</summary>
    bool SupportsGoalReminder { get; }

    /// <summary>The hosts a session on this agent has to reach to talk to its model and to sign in, for the egress allow-list.</summary>
    /// <param name="subscription">The session signs in with a subscription login (a home directory) rather than an API key.</param>
    IReadOnlyList<string> EgressHosts(bool subscription);

    /// <summary>The arguments of the session's first process.</summary>
    IReadOnlyList<string> FirstTurn(AgentTurn turn);

    /// <summary>The arguments of a process that continues session <paramref name="sessionId"/> with <paramref name="prompt"/> as its next turn (the check gate's feedback, a quota wait's resume).</summary>
    IReadOnlyList<string> ResumedTurn(AgentTurn turn, string sessionId, string prompt);

    /// <summary>Folds one parsed stream line into the session's tally; a line the agent does not know is ignored.</summary>
    void Fold(JsonElement line, ISessionTally tally);

    /// <summary>Whether a failed result is the account's usage or rate limit, so the session may wait for it to lift and resume.</summary>
    /// <param name="text">The failure text the result carried.</param>
    /// <param name="apiStatus">The HTTP status the result carried, if it named one.</param>
    bool IsUsageLimit(string? text, int? apiStatus);

    /// <summary>When the usage limit the failure text names lifts, so the session waits for that and not for a default; null: the text does not say. Claude Code's wording (and a gateway's <c>retry-after</c>) by default.</summary>
    DateTimeOffset? ResetsAt(string? text, DateTimeOffset now) => GatewayRefusal.ResetsAt(text, now);
}

/// <summary>What an agent's argument list is built from.</summary>
/// <param name="Task">The task file's content: goal, model, budget.</param>
/// <param name="PluginDirectory">The directory chargehand's plugin (the <c>change</c> skill) is installed in.</param>
/// <param name="McpConfigFile">A Claude Code MCP config file for the chargehand server, written by the driver (<c>{"mcpServers":{}}</c> when there is none).</param>
/// <param name="PromptFile">The file the system prompt text is written to.</param>
/// <param name="SettingsFile">Claude Code settings with the goal reminder's hook; null: none.</param>
/// <param name="SystemPrompt">The system prompt text, for an agent that has no way to append to its own system prompt.</param>
/// <param name="McpUrl">The chargehand server's MCP address; null when the session may not call it. The bearer token is the <c>CHARGEHAND_RUN_TOKEN</c> variable, never an argument.</param>
public sealed record AgentTurn(SessionTask Task, string PluginDirectory, string McpConfigFile, string PromptFile, string? SettingsFile, string SystemPrompt, string? McpUrl);

/// <summary>A result the agent's stream ended a turn with.</summary>
/// <param name="IsError">The turn failed; <paramref name="Text"/> says why.</param>
/// <param name="ApiStatus">The HTTP status of the failure, if the agent reports one.</param>
/// <param name="CostUsd">The dollars the agent itself reports for the turn; null when it reports none (Codex never does).</param>
/// <param name="Totals">The turn's own token totals, which replace the per-message counts the tally kept since the last result; null: keep the per-message counts.</param>
/// <param name="ModelUsage">Tokens per model, if the result carries them.</param>
/// <param name="Text">The final text of the turn, or the failure's message.</param>
public sealed record AgentResult(bool IsError, int? ApiStatus, decimal? CostUsd, TokenCounts? Totals, IReadOnlyDictionary<string, TokenCounts>? ModelUsage, string? Text);

/// <summary>What an agent's <see cref="ISessionAgent.Fold"/> writes into: the session's running tally.</summary>
public interface ISessionTally
{
    /// <summary>The text of the latest message added since the current process started; null before one.</summary>
    string? LastText { get; }

    void SetSessionId(string id);

    void SetModel(string model);

    /// <summary>One assistant message's tokens, keyed by its id so a message streamed in parts counts once; they count live until a result replaces them.</summary>
    void AddMessageUsage(string id, string? model, TokenCounts tokens);

    /// <summary>Text the session said: the report and the questions are read from it.</summary>
    void AddText(string text);

    /// <summary>The turn ended.</summary>
    void SetResult(AgentResult result);
}
