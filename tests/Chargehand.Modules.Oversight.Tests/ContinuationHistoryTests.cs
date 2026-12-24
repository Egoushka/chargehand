using Chargehand.Modules.Oversight.Api;

namespace Chargehand.Modules.Oversight.Tests;

/// <summary>The continuation limit comes from what tasks that took continuations achieved, not from a constant. The records are synthetic; the fallback is what an empty history keeps.</summary>
public class ContinuationHistoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private const int Fallback = 2;
    private const int Ceiling = 5;
    private const int Window = 30;

    private static LearningRecord Task(int continuations, string outcome = LearningOutcome.Completed, int daysAgo = 1, bool bench = false, string stop = "completed") =>
        new("batch", $"task-{Guid.NewGuid():N}", "run", Now.AddDays(-daysAgo), "o/r", "M", "caller", new LearningBudget(null, new BudgetSource("none")),
            new LearningSpend(1m, false, 10, 5, 0, 0, 3, continuations), outcome, stop, null, [], false, Bench: bench);

    private static List<LearningRecord> Many(int count, int continuations, string outcome = LearningOutcome.Completed) => [.. Enumerable.Range(0, count).Select(_ => Task(continuations, outcome))];

    private static ContinuationChoice Choose(IReadOnlyList<LearningRecord> records) => ContinuationHistory.Choose(Fallback, Ceiling, "o/r", records, Now, Window, [Governor.CheckpointContext]);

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
    public void TasksTheLimitCutOff_DoNotLowerIt()
    {
        // Every task stopped by the context checkpoint at a limit of 1 used to prove the limit of 1 right, so no task ever got a second continuation again.
        var cutOff = Enumerable.Range(0, 11).Select(_ => Task(1, LearningOutcome.Partial, stop: Governor.CheckpointContext)).ToList();
        Assert.Equal(Fallback, Choose(cutOff).Limit);
        Assert.Equal(Fallback, Choose([.. cutOff, .. Many(2, 1)]).Limit);
    }

    [Fact]
    public void TasksCutOffAtTheFallback_DoNotRaiseTheLimitEither() =>
        Assert.Equal(Fallback, Choose([.. Many(2, 1), .. Enumerable.Range(0, 6).Select(_ => Task(2, LearningOutcome.Partial, stop: Governor.CheckpointContext))]).Limit);

    [Fact]
    public void FailuresBesideCutOffTasks_StillLowerTheLimit() =>
        Assert.Equal(1, Choose([.. Many(2, 1, LearningOutcome.Failed), Task(1, LearningOutcome.Partial, stop: Governor.CheckpointContext)]).Limit);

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
    public void DeepFailuresDoNotBlameTheShallowLevels()
    {
        // Level 1 and 2 each finished their tasks; only the tasks stopped at level 3 failed. Counting a task toward every level up to its own would call level 1 and 2 failing (8 wins to 6 losses at 2, but 8 to 6 at 1 too).
        var choice = Choose([.. Many(5, 1), .. Many(3, 2), .. Many(6, 3, LearningOutcome.Failed)]);
        Assert.Equal(2, choice.Limit);
    }

    [Fact]
    public void TheTasksOfThisRepositoryDecideWhenTheyShowContinuations()
    {
        var here = Many(3, 1).Concat(Many(3, 2)).ToList();
        var elsewhere = Many(8, 1, LearningOutcome.Failed).Select(r => r with { Repository = "x/y" }).ToList();
        Assert.Equal(3, Choose([.. here, .. elsewhere]).Limit);
        Assert.Equal(1, Choose([.. elsewhere, Task(1) with { Repository = "x/y" }]).Limit);
    }

    [Fact]
    public void WithNoContinuationsInThisRepository_AllRepositoriesDecide() =>
        Assert.Equal(3, Choose([.. Many(4, 0), .. Many(3, 1).Concat(Many(3, 2)).Select(r => r with { Repository = "x/y" })]).Limit);

    [Fact]
    public void ReportsHowManyTasksItUsed() => Assert.Equal(6, Choose([.. Many(3, 1), .. Many(3, 2)]).Tasks);
}
