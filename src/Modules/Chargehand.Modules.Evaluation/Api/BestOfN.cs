using Chargehand.Kernel;

namespace Chargehand.Modules.Evaluation.Api;

/// <summary>One attempt at an edit task in its own sandbox, after the repo's tests and gate ran on it.</summary>
/// <param name="Free">The model is on the free private tier: the call costs nothing, its tokens are still counted.</param>
public sealed record AttemptResult(string Model, bool Free, bool Passed, TokenCounts Tokens, string? Error = null, string? Output = null)
{
    public long TotalTokens => Tokens.Input + Tokens.Output + Tokens.Reasoning + Tokens.CacheRead + Tokens.CacheWrite;
}

/// <summary>Runs one attempt: edit in a sandbox of its own, then the repo's tests and gate decide <see cref="AttemptResult.Passed"/>.</summary>
public interface IAttemptRunner
{
    Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct);
}

/// <param name="FreeModels">Models the attempts rotate through; each must be in <paramref name="PrivateFree"/>. Their count caps the attempts: N is derived from the live load (<see cref="AttemptSlots"/>), never a constant.</param>
/// <param name="PrivateFree">The free private tier from the owner's model policy; read from config, never listed in this repository.</param>
/// <param name="EscalationModel">The paid model that takes the task when no free attempt passes.</param>
public sealed record BestOfNOptions(IReadOnlyList<string> FreeModels, IReadOnlySet<string> PrivateFree, string EscalationModel)
{
    public void Validate()
    {
        if (FreeModels.Count == 0)
            throw new ArgumentException("best-of-n needs at least one free model", nameof(FreeModels));
        if (FreeModels.FirstOrDefault(m => !PrivateFree.Contains(m)) is { } outside)
            throw new ArgumentException($"{outside} is not on the free private tier", nameof(FreeModels));
    }
}

/// <summary>What happened to one task: the arm it ran under, every attempt and the escalation, if any.</summary>
/// <param name="Arm"><c>best_of_n</c> or <c>single</c> (one run of the paid model, the baseline).</param>
/// <param name="Winner">Index into <paramref name="Attempts"/> of the passing attempt that was taken (the lowest index), else null.</param>
/// <param name="Fixture">The row is an example, not a recorded run.</param>
public sealed record BestOfNRecord(string Arm, string TaskId, int N, IReadOnlyList<AttemptResult> Attempts, int? Winner, AttemptResult? Escalation, bool Fixture = false, RankResult? Ranking = null)
{
    public const string BestOfNArm = "best_of_n";
    public const string SingleArm = "single";

    public bool Passed => Winner is not null || Escalation is { Passed: true };

    public IEnumerable<AttemptResult> Calls => Escalation is null ? Attempts : Attempts.Append(Escalation);

    /// <summary><c>free_win</c>, <c>escalated_pass</c>, <c>escalated_fail</c>, or <c>single_pass</c>/<c>single_fail</c> for the baseline.</summary>
    public string Outcome => Arm == SingleArm
        ? Passed ? "single_pass" : "single_fail"
        : Winner is not null ? "free_win" : Escalation is { Passed: true } ? "escalated_pass" : "escalated_fail";
}

/// <summary>
/// Best-of-N on free models (docs/specs/2026-11-30-best-of-n.md): N attempts in parallel, each in its own sandbox; the repo's
/// tests and gate pick the winner; the task goes to the paid model only when none passed. Employer data never reaches it.
/// </summary>
public sealed class BestOfN(BestOfNOptions options, IAttemptRunner free, IAttemptRunner paid, IReadOnlyList<IPairwiseCritic>? critics = null, string consumer = "chargehand-edit", ILoadGovernor? governor = null)
{
    public async Task<BestOfNRecord> RunAsync(string taskId, bool employerData, CancellationToken ct)
    {
        if (employerData)
            throw new InvalidOperationException($"task {taskId} holds employer data; free models never get it");
        options.Validate();

        var slots = await AttemptSlots.AcquireAsync(governor, options.FreeModels.Count, ct);
        var n = slots.Count;
        AttemptResult[] attempts;
        try
        {
            attempts = await Task.WhenAll(Enumerable.Range(0, n).Select(i => Attempt(taskId, i, ct)));
        }
        finally
        {
            slots.Release();
        }
        var ranking = await Ranker.RankAsync(new RankRequest(new RankTask(taskId, consumer, "edit", taskId),
            [.. attempts.Select((a, i) => new Candidate(i.ToString(System.Globalization.CultureInfo.InvariantCulture), a.Output ?? ""))],
            new JudgeConfig([new AttemptTests(attempts)], critics ?? [], AllowedCriticModels: options.PrivateFree)), ct);
        if (ranking.Ranking[0].Passed)
            return new BestOfNRecord(BestOfNRecord.BestOfNArm, taskId, n, attempts, int.Parse(ranking.Ranking[0].Id, System.Globalization.CultureInfo.InvariantCulture), null, Ranking: ranking);

        var escalation = await paid.RunAsync(taskId, n, options.EscalationModel, ct);
        return new BestOfNRecord(BestOfNRecord.BestOfNArm, taskId, n, attempts, null, escalation, Ranking: ranking);
    }

    /// <summary>The repo's tests and gate already ran inside each attempt; this hands their verdicts to the ranker.</summary>
    private sealed class AttemptTests(AttemptResult[] attempts) : ITestJudge
    {
        public string Name => "repo-tests";

        public Task<TestVerdict> JudgeAsync(RankTask task, Candidate candidate, CancellationToken ct)
        {
            var a = attempts[int.Parse(candidate.Id, System.Globalization.CultureInfo.InvariantCulture)];
            return Task.FromResult(new TestVerdict(a.Passed, a.Passed ? 1 : 0, a.Error ?? (a.Passed ? "tests and gate passed" : "tests or gate failed"), a.Tokens));
        }
    }

    private async Task<AttemptResult> Attempt(string taskId, int index, CancellationToken ct)
    {
        var model = options.FreeModels[index % options.FreeModels.Count];
        try
        {
            return await free.RunAsync(taskId, index, model, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return new AttemptResult(model, true, false, new TokenCounts(0, 0, 0, 0, 0), e.Message);
        }
    }
}
