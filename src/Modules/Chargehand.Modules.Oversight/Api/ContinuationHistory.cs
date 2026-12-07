namespace Chargehand.Modules.Oversight.Api;

/// <summary>The continuation limit and the number of finished tasks it came from; <paramref name="Tasks"/> is null when the limit is the fallback.</summary>
public sealed record ContinuationChoice(int Limit, int? Tasks);

/// <summary>How many continuations a task may take, from what tasks that took them achieved (ADR 0044; the pattern of <see cref="BudgetHistory"/>). Pure: the records and the time are passed in.
/// <para>Of the finished tasks in the window (benchmark runs and tasks that asked a question left out), a continuation level k pays when at least one task that reached it completed and no more reached it
/// without completing (a partial draft counts as not paid). From level 1 up, the limit is the last level that paid; when the next level has no task yet, it is one deeper than that, so the evidence for
/// it can come, but never below the fallback once the fallback has paid. A history that shows level 1 failing lowers the limit to 1, not 0: with none, no record could ever show it paying again.
/// Records with no continuation at all say nothing, and the fallback stays. The count includes continuations that were a move to another pool after a refusal: a known noise.</para></summary>
public static class ContinuationHistory
{
    /// <summary>The most a continuation limit may be: the range the profile accepts.</summary>
    public const int Ceiling = 5;

    public static ContinuationChoice Choose(int fallback, int ceiling, IReadOnlyList<LearningRecord> records, DateTimeOffset now, int windowDays)
    {
        var since = now.AddDays(-windowDays);
        var tasks = records.Where(r => !r.Bench && r.At >= since && r.Outcome is LearningOutcome.Completed or LearningOutcome.Partial or LearningOutcome.Failed).ToList();
        if (!tasks.Any(r => r.Spend.Continuations > 0))
            return new ContinuationChoice(fallback, null);
        var paid = 0;
        for (var k = 1; k <= ceiling; k++)
        {
            var reached = tasks.Where(r => r.Spend.Continuations >= k).ToList();
            var won = reached.Count(r => r.Completed);
            if (reached.Count == 0)
                return new ContinuationChoice(Math.Max(fallback, Math.Min(paid + 1, ceiling)), tasks.Count);
            if (won == 0 || won < reached.Count - won)
                return new ContinuationChoice(Math.Max(paid, Math.Min(1, fallback)), tasks.Count);
            paid = k;
        }
        return new ContinuationChoice(ceiling, tasks.Count);
    }
}
