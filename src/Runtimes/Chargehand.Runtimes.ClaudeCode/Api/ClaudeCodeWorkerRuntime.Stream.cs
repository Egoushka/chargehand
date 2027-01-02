using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Chargehand.Contracts;
using Chargehand.Kernel;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Runtimes.ClaudeCode.Core;

namespace Chargehand.Runtimes.ClaudeCode.Api;

public sealed partial class ClaudeCodeWorkerRuntime
{
    /// <summary>
    /// Text the CLI printed, without the exact header and environment values of the session's grants and the runtime's own key and header values: the CLI may echo what it was
    /// given, and this text reaches the run log. Values under four characters are left, as they would mangle ordinary words.
    /// </summary>
    private static string Redact(string text, Session s)
    {
        foreach (var value in s.Redactions.Concat((s.Spec.Services ?? []).SelectMany(g => g.Transport switch
                 {
                     HttpServiceTransport http => http.Headers.Values,
                     StdioServiceTransport stdio => stdio.Env.Values,
                     _ => [],
                 }).Where(v => v.Length >= 4).OrderByDescending(v => v.Length)))
            text = text.Replace(value, "[redacted]", StringComparison.Ordinal);
        return text;
    }

    /// <summary>Folds one stream-json event into the session's messages. Returns true on the final result event.</summary>
    internal static bool Apply(Session s, JsonElement e, bool compact)
    {
        var type = e.GetProperty("type").GetString();
        return type switch
        {
            "assistant" => ApplyAssistant(s, e),
            "user" => ApplyUser(s, e),
            "rate_limit_event" => ApplyRateLimit(s, e),
            "system" => ApplySystem(s, e),
            "result" => ApplyResult(s, e, compact),
            _ => false,
        };
    }

    private static bool ApplyAssistant(Session s, JsonElement e)
    {
        var now = DateTimeOffset.UtcNow;
        var last = s.Messages.Count > 0 ? s.Messages[^1] : null;
        // The CLI emits one event per content block; blocks of one API message share its id.
        var m = e.GetProperty("message");
        var id = m.GetProperty("id").GetString()!;
        var (text, tools, _) = Content(m);
        var error = e.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.String ? err.GetString() : null;
        if (last is { Kind: WorkerMessageKind.Assistant } && last.Id == id)
            s.Messages[^1] = last with { Text = last.Text + text, ToolOutput = last.ToolOutput + tools, Tokens = Tokens(m) ?? last.Tokens, Error = error ?? last.Error };
        else
        {
            Complete(s, now);
            s.Messages.Add(new WorkerMessage(id, WorkerMessageKind.Assistant, now, text, Tokens(m), null,
                s.Spec.Model is { } sm ? $"{sm.ProviderId}/{sm.ModelId}" : null, tools, error, Subscription: s.OnFallback ? null : s.Subscription));
        }
        return false;
    }

    private static bool ApplyUser(Session s, JsonElement e)
    {
        // Tool results belong to the assistant message that called the tools (evidence scope).
        if (s.Messages.FindLastIndex(x => x.Kind == WorkerMessageKind.Assistant) is var i and >= 0)
        {
            var (_, called, returned) = Content(e.GetProperty("message"));
            s.Messages[i] = s.Messages[i] with { ToolOutput = s.Messages[i].ToolOutput + called, ToolResults = [.. s.Messages[i].ToolResults ?? [], .. returned] };
        }
        return false;
    }

    private static bool ApplyRateLimit(Session s, JsonElement e)
    {
        // The subscription's windows (ADR 0098). A turn on the fallback key reports none, and a stray one is not the subscription's.
        if (!s.OnFallback)
            s.Subscription = SubscriptionUsage.Merge(s.Subscription, RateLimitEvent.Read(e));
        return false;
    }

    private static bool ApplySystem(Session s, JsonElement e)
    {
        if (!e.TryGetProperty("subtype", out var kind))
            return false;
        switch (kind.GetString())
        {
            case "init":
                NoteServers(s, e);
                return false;
            case "compact_boundary":
                var now = DateTimeOffset.UtcNow;
                Complete(s, now);
                s.Messages.Add(new WorkerMessage($"compact_{Guid.NewGuid():N}", WorkerMessageKind.Compaction, now, null, null, now));
                return false;
            default:
                return false;
        }
    }

