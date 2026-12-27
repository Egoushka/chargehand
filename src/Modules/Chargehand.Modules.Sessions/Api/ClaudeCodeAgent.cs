using System.Globalization;
using System.Text.Json;
using Chargehand.Kernel;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>Claude Code as a driven session's agent: headless <c>claude -p</c> with the plugin's <c>change</c> skill, read from its <c>stream-json</c> output.</summary>
public sealed class ClaudeCodeAgent : ISessionAgent
{
    public static ClaudeCodeAgent Instance { get; } = new();

    /// <summary>No shell tool is withheld: the container is the boundary (ADR 0039), and the model needs one to run the repository's tests. <c>result</c> reads a
    /// research or review run that outlasted its orchestrate call; without it the session can only ask for the permission and stop.</summary>
    private const string AllowedTools = "Bash,Read,Edit,Write,Glob,Grep,mcp__chargehand__orchestrate,mcp__chargehand__result,mcp__chargehand__wait";

    private const string BareTools = "Bash,Read,Edit,Write,Glob,Grep";

    private static readonly string[] Secrets = ["ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "CHARGEHAND_RUN_TOKEN"];

    private ClaudeCodeAgent()
    {
    }

    public string Name => "claude_code";

    public string Binary => "claude";

    public IReadOnlyList<string> SecretVariables => Secrets;

    public bool SupportsGoalReminder => true;

    /// <summary>None: Claude Code's model host is the egress allow-list's own default (the gateway module), not something a session adds.</summary>
    public IReadOnlyList<string> EgressHosts(bool subscription) => [];

    public IReadOnlyList<string> FirstTurn(AgentTurn turn) => Args(turn, null);

    public IReadOnlyList<string> ResumedTurn(AgentTurn turn, string sessionId, string prompt) => Args(turn, (sessionId, prompt));

    public bool IsUsageLimit(string? text, int? apiStatus) => apiStatus == 429 || UsageLimit.Matches(text);

    /// <param name="resume">The session to resume and its next turn (the check gate's feedback); null: a new session on the goal.</param>
    private static List<string> Args(AgentTurn turn, (string SessionId, string Prompt)? resume)
    {
        var task = turn.Task;
        if (task.Bare)
            return BareArgs(task, turn.McpConfigFile);
        List<string> args =
        [
            "-p", resume is { } next ? next.Prompt : $"/chargehand:change {task.Goal}",
            "--plugin-dir", turn.PluginDirectory,
            "--permission-mode", "dontAsk",
            "--allowedTools", AllowedTools,
            "--strict-mcp-config", "--mcp-config", turn.McpConfigFile,
            "--append-system-prompt-file", turn.PromptFile,
            "--output-format", "stream-json", "--verbose",
        ];
        AddModelAndBudget(args, task);
        if (turn.SettingsFile is not null)
            args.AddRange(["--settings", turn.SettingsFile]);
        if (resume is { } r)
            args.AddRange(["--resume", r.SessionId]);
        return args;
    }

    /// <summary>The bare arm's session (ADR 0080): the goal as the prompt, the same tools minus chargehand's own, the same model and cap, and nothing else: no plugin, no skill, no appended system prompt, no hook.</summary>
    private static List<string> BareArgs(SessionTask task, string mcpConfigFile)
    {
        List<string> args =
        [
            "-p", task.Goal,
            "--permission-mode", "dontAsk",
            "--allowedTools", BareTools,
            "--strict-mcp-config", "--mcp-config", mcpConfigFile,
            "--output-format", "stream-json", "--verbose",
        ];
        AddModelAndBudget(args, task);
        return args;
    }

    private static void AddModelAndBudget(List<string> args, SessionTask task)
    {
        if (task.Model is { Length: > 0 })
            args.AddRange(["--model", task.Model]);
        if (task.MaxUsd is { } usd)
            args.AddRange(["--max-budget-usd", usd.ToString(CultureInfo.InvariantCulture)]);
    }

    public void Fold(JsonElement line, ISessionTally tally)
    {
        if (line.ValueKind != JsonValueKind.Object || !line.TryGetProperty("type", out var type))
            return;
        if (line.TryGetProperty("session_id", out var sid) && sid.ValueKind == JsonValueKind.String && sid.GetString() is { } id)
            tally.SetSessionId(id);
        switch (type.GetString())
        {
            case "system" when line.TryGetProperty("subtype", out var sub) && sub.GetString() == "init" && line.TryGetProperty("model", out var model) && model.ValueKind == JsonValueKind.String:
                tally.SetModel(model.GetString()!);
                break;
            case "assistant" when line.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.Object:
                OnAssistant(m, tally);
                break;
            case "result":
                tally.SetResult(Result(line));
                break;
        }
    }

    private static void OnAssistant(JsonElement m, ISessionTally tally)
    {
        if (m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && m.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            var counts = new TokenCounts(AgentJson.Long(u, "input_tokens"), AgentJson.Long(u, "output_tokens"), 0, AgentJson.Long(u, "cache_read_input_tokens"), AgentJson.Long(u, "cache_creation_input_tokens"));
            // A message with no usage (Claude Code's synthetic error messages) has no price and nothing to count.
            if (counts.Input + counts.Output + counts.CacheRead + counts.CacheWrite > 0)
                tally.AddMessageUsage(id.GetString()!, m.TryGetProperty("model", out var mm) && mm.ValueKind == JsonValueKind.String ? mm.GetString() : null, counts);
        }
        AddTexts(m, tally);
    }

    private static void AddTexts(JsonElement m, ISessionTally tally)
    {
        if (m.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                if (block.ValueKind == JsonValueKind.Object && block.TryGetProperty("type", out var t) && t.GetString() == "text" && block.TryGetProperty("text", out var text) && text.GetString() is { } s)
                    tally.AddText(s);
    }

    private static AgentResult Result(JsonElement e)
    {
        decimal? cost = e.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : null;
        TokenCounts? totals = e.TryGetProperty("usage", out var ru) && ru.ValueKind == JsonValueKind.Object
            ? new TokenCounts(AgentJson.Long(ru, "input_tokens"), AgentJson.Long(ru, "output_tokens"), 0, AgentJson.Long(ru, "cache_read_input_tokens"), AgentJson.Long(ru, "cache_creation_input_tokens"))
            : null;
        Dictionary<string, TokenCounts>? perModel = null;
        if (e.TryGetProperty("modelUsage", out var mu) && mu.ValueKind == JsonValueKind.Object)
        {
            perModel = [];
            foreach (var p in mu.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Object))
                perModel[p.Name] = new TokenCounts(AgentJson.Long(p.Value, "inputTokens"), AgentJson.Long(p.Value, "outputTokens"), 0, AgentJson.Long(p.Value, "cacheReadInputTokens"), AgentJson.Long(p.Value, "cacheCreationInputTokens"));
        }
        var text = e.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String ? result.GetString() : null;
        return new AgentResult(e.TryGetProperty("is_error", out var err) && err.ValueKind == JsonValueKind.True, AgentJson.Int(e, "api_error_status"), cost, totals, perModel, text);
    }
}
