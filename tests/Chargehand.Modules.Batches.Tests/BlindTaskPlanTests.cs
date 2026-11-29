using Chargehand.Modules.Batches.Api;
using Chargehand.Modules.Tasks.Api;

namespace Chargehand.Modules.Batches.Tests;

/// <summary>docs/specs/2026-11-11-blind-tests.md, design point 1: <c>PlanApplier</c> adds a sibling <c>&lt;id&gt;.blind</c> task with no <c>depends_on</c> for a batch that opted in
/// (<c>driven.blind_tests</c>), and nothing for one that did not.</summary>
public class BlindTaskPlanTests
{
    private static ResolvedTask Item(string id, string[]? dependsOn = null) => new(id, null, $"goal of {id}", DependsOn: dependsOn);

    private static PlanProposal Proposal(params string[] ids) => new([.. ids.Select(id => new ProposedTask(id, null, null, null))], [], null, "run-plan-1");

    [Fact]
    public void An_opted_in_batch_gets_one_sibling_task_per_task_with_no_depends_on()
    {
        var (tasks, plan) = PlanApplier.Apply([Item("a"), Item("b", dependsOn: ["a"])], Proposal("a", "b"), "request", blindTests: true);

        Assert.Equal(["a", "a.blind", "b", "b.blind"], tasks.Select(t => t.Id));
        Assert.Null(tasks.Single(t => t.Id == "a.blind").DependsOn);
        Assert.Null(tasks.Single(t => t.Id == "b.blind").DependsOn);
        Assert.Equal(["a", "a.blind", "b", "b.blind"], plan.Tasks.Select(t => t.Id));
    }

    [Fact]
    public void A_batch_that_did_not_opt_in_gets_no_blind_task()
    {
        var (tasks, _) = PlanApplier.Apply([Item("a"), Item("b", dependsOn: ["a"])], Proposal("a", "b"), "request");

        Assert.Equal(["a", "b"], tasks.Select(t => t.Id));
    }
}
