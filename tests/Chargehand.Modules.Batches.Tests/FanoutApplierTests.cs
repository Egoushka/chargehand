using Chargehand.Modules.Batches.Spikes;

namespace Chargehand.Modules.Batches.Tests;

/// <summary>Step 1 of the dynamic fan-out spike (docs/specs/2026-10-18-dynamic-fan-out-design.md): <see cref="FanoutApplier"/> is a pure-function prototype, tested without a model or a planning
/// run, the same way <see cref="Chargehand.Modules.Batches.Api.PlanApplier"/> is tested in <see cref="BatchPlannerTests"/>.</summary>
public class FanoutApplierTests
{
    private static FanoutPart Part(string goal = "do the work", string size = "M", params string[] paths) => new(goal, size, paths.Length == 0 ? ["src/default/**"] : paths);

    private static readonly HashSet<string> Files = new(StringComparer.Ordinal)
    {
        "src/Modules/Foo/A.cs", "src/Modules/Foo/B.cs", "src/Modules/Bar/C.cs", "src/Modules/Bar/D.cs", "src/Modules/Baz/E.cs", "docs/guide/x.md",
    };

    [Fact]
    public void Two_parts_with_non_overlapping_paths_both_keep_no_dependency()
    {
        var result = FanoutApplier.Apply([Part(paths: ["src/Modules/Foo/**"]), Part(paths: ["src/Modules/Bar/**"])], maxParts: 4, Files, budgetLeftUsd: 100, joinCapUsd: 1, tasksAlreadyInBatch: 0);

        Assert.Null(result.NotFannedOut);
        Assert.False(result.IsChain);
        Assert.Equal(2, result.Kept.Count);
        Assert.All(result.Kept, k => Assert.Empty(k.DependsOn));
        Assert.Empty(result.Dropped);
    }

    [Fact]
    public void A_part_whose_paths_overlap_an_earlier_part_depends_on_it_instead_of_running_parallel()
    {
        var result = FanoutApplier.Apply(
            [Part(paths: ["src/Modules/Foo/**"]), Part(paths: ["src/Modules/Foo/A.cs"]), Part(paths: ["src/Modules/Bar/**"])],
            maxParts: 4, Files, budgetLeftUsd: 100, joinCapUsd: 1, tasksAlreadyInBatch: 0);

        Assert.Null(result.NotFannedOut);
        Assert.False(result.IsChain);
        Assert.Equal(3, result.Kept.Count);
        Assert.Equal([0], result.Kept[1].DependsOn);
        Assert.Empty(result.Kept[0].DependsOn);
        Assert.Empty(result.Kept[2].DependsOn);
    }

    [Fact]
    public void Every_part_overlapping_the_one_before_it_falls_back_to_a_chain_not_a_fanout()
    {
        var result = FanoutApplier.Apply(
            [Part(paths: ["src/Modules/Foo/**"]), Part(paths: ["src/Modules/Foo/A.cs", "src/Modules/Bar/**"]), Part(paths: ["src/Modules/Bar/C.cs"])],
            maxParts: 4, Files, budgetLeftUsd: 100, joinCapUsd: 1, tasksAlreadyInBatch: 0);

        Assert.True(result.IsChain);
        Assert.Empty(result.Kept);
        Assert.Equal(["overlap", "overlap", "overlap"], result.Dropped.Select(d => d.Reason));
        Assert.NotNull(result.NotFannedOut);
    }

    [Fact]
    public void A_part_with_no_goal_or_no_paths_is_dropped_as_empty_before_the_count_check()
    {
        var result = FanoutApplier.Apply(
            [Part(), new FanoutPart("", "M", ["x"]), new FanoutPart("goal only, no paths", "M", [])],
            maxParts: 4, Files, budgetLeftUsd: 100, joinCapUsd: 1, tasksAlreadyInBatch: 0);

        Assert.Equal("needs 2 to 4 parts with a goal and paths each, has 1", result.NotFannedOut);
        Assert.Equal(["empty", "empty"], result.Dropped.Select(d => d.Reason));
    }

