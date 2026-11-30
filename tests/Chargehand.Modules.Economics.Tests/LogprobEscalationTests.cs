using System.Text.Json.Nodes;
using Chargehand.Modules.Economics.Api;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Modules.Economics.Tests;

/// <summary>Confidence escalation (docs/specs/2026-11-30-logprob-escalation.md, checks L1 to L6). Fake token logprobs only: no model is called.</summary>
public sealed class LogprobEscalationTests : IDisposable
{
    private static readonly LogprobSettings On = new(Enabled: true, MeanBelow: -0.5);
    private static readonly DateTimeOffset T0 = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("logprob").FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void L1_A_mean_below_the_threshold_escalates_and_one_at_or_above_keeps()
    {
        Assert.Equal(new(LogprobOutcome.Escalate, -0.9), LogprobEscalation.Decide(On, "cerebras/m", [-1.0, -0.8]));
        Assert.Equal(LogprobOutcome.Kept, LogprobEscalation.Decide(On, "cerebras/m", [-0.5, -0.5]).Outcome);
        Assert.Equal(LogprobOutcome.Kept, LogprobEscalation.Decide(On, "free/cerebras/m", [-0.01]).Outcome);
    }

    [Fact]
    public void L2_Off_a_provider_without_logprobs_or_a_turn_without_them_is_skipped()
    {
        Assert.Equal(LogprobOutcome.Skipped, LogprobEscalation.Decide(On with { Enabled = false }, "cerebras/m", [-9]).Outcome);
        Assert.Equal(LogprobOutcome.Skipped, LogprobEscalation.Decide(null, "cerebras/m", [-9]).Outcome);
        Assert.Equal(LogprobOutcome.Skipped, LogprobEscalation.Decide(On, "free/groq/openai/gpt-oss-120b", [-9]).Outcome);
        Assert.Equal(LogprobOutcome.Skipped, LogprobEscalation.Decide(On, "cerebras/m", null).Outcome);
        Assert.Equal(LogprobOutcome.Skipped, LogprobEscalation.Decide(On, "cerebras/m", []).Outcome);
        Assert.Equal(LogprobOutcome.Skipped, LogprobEscalation.Decide(On, "m", [-9]).Outcome);
    }

    [Fact]
    public void L3_Providers_are_configurable_and_the_threshold_must_be_negative()
    {
        var gemini = On with { Providers = ["Gemini"] };
        Assert.Equal(LogprobOutcome.Escalate, LogprobEscalation.Decide(gemini, "gemini/flash", [-2]).Outcome);
        Assert.Equal(LogprobOutcome.Skipped, LogprobEscalation.Decide(gemini, "cerebras/m", [-2]).Outcome);
        Assert.Empty(On.Problems());
        Assert.Single((On with { MeanBelow = 0 }).Problems());
        Assert.Single(new PoolsSettings(Enabled: true, Tiers: [new("a", ["p/x"])], LogprobEscalation: On with { MeanBelow = 1 }).Problems(), p => p.StartsWith("logprob_escalation", StringComparison.Ordinal));
    }

    [Fact]
    public void L4_Raise_moves_one_tier_up_and_stops_at_the_top()
    {
        Assert.Equal(new TaskTier(1), LogprobEscalation.Raise(new TaskTier(0, 1), 2));
        Assert.Equal(new TaskTier(2), LogprobEscalation.Raise(new TaskTier(2), 2));
    }

    [Fact]
    public async Task L5_Records_pair_each_verdict_with_the_gate_and_a_skipped_turn_leaves_nothing()
    {
        var log = new JsonlRunLog(Path.Combine(_dir, "run-log.jsonl"));
        await Turn(log, "t1", [-2.0], gate: false);
        await Turn(log, "t2", [-2.0], gate: true);
        await Turn(log, "t3", [-0.1], gate: false);
        await Turn(log, "t4", [-0.1], gate: true);
        await Turn(log, "t5", [-0.1], gate: null);
        await LogprobEscalation.RecordTurnAsync(log, "t6", "groq/x", LogprobEscalation.Decide(On, "groq/x", [-5]), T0, default);
        await LogprobEscalation.RecordGateAsync(log, "t6", false, T0, default);

        var report = LogprobEscalation.Report(await log.ReadAllAsync(default));

        Assert.Equal((5, 2, 1, 1, 1, 1), (Int(report, "tasks"), Int(report, "escalated"), Int(report, "caught"), Int(report, "unneeded"), Int(report, "missed"), Int(report, "pending")));
        var items = report["items"]!.AsArray();
        Assert.Equal(-2.0, (double)items[0]!["mean_logprob"]!);
        Assert.Equal("fail", (string)items[0]!["gate"]!);
        Assert.Null(items[4]!["gate"]);
    }

    [Fact]
    public async Task L6_The_report_is_JSON_and_an_empty_log_reports_zero()
    {
        var empty = JsonNode.Parse(LogprobEscalation.ReportJson(await new JsonlRunLog(Path.Combine(_dir, "none.jsonl")).ReadAllAsync(default)))!;
        Assert.Equal(0, Int(empty.AsObject(), "tasks"));
        Assert.Empty(empty["items"]!.AsArray());
    }

    private static int Int(JsonObject o, string key) => (int)o[key]!;

    private static async Task Turn(JsonlRunLog log, string task, double[] logprobs, bool? gate)
    {
        await LogprobEscalation.RecordTurnAsync(log, task, "cerebras/m", LogprobEscalation.Decide(On, "cerebras/m", logprobs), T0, default);
        if (gate is { } passed)
            await LogprobEscalation.RecordGateAsync(log, task, passed, T0.AddMinutes(1), default);
    }
}
