using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Driven;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Tests;

/// <summary>A child asking inside a parent whose width a sibling holds: it waits on the siblings alone, is told when the earliest lapses if nobody renews it, and a caller running inside the sibling asks under it.</summary>
public class ConsoleLeaseChildWaitTests
{
    private sealed class RoomyHost : IHostSource
    {
        public Task<HostSnapshot?> ReadAsync(CancellationToken ct) => Task.FromResult<HostSnapshot?>(new HostSnapshot(64000, 128000, null, null, 0.1, 4, State: "ok"));
    }

    private static Task<ConsoleRig> RigAsync() =>
        ConsoleRig.StartAsync(profile: root => Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"]) },
            services: _ => new(new DrivenFakes.FakeEngine(), new DrivenFakes.FakeEngine(), new DrivenFakes.FakeVolumes(_ => SessionStatus.Completed), _ => throw new NotSupportedException(), null,
                (_, _, _) => Task.FromResult(new DrivenCheckout("/srv/checkouts/repo", ConsoleRig.Commit, "https://github.com/o/r.git", "main")), new DrivenRunTests.NoEvidenceProblems(),
                name => $"value-of-{name}", Host: new RoomyHost()));

    private static async Task<(HttpStatusCode Status, JsonElement Body)> TakeAsync(ConsoleRig rig, object body)
    {
        var response = await rig.Owner.PostAsJsonAsync("/v1/admit/leases", body);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone());
    }

    private static async Task<string?> LeaseAsync(ConsoleRig rig, object body) =>
        (await TakeAsync(rig, body)).Body.GetProperty("lease_id").GetString();

    [Fact]
    public async Task A_child_refused_inside_a_full_parent_is_told_when_the_earliest_sibling_lapses_if_nobody_renews_it()
    {
        await using var rig = await RigAsync();
        var parent = await LeaseAsync(rig, new { @class = "heavy", width_cores = 4 });
        await TakeAsync(rig, new { @class = "build", width_cores = 4, parent_lease_id = parent, ttl_seconds = 90, holder = "middle" });

        var refused = await TakeAsync(rig, new { @class = "test", parent_lease_id = parent });

        Assert.False(refused.Body.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", refused.Body.GetProperty("limit").GetString());
        Assert.InRange(refused.Body.GetProperty("retry_after_seconds").GetInt32(), 85, 90);
        Assert.Contains("1 lease(s)", refused.Body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_caller_inside_the_sibling_asks_under_it_and_is_not_held_by_the_parent_that_is_full()
    {
        await using var rig = await RigAsync();
        var parent = await LeaseAsync(rig, new { @class = "heavy", width_cores = 4 });
        var middle = await LeaseAsync(rig, new { @class = "build", width_cores = 4, parent_lease_id = parent });

        var inside = await TakeAsync(rig, new { @class = "test", width_cores = 2, parent_lease_id = middle });

        Assert.Equal(HttpStatusCode.Created, inside.Status);
        Assert.Equal(2, inside.Body.GetProperty("granted_cores").GetInt32());
        Assert.Equal(middle, inside.Body.GetProperty("parent_lease_id").GetString());
        Assert.False(inside.Body.TryGetProperty("retry_after_seconds", out _));
    }

    [Fact]
    public async Task A_sibling_that_is_released_frees_the_width_at_once()
    {
        await using var rig = await RigAsync();
        var parent = await LeaseAsync(rig, new { @class = "heavy", width_cores = 2 });
        var middle = await LeaseAsync(rig, new { @class = "build", width_cores = 2, parent_lease_id = parent });
        Assert.False((await TakeAsync(rig, new { @class = "test", parent_lease_id = parent })).Body.GetProperty("admit").GetBoolean());

        await rig.Owner.DeleteAsync($"/v1/admit/leases/{middle}");
        var after = await TakeAsync(rig, new { @class = "test", parent_lease_id = parent });

        Assert.Equal(HttpStatusCode.Created, after.Status);
    }
}
