using Chargehand.Modules.Oversight.Api;

namespace Chargehand.Modules.Oversight.Tests;

/// <summary>The continuation limit comes from what tasks that took continuations achieved, not from a constant. The records are synthetic; the fallback is what an empty history keeps.</summary>
public class ContinuationHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const int Fallback = 2;
    private const int Ceiling = 5;
    private const int Window = 30;

    private static LearningRecord Task(int continuations, string outcome = LearningOutcome.Completed, int daysAgo = 1, bool bench = false) =>
        new("batch", $"task-{Guid.NewGuid():N}", "run", Now.AddDays(-daysAgo), "o/r", "M", "caller", new LearningBudget(null, new BudgetSource("none")),
            new LearningSpend(1m, false, 10, 5, 0, 0, 3, continuations), outcome, "completed", null, [], false, Bench: bench);

    private static List<LearningRecord> Many(int count, int continuations, string outcome = LearningOutcome.Completed) => [.. Enumerable.Range(0, count).Select(_ => Task(continuations, outcome))];

    private static ContinuationChoice Choose(IReadOnlyList<LearningRecord> records) => ContinuationHistory.Choose(Fallback, Ceiling, records, Now, Window);

    [Fact]
    public void NoRecords_KeepTheFallback()
    {
        var choice = Choose([]);
        Assert.Equal(2, choice.Limit);
        Assert.Null(choice.Tasks);
    }

    [Fact]
    public void TasksThatNeededNoContinuation_KeepTheFallback() => Assert.Equal(Fallback, Choose(Many(6, 0)).Limit);

    [Fact]
    public void ContinuationsThatPaidOff_ProbeOneDeeper() => Assert.Equal(3, Choose([.. Many(3, 1), .. Many(3, 2)]).Limit);

    [Fact]
    public void ContinuationsThatMostlyFailed_LowerTheLimit()
    {
        var failing = Choose([.. Many(4, 1, LearningOutcome.Failed), .. Many(3, 2, LearningOutcome.Failed), .. Many(1, 1)]);
        Assert.Equal(1, failing.Limit);
        Assert.NotEqual(Choose([.. Many(3, 1), .. Many(3, 2)]).Limit, failing.Limit);
    }

    [Fact]
    public void ASecondContinuationThatNeverPaid_StopsAtTheFirst() =>
        Assert.Equal(1, Choose([.. Many(3, 1), .. Many(3, 2, LearningOutcome.Partial)]).Limit);

    [Fact]
    public void ASingleFailure_DoesNotSwitchContinuationsOff() => Assert.Equal(1, Choose([Task(1, LearningOutcome.Failed)]).Limit);

    [Fact]
    public void ProbingNeverPassesTheCeiling() => Assert.Equal(Ceiling, Choose([.. Many(2, 1), .. Many(2, 2), .. Many(2, 3), .. Many(2, 4), .. Many(2, 5)]).Limit);

    [Fact]
    public void BenchRunsAndQuestionsAndOldRecords_AreLeftOut()
    {
        var noise = new List<LearningRecord> { Task(3, bench: true), Task(3, LearningOutcome.NeedsInput), Task(3, daysAgo: Window + 1), Task(3, LearningOutcome.Failed, bench: true) };
        Assert.Equal(Fallback, Choose(noise).Limit);
    }

    [Fact]
    public void TheWindowEdge_IsInside() => Assert.Equal(3, Choose([Task(1, daysAgo: Window), Task(2, daysAgo: Window)]).Limit);

    [Fact]
    public void ReportsHowManyTasksItUsed() => Assert.Equal(6, Choose([.. Many(3, 1), .. Many(3, 2)]).Tasks);
}
