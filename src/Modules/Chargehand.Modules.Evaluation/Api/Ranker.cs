using Chargehand.Kernel;

namespace Chargehand.Modules.Evaluation.Api;

/// <summary>What is being ranked for: a task id, the consumer that asked (every judge call carries it) and the text the judges read. No paths, repositories or tenants.</summary>
public sealed record RankTask(string Id, string Consumer, string Kind, string Prompt);

public sealed record Candidate(string Id, string Content);

/// <summary>A test or gate verdict on one candidate. <paramref name="Score"/> is 0..1; a candidate that does not pass scores below 1.</summary>
public sealed record TestVerdict(bool Passed, double Score, string Reason, TokenCounts? Tokens = null);

public enum PairWinner { First, Second, Tie }

public sealed record PairVerdict(PairWinner Winner, string Reason, TokenCounts? Tokens = null);

/// <summary>Tests or a gate: decides first, and breaks ties.</summary>
public interface ITestJudge
{
    string Name { get; }

    Task<TestVerdict> JudgeAsync(RankTask task, Candidate candidate, CancellationToken ct);
}

/// <summary>A model that picks the better of two candidates.</summary>
public interface IPairwiseCritic
{
    string Name { get; }

    string Model { get; }

    Task<PairVerdict> CompareAsync(RankTask task, Candidate first, Candidate second, CancellationToken ct);
}

/// <param name="MaxCriticCalls">Ceiling on pairwise critic calls for one ranking; pairs beyond it are not judged and the evidence says so.</param>
/// <param name="AllowedCriticModels">When set, a critic whose model is outside it is refused before any call (the free private tier, from the caller's policy).</param>
public sealed record JudgeConfig(IReadOnlyList<ITestJudge> Tests, IReadOnlyList<IPairwiseCritic> Critics, int MaxCriticCalls = int.MaxValue, IReadOnlySet<string>? AllowedCriticModels = null);

public sealed record RankRequest(RankTask Task, IReadOnlyList<Candidate> Candidates, JudgeConfig Judges);

/// <param name="Kind"><c>test</c> or <c>critic</c>.</param>
/// <param name="Outcome"><c>ok</c> or <c>error</c> (the call threw; a failed test, a tied pair).</param>
public sealed record JudgeEvidence(string Judge, string Kind, IReadOnlyList<string> Candidates, string Verdict, string Reason, TokenCounts Tokens, string Outcome, string Consumer);

public sealed record RankedCandidate(string Id, int Rank, double Score, double TestScore, bool Passed, double? CriticWinRate, IReadOnlyList<string> Reasons);

public sealed record RankResult(string TaskId, string Consumer, IReadOnlyList<RankedCandidate> Ranking, IReadOnlyList<JudgeEvidence> Evidence);

/// <summary>
/// Ranks N candidates of any kind (docs/specs/2026-11-30-best-of-n.md). Tests and gates run on every candidate first. Critics then
/// compare the candidates that passed, pairwise, round-robin; with none passing they are not called. Order: passed, then critic win
/// rate, then test score, then input order. A candidate that did not pass ranks by test score below every one that did.
/// <see cref="RankedCandidate.Score"/> is <c>1 + win rate</c> for a pass and the test score (under 1) otherwise.
/// </summary>
public static class Ranker
{
    private static readonly TokenCounts None = new(0, 0, 0, 0, 0);

    public static async Task<RankResult> RankAsync(RankRequest request, CancellationToken ct)
    {
        var (task, candidates, judges) = request;
        if (candidates.Select(c => c.Id).Distinct().Count() != candidates.Count)
            throw new ArgumentException("candidate ids must be unique", nameof(request));
        if (judges.AllowedCriticModels is { } allowed && judges.Critics.FirstOrDefault(c => !allowed.Contains(c.Model)) is { } outside)
            throw new ArgumentException($"critic {outside.Name} runs {outside.Model}, which is not allowed", nameof(request));

        var evidence = new List<JudgeEvidence>();
        var tests = await Task.WhenAll(candidates.Select(c => TestsAsync(task, c, judges.Tests, ct)));
        foreach (var t in tests)
            evidence.AddRange(t.Evidence);

        var passed = candidates.Where((_, i) => tests[i].Passed).ToList();
        var (points, games, pairEvidence) = judges.Critics.Count == 0 || passed.Count < 2 ? ([], [], []) : await CriticsAsync(task, passed, judges, ct);
        evidence.AddRange(pairEvidence);

        double? Rate(string id) => games.TryGetValue(id, out var g) && g > 0 ? points[id] / g : null;
        var rows = candidates.Select((c, i) => (Index: i, Candidate: c, Test: tests[i], Rate: Rate(c.Id))).ToList();
        var ordered = rows
            .OrderByDescending(r => r.Test.Passed)
            .ThenByDescending(r => r.Rate ?? 0)
            .ThenByDescending(r => r.Test.Score)
            .ThenBy(r => r.Index)
            .Select((r, rank) => new RankedCandidate(r.Candidate.Id, rank + 1, r.Test.Passed ? 1 + (r.Rate ?? 0) : Math.Min(r.Test.Score, 0.99), r.Test.Score, r.Test.Passed, r.Rate, Reasons(r.Test, r.Rate)))
            .ToList();
        return new RankResult(task.Id, task.Consumer, ordered, evidence);
    }