    [Fact]
    public void Fewer_than_two_or_more_than_max_parts_is_not_fanned_out()
    {
        var one = FanoutApplier.Apply([Part()], maxParts: 4, Files, 100, 1, 0);
        Assert.Contains("needs 2 to 4", one.NotFannedOut);

        var five = FanoutApplier.Apply([Part(), Part(), Part(), Part(), Part()], maxParts: 4, Files, 100, 1, 0);
        Assert.Contains("needs 2 to 4", five.NotFannedOut);
    }

    [Theory]
    [InlineData("S", "S", 100, 3)]
    [InlineData("L", "L", 100, 3)]
    public void Budget_keeps_every_part_when_the_batch_cap_has_room(string sizeA, string sizeB, decimal budget, decimal join)
    {
        var result = FanoutApplier.Apply([Part(size: sizeA, paths: ["src/Modules/Foo/**"]), Part(size: sizeB, paths: ["src/Modules/Bar/**"])], maxParts: 4, Files, budget, join, 0);

        Assert.Equal(2, result.Kept.Count);
        Assert.Null(result.NotFannedOut);
    }

    [Fact]
    public void Budget_drops_the_most_expensive_part_first_to_keep_the_largest_k_that_fits()
    {
        // Default caps: S=2, M=6, L=18. Three L parts (54) plus the join (2) do not fit 40; dropping the costliest leaves two L parts (36) plus the join (2) = 38 <= 40.
        var result = FanoutApplier.Apply(
            [Part(size: "L", paths: ["src/Modules/Foo/**"]), Part(size: "L", paths: ["src/Modules/Bar/**"]), Part(size: "L", paths: ["src/Modules/Baz/**"])],
            maxParts: 4, Files, budgetLeftUsd: 40, joinCapUsd: 2, tasksAlreadyInBatch: 0);

        Assert.Equal(2, result.Kept.Count);
        Assert.Equal(["budget"], result.Dropped.Select(d => d.Reason));
        Assert.Null(result.NotFannedOut);
    }

    [Fact]
    public void A_budget_too_small_for_two_parts_plus_the_join_runs_the_task_whole()
    {
        var result = FanoutApplier.Apply(
            [Part(size: "L", paths: ["src/Modules/Foo/**"]), Part(size: "L", paths: ["src/Modules/Bar/**"])],
            maxParts: 4, Files, budgetLeftUsd: 10, joinCapUsd: 1, tasksAlreadyInBatch: 0);

        Assert.Empty(result.Kept);
        Assert.Equal("the budget left does not fit 2 parts plus the join", result.NotFannedOut);
        Assert.Equal(["budget", "budget"], result.Dropped.Select(d => d.Reason));
    }

    [Fact]
    public void The_batch_stays_within_the_twenty_task_ceiling_when_other_tasks_already_fill_it()
    {
        // 17 other tasks + 3 parts + 1 join = 21, over the ceiling of 20: one part is dropped as "ceiling", leaving 17 + 2 + 1 = 20.
        var result = FanoutApplier.Apply(
            [Part(paths: ["src/Modules/Foo/**"]), Part(paths: ["src/Modules/Bar/**"]), Part(paths: ["src/Modules/Baz/**"])],
            maxParts: 4, Files, budgetLeftUsd: 100, joinCapUsd: 1, tasksAlreadyInBatch: 17);

        Assert.Equal(2, result.Kept.Count);
        Assert.Equal(["ceiling"], result.Dropped.Select(d => d.Reason));
        Assert.Null(result.NotFannedOut);
    }

    [Fact]
    public void No_room_at_all_for_two_parts_plus_the_join_runs_the_task_whole()
    {
        // 19 other tasks: only 0 room for parts plus the join (20 - 1 - 19 = 0), so the task runs whole.
        var result = FanoutApplier.Apply([Part(paths: ["src/Modules/Foo/**"]), Part(paths: ["src/Modules/Bar/**"])], maxParts: 4, Files, 100, 1, tasksAlreadyInBatch: 19);

        Assert.Empty(result.Kept);
        Assert.Contains("no room for 2 parts", result.NotFannedOut);
        Assert.Equal(["ceiling", "ceiling"], result.Dropped.Select(d => d.Reason));
    }
}
