namespace Chargehand.Modules.Oversight.Api;

/// <summary>The continuation limit and the number of finished tasks it came from; <paramref name="Tasks"/> is null when the limit is the fallback.</summary>
public sealed record ContinuationChoice(int Limit, int? Tasks);

/// <summary>How many continuations a task may take, from what tasks that took them achieved (ADR 0044; the pattern of <see cref="BudgetHistory"/>). Pure: the records and the time are passed in.
/// <para>Of the finished tasks in the window (benchmark runs and tasks that asked a question left out; this repository's when they took continuations, else all), a continuation level k is judged only by the tasks
/// that ended at exactly k, so a deeper failure does not blame a shallower level: it pays when at least one of them completed and no more stopped there (a partial draft counts as not paid). From level 1 up, the limit is the last level that paid; when the next level has no task yet, it is one deeper than that, so the evidence for
/// it can come, and at least the fallback. A history that shows level 1 failing lowers the limit to 1, not 0: with none, no record could ever show it paying again.
/// A task that stopped for lack of room (<c>cutOff</c>) says only that its limit was too low for it, so it judges no level: counted as a failure, it kept a limit of 1 in place for good.
/// Records with no continuation at all say nothing, and the fallback stays. The count includes continuations that were a move to another pool after a refusal: a known noise.</para></summary>
public static class ContinuationHistory
{
    /// <summary>The most a continuation limit may be: the range the profile accepts.</summary>
    public const int Ceiling = 5;

    public static ContinuationChoice Choose(int fallback, int ceiling, string repository, IReadOnlyList<LearningRecord> records, DateTimeOffset now, int windowDays, IReadOnlyCollection<string> cutOff)
    {
        var since = now.AddDays(-windowDays);
        var all = records.Where(r => !r.Bench && r.At >= since && r.Outcome is LearningOutcome.Completed or LearningOutcome.Partial or LearningOutcome.Failed).ToList();
        var here = all.Where(r => r.Repository == repository).ToList();
        var tasks = here.Any(r => r.Spend.Continuations > 0) ? here : all;
        if (!tasks.Any(r => r.Spend.Continuations > 0))
            return new ContinuationChoice(fallback, null);
        var paid = 0;
        for (var k = 1; k <= ceiling; k++)
        {
            var ended = tasks.Where(r => r.Spend.Continuations == k && (r.Completed || r.StopReason is null || !cutOff.Contains(r.StopReason))).ToList();
            var won = ended.Count(r => r.Completed);
            if (ended.Count == 0)
                return new ContinuationChoice(Math.Max(fallback, paid + 1), tasks.Count);
            if (won == 0 || won < ended.Count - won)
                return new ContinuationChoice(Math.Max(paid, Math.Min(1, fallback)), tasks.Count);
            paid = k;
        }
        return new ContinuationChoice(ceiling, tasks.Count);
    }
}
