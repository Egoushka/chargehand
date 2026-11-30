using System.Text.Json.Nodes;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Api;

/// <summary>The pools block's <c>logprob_escalation</c> (docs/specs/2026-11-30-logprob-escalation.md): a turn whose mean token logprob is below <paramref name="MeanBelow"/> goes one tier up.
/// Off unless <paramref name="Enabled"/>. <paramref name="MeanBelow"/> is a starting value, not measured. <paramref name="Providers"/> names the providers whose chat completions return logprobs;
/// unset: only Cerebras, the one whose current docs say so without a model caveat.</summary>
public sealed record LogprobSettings(bool Enabled = false, double MeanBelow = -0.5, IReadOnlyList<string>? Providers = null)
{
    public static readonly IReadOnlyList<string> DefaultProviders = ["cerebras"];

    public IEnumerable<string> Problems()
    {
        if (!double.IsFinite(MeanBelow) || MeanBelow >= 0)
            yield return "logprob_escalation.mean_below must be a negative number";
        if (Providers?.Any(string.IsNullOrWhiteSpace) == true)
            yield return "logprob_escalation.providers must not hold an empty name";
    }

    /// <summary>Whether <paramref name="model"/> (<c>provider/id</c>, or <c>free/provider/id</c>) runs on a provider that returns logprobs.</summary>
    public bool Returns(string model)
    {
        var path = model.Split('/');
        return path.Length > 1 && path[..^1].Any(s => (Providers ?? DefaultProviders).Contains(s, StringComparer.OrdinalIgnoreCase));
    }
}

public enum LogprobOutcome
{
    /// <summary>Not looked at: the flag is off, the provider returns no logprobs, or the turn carried none. Nothing is recorded.</summary>
    Skipped,
    Kept,
    Escalate,
}

public sealed record LogprobVerdict(LogprobOutcome Outcome, double? Mean);

/// <summary>The decision, the one-tier move and the records behind <c>chargehand escalations</c>. A record is a <see cref="ScoreRecord"/> named <c>logprob.*</c>: the run id is the task.</summary>
public static class LogprobEscalation
{
    public const string MeanScore = "logprob.mean";
    public const string EscalatedScore = "logprob.escalated";
    public const string GateScore = "logprob.gate";

    public static LogprobVerdict Decide(LogprobSettings? settings, string model, IReadOnlyList<double>? tokenLogprobs)
    {
        if (settings is not { Enabled: true } || !settings.Returns(model))
            return new(LogprobOutcome.Skipped, null);
        var usable = (tokenLogprobs ?? []).Where(v => !double.IsNaN(v) && v <= 0).ToList();
        if (usable.Count == 0)
            return new(LogprobOutcome.Skipped, null);
        var mean = usable.Average();
        return new(mean < settings.MeanBelow ? LogprobOutcome.Escalate : LogprobOutcome.Kept, mean);
    }

    /// <summary>One tier up, never past the top; the failure count starts again.</summary>
    public static TaskTier Raise(TaskTier tier, int topTier) => new(Math.Min(tier.Tier + 1, topTier));

    /// <summary>Record the verdict of a turn; a skipped turn leaves no record.</summary>
    public static async Task RecordTurnAsync(JsonlRunLog log, string taskId, string model, LogprobVerdict verdict, DateTimeOffset at, CancellationToken ct)
    {
        if (verdict is not { Outcome: not LogprobOutcome.Skipped, Mean: { } mean })
            return;
        var source = $"logprob:{model}";
        await log.AppendAsync(new ScoreRecord(taskId, MeanScore, mean, at, source), ct);
        await log.AppendAsync(new ScoreRecord(taskId, EscalatedScore, verdict.Outcome == LogprobOutcome.Escalate ? 1 : 0, at, source), ct);
    }

    /// <summary>Record what the task's gate said once it ran: the half of the pair that says whether the escalation was needed.</summary>
    public static Task RecordGateAsync(JsonlRunLog log, string taskId, bool passed, DateTimeOffset at, CancellationToken ct) =>
        log.AppendAsync(new ScoreRecord(taskId, GateScore, passed ? 1 : 0, at, "logprob:gate"), ct);

    /// <summary>Counts per task with a recorded verdict. <c>caught</c>: escalated and the gate failed (the turn the flag moved up was a bad one).
    /// <c>missed</c>: not escalated and the gate failed. <c>unneeded</c>: escalated and the gate passed. A task whose gate has not reported is <c>pending</c>.</summary>
    public static JsonObject Report(RunLogData data)
    {
        var byTask = data.Scores.Where(s => s.Name is MeanScore or EscalatedScore or GateScore).GroupBy(s => s.RunId);
        JsonArray tasks = [];
        int escalated = 0, caught = 0, unneeded = 0, missed = 0, pending = 0, kept = 0;
        foreach (var g in byTask.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            double? Last(string name) => g.Where(s => s.Name == name).OrderBy(s => s.At).Select(s => (double?)s.Value).LastOrDefault();
            if (Last(EscalatedScore) is not { } esc)
                continue;
            var mean = Last(MeanScore);
            var gate = Last(GateScore);
            var wasEscalated = esc >= 0.5;
            if (wasEscalated)
                escalated++;
            else
                kept++;
            if (gate is null)
                pending++;
            else if (gate < 0.5 && wasEscalated)
                caught++;
            else if (gate < 0.5)
                missed++;
            else if (wasEscalated)
                unneeded++;
            tasks.Add((JsonNode)new JsonObject
            {
                ["task"] = g.Key,
                ["escalated"] = wasEscalated,
                ["mean_logprob"] = mean is { } m && double.IsFinite(m) ? Math.Round(m, 4) : null,
                ["gate"] = gate is null ? null : gate >= 0.5 ? "pass" : "fail",
            });
        }
        return new JsonObject
        {
            ["tasks"] = escalated + kept,
            ["escalated"] = escalated,
            ["caught"] = caught,
            ["unneeded"] = unneeded,
            ["missed"] = missed,
            ["pending"] = pending,
            ["items"] = tasks,
        };
    }

    public static string ReportJson(RunLogData data) => Report(data).ToJsonString(new() { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";

}