    private static List<string> Reasons(TestOutcome test, double? rate)
    {
        var reasons = new List<string>(test.Reasons);
        if (rate is { } r)
            reasons.Add($"critics: {r:0.##} of pairwise points");
        return reasons;
    }

    private sealed record TestOutcome(bool Passed, double Score, List<string> Reasons, List<JudgeEvidence> Evidence);

    private static async Task<TestOutcome> TestsAsync(RankTask task, Candidate candidate, IReadOnlyList<ITestJudge> judges, CancellationToken ct)
    {
        var verdicts = await Task.WhenAll(judges.Select(async j =>
        {
            try
            {
                return (Verdict: await j.JudgeAsync(task, candidate, ct), Outcome: "ok", Judge: j);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return (Verdict: new TestVerdict(false, 0, e.Message), Outcome: "error", Judge: j);
            }
        }));
        var evidence = verdicts.Select(v => new JudgeEvidence(v.Judge.Name, "test", [candidate.Id], v.Verdict.Passed ? "pass" : "fail", v.Verdict.Reason, v.Verdict.Tokens ?? None, v.Outcome, task.Consumer)).ToList();
        var passed = verdicts.Length > 0 && verdicts.All(v => v.Verdict.Passed);
        var score = verdicts.Length == 0 ? 0 : verdicts.Average(v => v.Verdict.Score);
        return new TestOutcome(passed, score, [.. verdicts.Select(v => $"{v.Judge.Name}: {(v.Verdict.Passed ? "pass" : "fail")}, {v.Verdict.Reason}")], evidence);
    }

    private static async Task<(Dictionary<string, double> Points, Dictionary<string, int> Games, List<JudgeEvidence> Evidence)> CriticsAsync(
        RankTask task, List<Candidate> pool, JudgeConfig judges, CancellationToken ct)
    {
        var calls = new List<(Candidate A, Candidate B, IPairwiseCritic Critic)>();
        for (var i = 0; i < pool.Count; i++)
            for (var j = i + 1; j < pool.Count; j++)
                foreach (var critic in judges.Critics)
                    calls.Add((pool[i], pool[j], critic));
        var skipped = Math.Max(0, calls.Count - judges.MaxCriticCalls);
        var run = calls.Take(judges.MaxCriticCalls).ToList();

        var results = await Task.WhenAll(run.Select(async c =>
        {
            try
            {
                return (Call: c, Verdict: await c.Critic.CompareAsync(task, c.A, c.B, ct), Outcome: "ok");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return (Call: c, Verdict: new PairVerdict(PairWinner.Tie, e.Message), Outcome: "error");
            }
        }));

        var points = pool.ToDictionary(c => c.Id, _ => 0.0);
        var games = pool.ToDictionary(c => c.Id, _ => 0);
        var evidence = new List<JudgeEvidence>();
        foreach (var (call, verdict, outcome) in results)
        {
            points[call.A.Id] += verdict.Winner switch { PairWinner.First => 1, PairWinner.Tie => 0.5, _ => 0 };
            points[call.B.Id] += verdict.Winner switch { PairWinner.Second => 1, PairWinner.Tie => 0.5, _ => 0 };
            games[call.A.Id]++;
            games[call.B.Id]++;
            var winner = verdict.Winner switch { PairWinner.First => call.A.Id, PairWinner.Second => call.B.Id, _ => "tie" };
            evidence.Add(new JudgeEvidence(call.Critic.Name, "critic", [call.A.Id, call.B.Id], winner, verdict.Reason, verdict.Tokens ?? None, outcome, task.Consumer));
        }
        if (skipped > 0)
            evidence.Add(new JudgeEvidence("ranker", "critic", [], "skipped", $"{skipped} pairwise calls over the cap of {judges.MaxCriticCalls}", None, "ok", task.Consumer));
        return (points, games, evidence);
    }
}
