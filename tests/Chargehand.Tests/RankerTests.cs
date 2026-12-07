using Chargehand.Evals;
using Chargehand.Kernel;
using Chargehand.Modules.Evaluation.Api;

namespace Chargehand.Tests;

/// <summary>The ranking core (docs/specs/2026-11-30-best-of-n.md): fake judges, any kind of candidate.</summary>
public class RankerTests
{
    private static readonly RankTask Task = new("t1", "consumer-x", "title", "name this");

    private sealed class FakeTests(string name, Func<string, (bool Passed, double Score)> by) : ITestJudge
    {
        public string Name => name;

        public Task<TestVerdict> JudgeAsync(RankTask task, Candidate c, CancellationToken ct)
        {
            var (p, s) = by(c.Id);
            return System.Threading.Tasks.Task.FromResult(new TestVerdict(p, s, p ? "ok" : "bad"));
        }
    }

    private sealed class FakeCritic(Func<string, string, PairWinner> by, string model = "free/a") : IPairwiseCritic
    {
        public int Calls;
        public string Name => "critic";
        public string Model => model;

        public Task<PairVerdict> CompareAsync(RankTask task, Candidate a, Candidate b, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return System.Threading.Tasks.Task.FromResult(new PairVerdict(by(a.Id, b.Id), "because", new TokenCounts(10, 2, 0, 0, 0)));
        }
    }

    private static IReadOnlyList<Candidate> Cands(params string[] ids) => [.. ids.Select(i => new Candidate(i, "text " + i))];

    private static Task<RankResult> Rank(IReadOnlyList<Candidate> c, JudgeConfig j) => Ranker.RankAsync(new RankRequest(Task, c, j), default);

    [Fact]
    public async Task Candidates_that_pass_rank_above_those_that_fail_and_critics_order_the_passers()
    {
        var tests = new FakeTests("gate", id => id == "c" ? (false, 0.5) : (true, 1));
        var critic = new FakeCritic((a, b) => b == "b" ? PairWinner.Second : PairWinner.First);
        var result = await Rank(Cands("a", "b", "c"), new JudgeConfig([tests], [critic]));
        Assert.Equal(["b", "a", "c"], result.Ranking.Select(r => r.Id));
        Assert.Equal([1, 2, 3], result.Ranking.Select(r => r.Rank));
        Assert.Equal(2.0, result.Ranking[0].Score);
        Assert.Equal(0.5, result.Ranking[2].Score);
        Assert.Equal(1, critic.Calls);
    }

    [Fact]
    public async Task Critic_ties_are_broken_by_test_score_then_input_order()
    {
        var tests = new FakeTests("gate", id => (true, id == "b" ? 0.9 : id == "c" ? 0.8 : 0.8));
        var critic = new FakeCritic((_, _) => PairWinner.Tie);
        var result = await Rank(Cands("a", "b", "c"), new JudgeConfig([tests], [critic]));
        Assert.Equal(["b", "a", "c"], result.Ranking.Select(r => r.Id));
    }

    [Fact]
    public async Task Without_critics_tests_alone_rank()
    {
        var tests = new FakeTests("gate", id => id == "z" ? (true, 1) : (false, 0.2));
        var result = await Rank(Cands("x", "y", "z"), new JudgeConfig([tests], []));
        Assert.Equal("z", result.Ranking[0].Id);
        Assert.Equal(["x", "y"], result.Ranking.Skip(1).Select(r => r.Id));
    }

    [Fact]
    public async Task Every_judge_call_leaves_evidence_with_consumer_tokens_and_outcome()
    {
        var critic = new FakeCritic((_, _) => PairWinner.First);
        var result = await Rank(Cands("a", "b"), new JudgeConfig([new FakeTests("gate", _ => (true, 1))], [critic]));
        Assert.Equal(3, result.Evidence.Count);
        Assert.All(result.Evidence, e => Assert.Equal("consumer-x", e.Consumer));
        Assert.All(result.Evidence, e => Assert.Equal("ok", e.Outcome));
        var pair = result.Evidence.Single(e => e.Kind == "critic");
        Assert.Equal(["a", "b"], pair.Candidates);
        Assert.Equal("a", pair.Verdict);
        Assert.Equal(10, pair.Tokens.Input);
        Assert.Equal("because", pair.Reason);
        Assert.Contains(result.Ranking[0].Reasons, r => r.StartsWith("gate: pass", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_critic_model_outside_the_allowed_set_is_refused_before_any_call()
    {
        var critic = new FakeCritic((_, _) => PairWinner.First, "public/x");
        await Assert.ThrowsAsync<ArgumentException>(() => Rank(Cands("a", "b"), new JudgeConfig([new FakeTests("g", _ => (true, 1))], [critic], AllowedCriticModels: new HashSet<string> { "free/a" })));
        Assert.Equal(0, critic.Calls);
    }

    [Fact]
    public async Task The_critic_call_cap_skips_pairs_and_says_so()
    {
        var critic = new FakeCritic((_, _) => PairWinner.First);
        var result = await Rank(Cands("a", "b", "c", "d"), new JudgeConfig([new FakeTests("g", _ => (true, 1))], [critic], MaxCriticCalls: 2));
        Assert.Equal(2, critic.Calls);
        Assert.Contains(result.Evidence, e => e.Verdict == "skipped");
    }

    [Fact]
    public async Task A_throwing_judge_is_an_error_outcome_not_a_crash()
    {
        var result = await Rank(Cands("a", "b"), new JudgeConfig([new Throwing()], []));
        Assert.All(result.Evidence, e => Assert.Equal("error", e.Outcome));
        Assert.All(result.Ranking, r => Assert.False(r.Passed));
    }

    private sealed class Throwing : ITestJudge
    {
        public string Name => "t";

        public Task<TestVerdict> JudgeAsync(RankTask task, Candidate c, CancellationToken ct) => throw new InvalidOperationException("down");
    }

    [Fact]
    public void The_core_names_no_path_repository_or_tenant()
    {
        var core = File.ReadAllText(Repo.Path("src", "Modules", "Chargehand.Modules.Evaluation", "Api", "Ranker.cs"));
        foreach (var word in new[] { "System.IO", "Path.", "File.", "Directory", "Repository", "Tenant", "Profile", "work/", "personal/" })
            Assert.DoesNotContain(word, core, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Best_of_n_uses_critics_among_passing_attempts()
    {
        var critic = new FakeCritic((a, b) => PairWinner.Second);
        var options = new BestOfNOptions(["free/a", "free/b", "free/c"], new HashSet<string> { "free/a", "free/b", "free/c" }, "paid/sonnet");
        var free = new Passing();
        var record = await new BestOfN(options, free, free, [critic]).RunAsync("t", false, default);
        Assert.Equal(2, record.Winner);
        Assert.NotNull(record.Ranking);
        Assert.Equal(3, critic.Calls);
    }

    private sealed class Passing : IAttemptRunner
    {
        public Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct) =>
            System.Threading.Tasks.Task.FromResult(new AttemptResult(model, true, true, new TokenCounts(1, 1, 0, 0, 0), Output: "patch " + attempt));
    }
}
