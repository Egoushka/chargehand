using System.Collections.Concurrent;
using Chargehand.Kernel;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Modules.Evaluation.Api;

/// <summary>Best-of-N in front of the task runner (docs/specs/2026-11-30-best-of-n.md). A task that opted in (<see cref="ResolvedTask.BestOfN"/>) runs as sibling attempts
/// <c>&lt;id&gt;.bon&lt;k&gt;</c>, each on one free model with a verify-only handover (tests and gate run, nothing pushed). The lowest passing attempt's work is then handed over
/// normally: the task continues from its kept bundle on that model. When none passes, the task runs once on the escalation model. A task that did not opt in goes straight through.</summary>
/// <param name="employerData">True for a task whose repository holds employer data: it never reaches a free model, opted in or not.</param>
public sealed class BestOfNTaskRunner(ITaskRunner inner, BestOfNOptions options, Func<ResolvedTask, bool> employerData, ILoadGovernor? governor = null) : ITaskRunner
{
    public const string AttemptSuffix = ".bon";

    public async Task<TaskOutcome> RunAsync(ResolvedTask task, IProgress<TaskUsage> progress, CancellationToken ct)
    {
        if (!task.BestOfN || task.VerifyOnly)
            return await inner.RunAsync(task, progress, ct);
        if (employerData(task))
            return await inner.RunAsync(task with { BestOfN = false }, progress, ct);

        var attempts = new ConcurrentDictionary<int, TaskOutcome>();
        TaskOutcome? escalated = null;
        var engine = new BestOfN(options, new Attempts(inner, task, attempts, null), new Attempts(inner, task, attempts, o => escalated = o), governor: governor);
        var record = await engine.RunAsync(task.Id, employerData: false, ct);

        if (record.Winner is { } winner && attempts.TryGetValue(winner, out var won))
        {
            var promoted = task with { BestOfN = false, AttemptModel = record.Attempts[winner].Model, From = new ContinuedFrom(won.RunId ?? "", won.Kept, null, won.Runner) };
            return await inner.RunAsync(promoted, progress, ct);
        }
        return escalated ?? throw new InvalidOperationException($"best-of-n for {task.Id} ended with no winner and no escalation");
    }

    /// <summary>One arm of <see cref="BestOfN"/>: the free arm runs verify-only siblings, the paid one (<paramref name="onEscalation"/> set) runs the task itself.</summary>
    private sealed class Attempts(ITaskRunner inner, ResolvedTask task, ConcurrentDictionary<int, TaskOutcome> seen, Action<TaskOutcome>? onEscalation) : IAttemptRunner
    {
        public async Task<AttemptResult> RunAsync(string taskId, int attempt, string model, CancellationToken ct)
        {
            var paid = onEscalation is not null;
            var sibling = paid
                ? task with { BestOfN = false, AttemptModel = model }
                : task with { Id = $"{task.Id}{AttemptSuffix}{attempt}", BestOfN = false, VerifyOnly = true, AttemptModel = model, DependsOn = null };
            var outcome = await inner.RunAsync(sibling, new Progress<TaskUsage>(), ct);
            if (paid)
                onEscalation!(outcome with { Id = task.Id });
            else
                seen[attempt] = outcome;
            var passed = outcome.State == TaskState.Completed && (paid || outcome.Kept is not null);
            return new AttemptResult(model, Free: !paid, passed, new TokenCounts(outcome.Tokens, 0, 0, 0, 0), passed ? null : outcome.Detail, outcome.Kept?.Branch ?? outcome.Branch);
        }
    }
}
