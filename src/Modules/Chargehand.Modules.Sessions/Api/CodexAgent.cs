using System.Text.Json;
using System.Text.RegularExpressions;
using Chargehand.Kernel;

namespace Chargehand.Modules.Sessions.Api;

/// <summary>OpenAI's Codex CLI as a driven session's agent (ADR 0109): <c>codex exec --json</c> on a ChatGPT subscription login or an API key. Codex has no plugin directory and no way to append to its system prompt,
/// so the <c>change</c> skill's text, the goal and the system prompt travel as the prompt, and chargehand's MCP server is given with <c>-c</c> overrides. Codex reports no dollars and no plan window.</summary>
public sealed partial class CodexAgent : ISessionAgent
{
    /// <summary>The environment variable the MCP server's bearer token is read from; the token itself is never an argument.</summary>
    private const string TokenVariable = "CHARGEHAND_RUN_TOKEN";

    public static CodexAgent Instance { get; } = new();

    public string Name => "codex";

    public string Binary => "codex";

    public IReadOnlyList<string> SecretVariables { get; } = ["CODEX_API_KEY", TokenVariable];

    /// <summary>A <c>home</c> login keeps its ChatGPT access, refresh and id tokens in <c>auth.json</c> under the directory <c>CODEX_HOME</c> names (the template mounts the home there), in no variable. Every string value of the file
    /// that has no whitespace and is at least as long as the shortest credential field (a name with "token" or "key" in it) present is a secret; short markers such as the auth mode and ids shorter than the tokens are not.</summary>
    public IReadOnlyList<string> FileSecrets(Func<string, string?> environment)
    {
        if (environment("CODEX_HOME") is not { Length: > 0 } home)
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(home, "auth.json")));
            List<(string Name, string Value)> strings = [];
            Collect(document.RootElement, string.Empty, strings);
            var credentials = strings.Where(s => s.Name.Contains("token", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("key", StringComparison.OrdinalIgnoreCase)).Select(s => s.Value.Length).ToList();
            if (credentials.Count == 0)
            {
                return [];
            }

            var shortest = credentials.Min();
            return strings.Select(s => s.Value).Where(v => v.Length >= shortest && !v.Any(char.IsWhiteSpace)).Distinct(StringComparer.Ordinal).ToList();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Collect(JsonElement element, string name, List<(string Name, string Value)> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String when element.GetString() is { Length: > 0 } value:
                into.Add((name, value));
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Collect(property.Value, property.Name, into);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, name, into);
                }

                break;
        }
    }

    /// <summary>The goal reminder is a Claude Code hook; Codex has none.</summary>
    public bool SupportsGoalReminder => false;

    /// <summary>What Codex connects to, read from openai/codex at commit 04710249572b1a54fd7a1cf568d53cc34e9c13a3 (2026-12-08):
    /// <c>codex-rs/model-provider-info/src/lib.rs</c> (the model calls go to <c>CHATGPT_CODEX_BASE_URL = https://chatgpt.com/backend-api/codex</c> on a ChatGPT login and to <c>https://api.openai.com/v1</c> otherwise),
    /// <c>codex-rs/login/src/server.rs</c> and <c>auth/manager.rs</c> (<c>DEFAULT_ISSUER = https://auth.openai.com</c>: sign-in, token refresh and revoke). A regional or FedRAMP deployment uses other hosts and is not covered.</summary>
    public IReadOnlyList<string> EgressHosts(bool subscription) => subscription ? ["chatgpt.com", "auth.openai.com"] : ["api.openai.com"];

    public IReadOnlyList<string> FirstTurn(AgentTurn turn)
    {
        var args = Options(turn);
        args.Add(Prompt(turn));
        return args;
    }

    /// <summary>Every option goes before <c>resume</c>: only <c>--json</c>, <c>--skip-git-repo-check</c>, <c>--model</c> and the bypass flag are documented as accepted after it.</summary>
    public IReadOnlyList<string> ResumedTurn(AgentTurn turn, string sessionId, string prompt)
    {
        var args = Options(turn);
        args.Add("resume");
        args.Add(sessionId);
        args.Add(prompt);
        return args;
    }

    public void Fold(JsonElement line, ISessionTally tally)
    {
        switch (Str(line, "type"))
        {
            case "thread.started":
                if (Str(line, "thread_id") is { Length: > 0 } id)
                {
                    tally.SetSessionId(id);
                }

                break;
            case "item.completed":
                FoldItem(line, tally);
                break;
            case "turn.completed":
                var totals = Totals(line) is { } thread ? SinceLastTurn(tally, thread) : null;
                if (totals is not null)
                {
                    // Codex names no model and no message id: the tally prices the turn with the model it was given, and the id only keeps one turn from replacing another.
                    tally.AddMessageUsage("codex-turn-" + Guid.NewGuid().ToString("N"), null, totals);
                }

                tally.SetResult(new AgentResult(false, null, null, totals, null, tally.LastText));
                break;
            case "turn.failed":
                tally.SetResult(Failure(Prop(line, "error", out var error) ? Str(error, "message") : null));
                break;
            case "error":
                tally.SetResult(Failure(Str(line, "message")));
                break;
        }
    }

    /// <summary>Codex's <c>turn.completed</c> usage is the thread's running total (<c>usage.total</c> in codex-rs/exec), so a resumed turn repeats the earlier ones. The part new since this tally's last turn is what it adds;
    /// a total that did not grow in every count is a fresh thread or process and counts whole.</summary>
    private static TokenCounts SinceLastTurn(ISessionTally tally, TokenCounts total)
    {
        // Codex sends all zeros when it has no running total yet; they say nothing, and storing them would make the next turn count its whole total again.
        if (total is { Input: 0, Output: 0, CacheRead: 0, CacheWrite: 0 })
        {
            return total;
        }

        var seen = _lastTotals.GetOrCreateValue(tally);
        var last = seen.Counts;
        seen.Counts = total;
        if (last is null || total.Input < last.Input || total.Output < last.Output || total.CacheRead < last.CacheRead || total.CacheWrite < last.CacheWrite)
        {
            return total;
        }

        return new TokenCounts(total.Input - last.Input, total.Output - last.Output, total.Reasoning, total.CacheRead - last.CacheRead, total.CacheWrite - last.CacheWrite);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ISessionTally, LastTotal> _lastTotals = [];

    private sealed class LastTotal
    {
        public TokenCounts? Counts { get; set; }
    }

    public bool IsUsageLimit(string? text, int? apiStatus) =>
        apiStatus == 429 || (text is not null && Limit().IsMatch(text));

    public DateTimeOffset? ResetsAt(string? text, DateTimeOffset now) =>
        CodexUsageLimit.ResetsAt(text, now, TimeZoneInfo.Local) ?? GatewayRefusal.ResetsAt(text, now);

    private static List<string> Options(AgentTurn turn)
    {
        List<string> args = ["exec", "--json", "--skip-git-repo-check", "--dangerously-bypass-approvals-and-sandbox"];
        if (!string.IsNullOrEmpty(turn.Task.Model))
        {
            args.Add("--model");
            args.Add(turn.Task.Model);
        }

        if (!string.IsNullOrEmpty(turn.McpUrl))
        {
            args.Add("-c");
            args.Add("mcp_servers.chargehand.url=" + TomlString(turn.McpUrl));
            args.Add("-c");
            args.Add("mcp_servers.chargehand.bearer_token_env_var=" + TomlString(TokenVariable));
        }

        return args;
    }

    private static string TomlString(string value) => "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    /// <summary>The bare arm gets the goal as it is; otherwise the <c>change</c> skill (frontmatter dropped, the goal and plugin root filled in), then the system prompt.</summary>
    private static string Prompt(AgentTurn turn)
    {
        var goal = turn.Task.Goal;
        if (turn.Task.Bare)
        {
            return goal;
        }

        var skill = Path.Combine(turn.PluginDirectory, "skills", "change", "SKILL.md");
        var body = File.Exists(skill) ? WithoutFrontmatter(File.ReadAllText(skill)).Trim() : string.Empty;
        body = body.Replace("${CLAUDE_PLUGIN_ROOT}", turn.PluginDirectory, StringComparison.Ordinal);
        body = body.Contains("$ARGUMENTS", StringComparison.Ordinal)
            ? body.Replace("$ARGUMENTS", goal, StringComparison.Ordinal)
            : (body.Length == 0 ? goal : body + "\n\n" + goal);
        return turn.SystemPrompt.Length == 0 ? body : body + "\n\n" + turn.SystemPrompt;
    }

    private static string WithoutFrontmatter(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return normalized;
        }

        var end = normalized.IndexOf("\n---", 3, StringComparison.Ordinal);
        if (end < 0)
        {
            return normalized;
        }

        var next = normalized.IndexOf('\n', end + 1);
        return next < 0 ? string.Empty : normalized[(next + 1)..];
    }

    private static void FoldItem(JsonElement line, ISessionTally tally)
    {
        if (Prop(line, "item", out var item) && Str(item, "type") == "agent_message" && Str(item, "text") is { Length: > 0 } text)
        {
            tally.AddText(text);
        }
    }

    /// <summary>The turn's own tokens: input without what the cache served (never below zero), output with its reasoning share (a subset of output, so not added again).</summary>
    private static TokenCounts? Totals(JsonElement line)
    {
        if (!Prop(line, "usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var cached = Number(usage, "cached_input_tokens");
        var input = Math.Max(0, Number(usage, "input_tokens") - cached);
        return new TokenCounts(input, Number(usage, "output_tokens"), 0, cached, Number(usage, "cache_write_input_tokens"));
    }

    private static AgentResult Failure(string? message) => new(true, null, null, null, null, message ?? "codex reported an error");

    private static bool Prop(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }

    private static string? Str(JsonElement element, string name) =>
        Prop(element, name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long Number(JsonElement element, string name) =>
        Prop(element, name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) ? n : 0;

    // The usage-limit wording ("You've hit your usage limit ...", either apostrophe) and the transport's own 429 text; "Selected model is at capacity" is not a limit.
    [GeneratedRegex(@"usage limit|rate limit|too many requests|\b(?:status|http|error)\b[\s:=]*429\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Limit();
}