    private static bool ApplyResult(Session s, JsonElement e, bool compact)
    {
        var now = DateTimeOffset.UtcNow;
        Complete(s, now);
        if (compact)
            RecordCompaction(s, e, now);
        else
            RecordResult(s, e, now);
        return true;
    }

    private static void RecordCompaction(Session s, JsonElement e, DateTimeOffset now)
    {
        // The steered compaction's own call: its usage counts toward the node's budget.
        var tokens = e.TryGetProperty("usage", out var u) ? Tokens(u) : null;
        var c = s.Messages.FindLastIndex(x => x.Kind == WorkerMessageKind.Compaction);
        if (c >= 0 && s.Messages[c].Tokens is null)
            s.Messages[c] = s.Messages[c] with { Tokens = tokens };
        else
            s.Messages.Add(new WorkerMessage($"compact_{Guid.NewGuid():N}", WorkerMessageKind.Compaction, now, null, tokens, now));
    }

    private static void RecordResult(Session s, JsonElement e, DateTimeOffset now)
    {
        ReconcileOutput(s, e);
        var isError = e.GetProperty("is_error").GetBoolean();
        s.Result = TurnResult.Of(e);
        s.Messages.Add(Idle(s.Interrupted ? IdleOutcome.Interrupted : isError ? IdleOutcome.Failed : IdleOutcome.Succeeded,
            isError ? Redact(ErrorText(e), s) : null));
    }

