using System.Text.Json;
using Chargehand.Automation;
using Chargehand.Contracts;

namespace Chargehand.Tests;

/// <summary>ADR 0102: an inbox or planned board item that has a work kind, a check and a repository is claimed, runs as a driven batch, and ends in a post with the pull request and the review state. The board, the starter, the run log and the clock are fakes.</summary>
public class BoardIntakeTests
{
    private static bool Valid(RunRequest request) => ContractSchemas.Validate(ContractSchemas.Request, JsonSerializer.SerializeToElement(request, ContractJson.Options)).Count == 0;

    [Fact]
    public async Task An_inbox_item_with_a_check_is_claimed_and_starts_one_task_with_its_checks_as_acceptance()
    {
        using var rig = new BoardRig();
        rig.Item("b-1");
        await rig.Poll();

        Assert.Equal(["b-1"], rig.Board.Claims);
        var request = Assert.Single(rig.Starter.Started);
        Assert.True(Valid(request));
        Assert.Equal(("driven", new RepositoryRef("/srv/ws/personal/repo", rig.Heads.Commit)), (request.Context.Preset, request.Context.Repository));
        var task = Assert.Single(request.Driven!.Tasks);
        Assert.Equal(("board-b-1", "M"), (task.Id, task.Size));
        Assert.Equal("Add a retry\n\nThe client gives up on the first error.\n\nBoard item: b-1", task.Goal);
        Assert.Equal(["dotnet test"], task.Acceptance!.Select(a => a.Command));
        Assert.Contains(rig.Board.Posts, p => p.Text.Contains("started run run-1"));
    }

    [Fact]
    public async Task Items_without_a_check_a_work_kind_or_an_allowed_repository_are_left_alone()
    {
        using var rig = new BoardRig();
        rig.Item("b-nocheck", checks: false);
        rig.Item("b-nowork", work: null);
        rig.Item("b-employer", paths: ["work/repo/**"]);
        rig.Item("b-nopath", paths: []);
        rig.Item("b-active", state: "active");
        await rig.Poll();

        Assert.Empty(rig.Board.Claims);
        Assert.Empty(rig.Starter.Started);
    }

    [Fact]
    public async Task The_checkout_is_the_mapped_one_else_the_nested_one_else_the_flat_one_and_an_absent_one_is_skipped()
    {
        using var rig = new BoardRig(BoardRig.Defaults() with { Repositories = new Dictionary<string, string> { ["orchestrator"] = "/srv/repos/chargehand" } });
        rig.Present.UnionWith(["/srv/repos/chargehand", "/srv/ws/flat"]);
        rig.Item("b-map", paths: ["personal/orchestrator/**"], updated: 1);
        rig.Item("b-flat", paths: ["personal/flat/**"], updated: 2);
        rig.Item("b-gone", paths: ["personal/gone/**"], updated: 3);
        for (var i = 0; i < 3; i++)
            await rig.Poll();

        Assert.Equal(["b-map", "b-flat"], rig.Board.Claims);
        Assert.Equal(["/srv/repos/chargehand", "/srv/ws/flat"], rig.Starter.Started.Select(r => r.Context.Repository!.Path));
    }

    [Fact]
    public async Task Planned_items_are_read_as_well_and_one_item_is_taken_per_poll()
    {
        using var rig = new BoardRig();
        rig.Item("b-1", "planned", updated: 1);
        rig.Item("b-2", "inbox", updated: 2);
        await rig.Poll();
        Assert.Equal(["b-1"], rig.Board.Claims);
        await rig.Poll();
        Assert.Equal(["b-1", "b-2"], rig.Board.Claims);
    }

    [Fact]
    public async Task A_finished_pull_request_is_posted_and_the_item_moves_to_review()
    {
        using var rig = new BoardRig();
        rig.Item("b-1");
        await rig.Poll();
        rig.Log.End("run-1", BoardRig.Pr("b-1"));
        await rig.Poll();

        Assert.Contains(rig.Board.Posts, p => p.Text.Contains("pull/9"));
        Assert.Equal(["b-1"], rig.Board.Reviews);
    }

    [Fact]
    public async Task A_batch_that_ends_without_a_pull_request_is_posted_and_the_item_stays_active()
    {
        using var rig = new BoardRig();
        rig.Item("b-1");
        await rig.Poll();
        rig.Log.End("run-1", new Chargehand.Modules.Tasks.Api.TaskOutcome("board-b-1", Chargehand.Modules.Tasks.Api.TaskState.Failed, null, "checks failed"));
        await rig.Poll();

        Assert.Contains(rig.Board.Posts, p => p.Text.Contains("without a finished pull request"));
        Assert.Empty(rig.Board.Reviews);
    }

    [Fact]
    public async Task A_load_that_cannot_be_read_takes_no_item()
    {
        using var rig = new BoardRig(BoardRig.Defaults(concurrent: 1));
        rig.Item("b-1", updated: 1);
        rig.Load = null;
        await rig.Poll();
        Assert.Empty(rig.Board.Claims);

        rig.Load = 0.1;
        await rig.Poll();
        await rig.Poll();
        Assert.Equal(["b-1"], rig.Board.Claims);
    }

    [Fact]
    public async Task Load_above_the_cap_or_a_full_concurrent_cap_takes_no_item()
    {
        using var rig = new BoardRig(BoardRig.Defaults(concurrent: 1));
        rig.Item("b-1", updated: 1);
        rig.Item("b-2", updated: 2);
        rig.Load = 0.9;
        await rig.Poll();
        Assert.Empty(rig.Board.Claims);

        rig.Load = 0.1;
        await rig.Poll();
        await rig.Poll();
        Assert.Equal(["b-1"], rig.Board.Claims);
    }

    [Fact]
    public async Task The_hourly_brake_stops_new_claims()
    {
        using var rig = new BoardRig(BoardRig.Defaults(concurrent: 5, perHour: 1));
        rig.Item("b-1", updated: 1);
        rig.Item("b-2", updated: 2);
        await rig.Poll();
        await rig.Poll();
        Assert.Equal(["b-1"], rig.Board.Claims);
    }

    [Fact]
    public async Task A_refused_claim_starts_nothing_and_is_tried_again_at_the_next_poll()
    {
        using var rig = new BoardRig();
        rig.Item("b-1");
        rig.Board.ClaimConflict = true;
        await rig.Poll();
        Assert.Empty(rig.Starter.Started);

        rig.Board.ClaimConflict = false;
        await rig.Poll();
        Assert.Single(rig.Starter.Started);
    }

    [Fact]
    public async Task A_claimed_item_whose_batch_did_not_start_is_started_at_the_next_poll_without_a_second_claim()
    {
        using var rig = new BoardRig();
        rig.Item("b-1");
        rig.Starter.Refuse = "no room";
        await rig.Poll();
        Assert.Empty(rig.Starter.Started);

        rig.Starter.Refuse = null;
        await rig.Poll();
        Assert.Single(rig.Starter.Started);
        Assert.Equal(["b-1"], rig.Board.Claims);
    }

    [Fact]
    public async Task An_item_is_started_once_across_a_restart()
    {
        using var rig = new BoardRig();
        rig.Item("b-1");
        await rig.Poll();
        rig.Restart();
        // Back in the inbox with the same update time, as when the claim did not stick.
        rig.Item("b-1", updated: 1000);
        await rig.Poll();

        Assert.Single(rig.Starter.Started);
    }
}
