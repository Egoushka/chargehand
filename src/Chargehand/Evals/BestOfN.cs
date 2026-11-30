using Chargehand.Kernel;

namespace Chargehand.Evals;

/// <summary>One attempt at an edit task in its own sandbox, after the repo's tests and gate ran on it.</summary>
/// <param name="Free">The model is on the free private tier: the call costs nothing, its tokens are still counted.</param>
public sealed record AttemptResult(string Model, bool Free, bool Passed, TokenCounts Tokens, string? Error = null)
{
    public long TotalTokens => Tokens.Input + Tokens.Output + Tokens.Reasoning + Tokens.CacheRead + Tokens.CacheWrite;
}

/// <summary>Runs one attempt: edit in a sandbox of its own, then the repo's tests and gate decide <see cref="AttemptResult.Passed"/>.</summary>
public interface IAttemptRunner
{
    Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct);
}

/// <param name="N">Free attempts per task; 3 is a starting value, not a measured one.</param>
/// <param name="FreeModels">Models the attempts rotate through; each must be in <paramref name="PrivateFree"/>.</param>
/// <param name="PrivateFree">The free private tier from the owner's model policy; read from config, never listed in this repository.</param>
/// <param name="EscalationModel">The paid model that takes the task when no free attempt passes.</param>
public sealed record BestOfNOptions(int N, IReadOnlyList<string> FreeModels, IReadOnlySet<string> PrivateFree, string EscalationModel)
{
    public void Validate()
    {
        if (N < 1)
            throw new ArgumentException("best-of-n needs N of at least 1", nameof(N));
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
public sealed record BestOfNRecord(string Arm, string TaskId, int N, IReadOnlyList<AttemptResult> Attempts, int? Winner, AttemptResult? Escalation, bool Fixture = false)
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
public sealed class BestOfN(BestOfNOptions options, IAttemptRunner free, IAttemptRunner paid)
{
    public async Task<BestOfNRecord> RunAsync(string taskId, bool employerData, CancellationToken ct)
    {
        if (employerData)
            throw new InvalidOperationException($"task {taskId} holds employer data; free models never get it");
        options.Validate();

        var attempts = await Task.WhenAll(Enumerable.Range(0, options.N).Select(i => Attempt(taskId, i, ct)));
        var winner = Array.FindIndex(attempts, a => a.Passed);
        if (winner >= 0)
            return new BestOfNRecord(BestOfNRecord.BestOfNArm, taskId, options.N, attempts, winner, null);

        var escalation = await paid.RunAsync(taskId, options.N, options.EscalationModel, ct);
        return new BestOfNRecord(BestOfNRecord.BestOfNArm, taskId, options.N, attempts, null, escalation);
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
