using System.Text.Json;

namespace Chargehand.Modules.Gateway.Api;

/// <summary>Context edits and cleared tokens one run's calls reported (CE-2), from the gateway log lines.</summary>
public sealed record RunContextEdits(int AppliedEdits, long ClearedTokens, int ClearedToolUses, int Calls);

/// <summary>What a batch's model endpoint applied to context, read from the egress container's log, per run and in total.
/// <see cref="ClearedTokens"/> is the input tokens the response said the edits cleared (zero when the upstream does not report them);
/// <see cref="ClearedToolUses"/> includes the gateway's own tool-result clearing when the gateway rewrote a request.</summary>
public sealed record ContextEditLedger(int AppliedEdits, long ClearedTokens, int ClearedToolUses, int Calls, IReadOnlyDictionary<string, RunContextEdits> ByRun)
{
    public static readonly ContextEditLedger None = new(0, 0, 0, 0, new Dictionary<string, RunContextEdits>());

    public ContextEditLedger Plus(ContextEditLedger other)
    {
        if (other.Calls == 0)
            return this;
        if (Calls == 0)
            return other;
        var runs = new Dictionary<string, RunContextEdits>(ByRun);
        foreach (var (run, edits) in other.ByRun)
            runs[run] = runs.TryGetValue(run, out var mine)
                ? new RunContextEdits(mine.AppliedEdits + edits.AppliedEdits, mine.ClearedTokens + edits.ClearedTokens, mine.ClearedToolUses + edits.ClearedToolUses, mine.Calls + edits.Calls)
                : edits;
        return new ContextEditLedger(AppliedEdits + other.AppliedEdits, ClearedTokens + other.ClearedTokens, ClearedToolUses + other.ClearedToolUses, Calls + other.Calls, runs);
    }

    /// <summary>The edit lines in an egress container's log; <see cref="None"/> when no call applied an edit. Lines without an edit field are skipped.</summary>
    public static ContextEditLedger Parse(string log)
    {
        var totalEdits = 0;
        long totalTokens = 0;
        var totalTools = 0;
        var totalCalls = 0;
        Dictionary<string, RunContextEdits> runs = [];
        foreach (var raw in log.Split('\n'))
        {
            if (!TryRead(raw, out var entry))
                continue;
            totalEdits += entry.AppliedEdits;
            totalTokens += entry.ClearedTokens;
            totalTools += entry.ClearedToolUses;
            totalCalls++;
            if (entry.ModelRun is { } run)
                Add(runs, run, entry);
        }
        return totalCalls == 0 ? None : new ContextEditLedger(totalEdits, totalTokens, totalTools, totalCalls, runs);
    }

    private static bool TryRead(string raw, out GatewayLogLine entry)
    {
        entry = null!;
        var line = raw.Trim();
        if (!line.StartsWith('{') || !MentionsEdits(line))
            return false;
        GatewayLogLine? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(line, GatewayJsonContext.Default.GatewayLogLine);
        }
        catch (JsonException)
        {
            return false;
        }
        if (parsed is null || (parsed.AppliedEdits == 0 && parsed.ClearedTokens == 0 && parsed.ClearedToolUses == 0))
            return false;
        entry = parsed;
        return true;
    }

    private static bool MentionsEdits(string line) =>
        line.Contains("\"applied_edits\"", StringComparison.Ordinal) || line.Contains("\"cleared_tokens\"", StringComparison.Ordinal)
        || line.Contains("\"cleared_tool_uses\"", StringComparison.Ordinal);

    private static void Add(Dictionary<string, RunContextEdits> runs, string run, GatewayLogLine entry)
    {
        var mine = runs.GetValueOrDefault(run);
        runs[run] = new RunContextEdits((mine?.AppliedEdits ?? 0) + entry.AppliedEdits, (mine?.ClearedTokens ?? 0) + entry.ClearedTokens,
            (mine?.ClearedToolUses ?? 0) + entry.ClearedToolUses, (mine?.Calls ?? 0) + 1);
    }
}
