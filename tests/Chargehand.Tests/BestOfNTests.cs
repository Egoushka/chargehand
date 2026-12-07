using System.Collections.Concurrent;
using Chargehand.Evals;
using Chargehand.Kernel;
using Chargehand.Modules.Evaluation.Api;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary>Best-of-N on free models (docs/specs/2026-11-30-best-of-n.md): fake runners, no model call.</summary>
public class BestOfNTests
{
    private static readonly IReadOnlySet<string> Private = new HashSet<string> { "free/a", "free/b", "free/c" };

    private sealed class FakeRunner(Func<int, bool> passes, bool free = true) : IAttemptRunner
    {
        public ConcurrentBag<(int Attempt, string Model)> Calls { get; } = [];
        public int InFlight;
        public int MaxInFlight;

        public async Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct)
        {
            Calls.Add((attempt, model));
            var now = Interlocked.Increment(ref InFlight);
            int seen;
            while ((seen = MaxInFlight) < now && Interlocked.CompareExchange(ref MaxInFlight, now, seen) != seen) { }
            // Hold until a second attempt is in flight (or time out), so overlap is observable without a fixed sleep.
            var started = System.Diagnostics.Stopwatch.StartNew();
            while (Volatile.Read(ref MaxInFlight) < 2 && started.Elapsed < TimeSpan.FromSeconds(5))
            {
                ct.ThrowIfCancellationRequested();
                await Task.Yield();
            }
            Interlocked.Decrement(ref InFlight);
            return new AttemptResult(model, free, passes(attempt), new TokenCounts(100, 10, 0, 0, 0));
        }
    }

    private static BestOfNOptions Options() => new(["free/a", "free/b", "free/c"], Private, "paid/sonnet");

    [Fact]
    public async Task N_attempts_run_in_parallel_and_the_lowest_passing_one_wins_without_escalating()
    {
        var free = new FakeRunner(i => i is 1 or 2);
        var paid = new FakeRunner(_ => true, false);
        var record = await new BestOfN(Options(), free, paid).RunAsync("t1", false, default);
        Assert.Equal(3, free.Calls.Count);
        Assert.True(free.MaxInFlight > 1);
        Assert.Equal(1, record.Winner);
        Assert.Null(record.Escalation);
        Assert.Equal("free_win", record.Outcome);
        Assert.Empty(paid.Calls);
    }

    [Fact]
    public async Task Models_rotate_through_the_free_list()
    {
        var free = new FakeRunner(_ => true);
        await new BestOfN(Options(), free, new FakeRunner(_ => true, false)).RunAsync("t", false, default);
        Assert.Equal(["free/a", "free/b", "free/c"], free.Calls.OrderBy(c => c.Attempt).Select(c => c.Model));
    }

    [Fact]
    public async Task When_none_pass_the_paid_model_takes_the_task_once()
    {
        var paid = new FakeRunner(_ => true, false);
        var record = await new BestOfN(Options(), new FakeRunner(_ => false), paid).RunAsync("t", false, default);
        Assert.Null(record.Winner);
        Assert.Single(paid.Calls);
        Assert.Equal("paid/sonnet", record.Escalation!.Model);
        Assert.Equal("escalated_pass", record.Outcome);
        Assert.Equal("escalated_fail", (await new BestOfN(Options(), new FakeRunner(_ => false), new FakeRunner(_ => false, false)).RunAsync("t", false, default)).Outcome);
    }

    [Fact]
    public async Task A_crashing_attempt_counts_as_a_failure_and_does_not_stop_the_others()
    {
        var record = await new BestOfN(Options(), new Crashing(), new FakeRunner(_ => true, false)).RunAsync("t", false, default);
        Assert.Equal(2, record.Winner);
        Assert.Equal("boom", record.Attempts[0].Error);
    }

    private sealed class Crashing : IAttemptRunner
    {
        public Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct) =>
            attempt < 2 ? throw new InvalidOperationException("boom") : Task.FromResult(new AttemptResult(model, true, true, new TokenCounts(1, 1, 0, 0, 0)));
    }

    [Fact]
    public async Task Employer_data_never_reaches_a_runner()
    {
        var free = new FakeRunner(_ => true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new BestOfN(Options(), free, free).RunAsync("t", true, default));
        Assert.Empty(free.Calls);
    }

    [Fact]
    public async Task A_model_outside_the_private_tier_is_refused_before_any_call()
    {
        var free = new FakeRunner(_ => true);
        var options = new BestOfNOptions(["free/a", "public/c"], Private, "paid/sonnet");
        await Assert.ThrowsAsync<ArgumentException>(() => new BestOfN(options, free, free).RunAsync("t", false, default));
        Assert.Empty(free.Calls);
    }

    private static readonly PriceTable Prices = new(new Dictionary<string, ModelPrice> { ["paid/sonnet"] = new(3m, 15m, 0m, 0m) });

    private static AttemptResult Call(string model, bool free, bool passed, long input, long output) => new(model, free, passed, new TokenCounts(input, output, 0, 0, 0));

    [Fact]
    public void Free_calls_cost_nothing_but_report_tokens_and_paid_calls_use_the_price_table()
    {
        var rows = new List<BestOfNRecord>
        {
            new("best_of_n", "a", 2, [Call("free/a", true, true, 1000, 100)], 0, null),
            new("best_of_n", "b", 2, [Call("free/a", true, false, 1000, 100)], null, Call("paid/sonnet", false, true, 1_000_000, 100_000)),
            new("single", "a", 1, [Call("paid/sonnet", false, true, 1_000_000, 0)], 0, null),
            new("single", "b", 1, [Call("paid/sonnet", false, false, 1_000_000, 0)], null, null),
        };
        var report = BestOfNReport.Build(rows, Prices);
        Assert.Equal("runs", report.Source);
        Assert.Equal(2, report.BestOfN.Passed);
        Assert.Equal(4.5m, report.BestOfN.Usd);
        Assert.Equal(2200, report.BestOfN.FreeTokens);
        Assert.Equal(1_100_000, report.BestOfN.PaidTokens);
        Assert.Equal(1, report.BestOfN.Escalated);
        Assert.Equal(1.0 / 4.5, report.BestOfN.PassRatePerUsd!.Value, 9);
        Assert.Equal(6m, report.SingleSonnet.Usd);
        Assert.Equal(0.5 / 6, report.SingleSonnet.PassRatePerUsd!.Value, 9);
        Assert.Equal("best_of_n", report.BetterPerDollar);
    }

    [Fact]
    public void An_arm_with_no_paid_spend_has_no_ratio_and_an_unpriced_model_blocks_the_ratio()
    {
        var free = BestOfNReport.Build([new("best_of_n", "a", 1, [Call("free/a", true, true, 5, 5)], 0, null)], Prices);
        Assert.Null(free.BestOfN.PassRatePerUsd);
        Assert.Equal(10, free.BestOfN.Tokens);
        var unpriced = BestOfNReport.Build([new("single", "a", 1, [Call("paid/unknown", false, true, 5, 5)], 0, null)], Prices);
        Assert.Null(unpriced.SingleSonnet.PassRatePerUsd);
        Assert.Equal(["paid/unknown"], unpriced.SingleSonnet.UnpricedModels);
    }

    [Fact]
    public void The_command_runs_on_the_fixture_and_marks_the_report_as_one()
    {
        var root = Directory.CreateTempSubdirectory("bon").FullName;
        try
        {
            var outFile = Path.Combine(root, "report.json");
            Assert.Equal(0, BestOfNCli.Run(["--out", outFile], Repo.Path(), null, new StringWriter(), new StringWriter()));
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(outFile));
            var top = doc.RootElement;
            Assert.Equal("fixture", top.GetProperty("source").GetString());
            Assert.True(top.GetProperty("fixture").GetBoolean());
            Assert.Equal(2, top.GetProperty("best_of_n").GetProperty("tasks").GetInt32());
            Assert.Equal(2, top.GetProperty("single_sonnet").GetProperty("passed").GetInt32());
            Assert.True(top.GetProperty("best_of_n").GetProperty("pass_rate_per_usd").GetDouble() > top.GetProperty("single_sonnet").GetProperty("pass_rate_per_usd").GetDouble());
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Recorded_runs_are_reported_as_runs()
    {
        var root = Directory.CreateTempSubdirectory("bon").FullName;
        try
        {
            var runs = Path.Combine(root, "runs.jsonl");
            File.WriteAllText(runs, File.ReadAllText(Repo.Path("evals", "best-of-n.fixture.jsonl")).Replace("\"fixture\":true,", "", StringComparison.Ordinal));
            var outFile = Path.Combine(root, "r.json");
            Assert.Equal(0, BestOfNCli.Run([runs, "--prices", Repo.Path("profiles", "example.json"), "--out", outFile], Repo.Path(), null, new StringWriter(), new StringWriter()));
            Assert.Contains("\"source\": \"runs\"", File.ReadAllText(outFile), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