    /// <summary>
    /// The <c>init</c> event lists every server of the CLI's config with a status (<c>connected</c>, <c>failed</c>, ...). A granted one
    /// that is not connected gives the worker none of its tools for the turn; it is kept, by server, for <see cref="UnavailableServices"/>
    /// and stays once seen, so a turn that lost a server is not forgotten by a later one that got it back.
    /// </summary>
    private static void NoteServers(Session s, JsonElement init)
    {
        if (s.Spec.Services is not { Count: > 0 } grants)
            return;
        var status = new Dictionary<string, string>();
        if (init.TryGetProperty("mcp_servers", out var listed) && listed.ValueKind == JsonValueKind.Array)
            foreach (var server in listed.EnumerateArray())
                if (server.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
                    status[name.GetString()!] = server.TryGetProperty("status", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString()! : "unknown";
        foreach (var grant in grants)
            if (status.GetValueOrDefault(grant.Server, "absent") is var state && !state.Equals("connected", StringComparison.OrdinalIgnoreCase))
                s.UnavailableServices[grant.Server] = state;
    }

    /// <summary>
    /// Why an error result failed: its <c>result</c> text, else what the event does carry. The <c>error_*</c> subtypes have no
    /// <c>result</c> (the SDK reference lists <c>errors</c> for them; 2.1.283 emits it), and a <c>success</c> one flagged
    /// <c>is_error</c> can carry it empty. Without this a failed turn with no assistant message reaches WorkerNode with no reason.
    /// </summary>
    internal static string ErrorText(JsonElement e)
    {
        var status = ErrorStatus(e);
        // 2.1.303's subscription limit ("You've hit your session limit · resets 4:41pm (Europe/Kiev)") names no 429; the status lets WorkerNode see a rate limit.
        if (ErrorResultText(e) is { } result)
            return status is null ? result : $"{result} (API status {status})";
        var subtype = Subtype(e);
        var text = new StringBuilder("claude reported ").Append(subtype switch { null => "an error result", "success" => "success with is_error", _ => subtype });
        AppendTurns(e, text);
        if (status is not null)
            text.Append(" (API status ").Append(status).Append(')');
        if (ErrorLines(e) is { Count: > 0 } lines)
            text.Append(": ").Append(string.Join("; ", lines));
        return text.ToString();
    }

    private static string? ErrorStatus(JsonElement e) =>
        e.TryGetProperty("api_error_status", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetRawText() : null;

    private static string? Subtype(JsonElement e) =>
        e.TryGetProperty("subtype", out var st) && st.ValueKind == JsonValueKind.String ? st.GetString() : null;

    private static string? ErrorResultText(JsonElement e)
    {
        if (!e.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.String)
            return null;
        var text = result.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static void AppendTurns(JsonElement e, StringBuilder text)
    {
        if (e.TryGetProperty("num_turns", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var turns))
            text.Append(CultureInfo.InvariantCulture, $" after {turns} turn{(turns == 1 ? "" : "s")}");
    }

    private static IReadOnlyList<string> ErrorLines(JsonElement e)
    {
        if (!e.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Array)
            return [];
        return [.. errors.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(x.GetString())).Select(x => x.GetString()!)];
    }

    /// <summary>
    /// Assistant events carry the message_start usage, whose output count is a stub (1-3 tokens); only the result
    /// event totals the turn's output. The shortfall goes to the turn's last assistant message, so node totals and
    /// cost are right. ponytail: per-call output is lumped onto one call; read message_delta events via
    /// --include-partial-messages if per-call output matters.
    /// </summary>
    private static void ReconcileOutput(Session s, JsonElement result)
    {
        if (!result.TryGetProperty("usage", out var u) || !u.TryGetProperty("output_tokens", out var total))
            return;
        var turnStart = s.Messages.FindLastIndex(x => x.Kind == WorkerMessageKind.User);
        var last = s.Messages.FindLastIndex(x => x.Kind == WorkerMessageKind.Assistant && x.Tokens is not null);
        if (last <= turnStart)
            return;
        var counted = s.Messages.Skip(turnStart + 1).Where(x => x.Kind == WorkerMessageKind.Assistant && x.Tokens is not null).Sum(x => x.Tokens!.Output);
        if (total.GetInt64() > counted)
            s.Messages[last] = s.Messages[last] with { Tokens = s.Messages[last].Tokens! with { Output = s.Messages[last].Tokens!.Output + total.GetInt64() - counted } };
    }

    private static WorkerMessage Idle(IdleOutcome outcome, string? error) =>
        new($"idle_{Guid.NewGuid():N}", WorkerMessageKind.Idle, DateTimeOffset.UtcNow, null, null, Error: error, Outcome: outcome);

    /// <summary>Marks the open assistant message completed: a later event means its call has finished.</summary>
    private static void Complete(Session s, DateTimeOffset now)
    {
        if (s.Messages.FindLastIndex(x => x.Kind == WorkerMessageKind.Assistant) is var i and >= 0 && s.Messages[i].Completed is null)
            s.Messages[i] = s.Messages[i] with { Completed = now };
    }

    private static (string Text, string Tools, IReadOnlyList<string> Results) Content(JsonElement message)
    {
        var text = new StringBuilder();
        var tools = new StringBuilder();
        var results = new List<string>();
        if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            foreach (var block in content.EnumerateArray())
                switch (block.GetProperty("type").GetString())
                {
                    case "text":
                        text.Append(block.GetProperty("text").GetString());
                        break;
                    case "tool_use":
                        tools.Append(block.GetRawText()).Append('\n');
                        break;
                    case "tool_result":
                        tools.Append(block.GetRawText()).Append('\n');
                        if (block.TryGetProperty("content", out var body))
                            results.Add(ResultText(body));
                        break;
                }
        return (text.ToString(), tools.ToString(), results);
    }

    /// <summary>A tool result's content is a string, or blocks of which the text ones are the reply.</summary>
    private static string ResultText(JsonElement body) => body.ValueKind switch
    {
        JsonValueKind.String => body.GetString()!,
        JsonValueKind.Array => string.Concat(body.EnumerateArray()
            .Where(b => b.ValueKind == JsonValueKind.Object && b.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
            .Select(b => b.GetProperty("text").GetString())),
        _ => body.GetRawText(),
    };

    /// <summary>Anthropic usage; reasoning tokens are billed as output and not reported apart.</summary>
    private static TokenCounts? Tokens(JsonElement m)
    {
        var u = m.TryGetProperty("usage", out var inner) ? inner : m;
        if (u.ValueKind != JsonValueKind.Object || !u.TryGetProperty("input_tokens", out var input))
            return null;
        long Get(string name) => u.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
        return new TokenCounts(input.GetInt64(), Get("output_tokens"), 0, Get("cache_read_input_tokens"), Get("cache_creation_input_tokens"));
    }
}
