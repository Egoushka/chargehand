using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Driven;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Tests;

/// <summary><c>GET /v1/admit?cgroup_used=&amp;cgroup_max=</c> answers the caller's own container bound without taking a lease, and a lease taken inside a parent asks the container the same question.</summary>
public class ConsoleAdmitCgroupPeekTests
{
    private const long Gib = 1024L * 1024 * 1024;
    private const int ReserveMb = 1024;

    private sealed class RoomyHost(long? sliceFreeMb) : IHostSource
    {
        public Task<HostSnapshot?> ReadAsync(CancellationToken ct) => Task.FromResult<HostSnapshot?>(new HostSnapshot(64000, 128000, null, null, 0.1, 4, State: "ok", SliceFreeMb: sliceFreeMb));
    }

    private static Task<ConsoleRig> RigAsync(long? sliceFreeMb = null) =>
        ConsoleRig.StartAsync(profile: root => Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"]) },
            services: _ => new(new DrivenFakes.FakeEngine(), new DrivenFakes.FakeEngine(), new DrivenFakes.FakeVolumes(_ => SessionStatus.Completed), _ => throw new NotSupportedException(), null,
                (_, _, _) => Task.FromResult(new DrivenCheckout("/srv/checkouts/repo", ConsoleRig.Commit, "https://github.com/o/r.git", "main")), new DrivenRunTests.NoEvidenceProblems(),
                name => $"value-of-{name}", Host: new RoomyHost(sliceFreeMb)));

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Get(ConsoleRig rig, string query)
    {
        var response = await rig.Owner.GetAsync("/v1/admit" + query);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone());
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Take(ConsoleRig rig, object body)
    {
        var response = await rig.Owner.PostAsJsonAsync("/v1/admit/leases", body);
        return (response.StatusCode, JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone());
    }

    [Fact]
    public async Task A_full_walled_slice_refuses_no_lease_because_a_lease_runs_outside_it()
    {
        await using var rig = await RigAsync(sliceFreeMb: 0);

        Assert.True((await Get(rig, "?mem=1610612736")).Body.GetProperty("admit").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, (await Take(rig, new { @class = "build", request_mb = 1000 })).Status);
    }

    [Fact]
    public async Task A_peek_with_a_reading_shows_the_room_and_takes_no_lease()
    {
        await using var rig = await RigAsync();

        var room = await Get(rig, $"?cgroup_used={2 * Gib}&cgroup_max={8 * Gib}&mem={1000L * 1024 * 1024}");

        Assert.Equal(HttpStatusCode.OK, room.Status);
        Assert.True(room.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(8 * 1024 - 2 * 1024 - ReserveMb, room.Body.GetProperty("cgroup_room_mb").GetInt64());
        Assert.False(room.Body.TryGetProperty("bound", out _));
        Assert.False(room.Body.TryGetProperty("lease_id", out _));
        Assert.False(room.Body.TryGetProperty("granted_cores", out _));
        Assert.Equal(0, (await Get(rig, "")).Body.GetProperty("leases").GetInt32());
    }

    [Fact]
    public async Task A_peek_at_a_full_container_is_refused_on_the_cgroup_bound_while_the_box_has_room()
    {
        await using var rig = await RigAsync();

        var full = await Get(rig, $"?cgroup_used={7 * Gib + Gib / 2}&cgroup_max={8 * Gib}&mem={1000L * 1024 * 1024}");

        Assert.False(full.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(("memory", "cgroup"), (full.Body.GetProperty("limit").GetString(), full.Body.GetProperty("bound").GetString()));
    }

    [Fact]
    public async Task A_peek_counts_the_memory_its_leases_have_yet_to_grow_into_and_a_bad_reading_is_a_bad_request()
    {
        await using var rig = await RigAsync();
        await Take(rig, new { @class = "build", request_mb = 3000, cgroup = new { used_bytes = Gib, max_bytes = 8 * Gib } });

        var after = await Get(rig, $"?cgroup_used={Gib}&cgroup_max={8 * Gib}");

        Assert.Equal(7 * 1024 - ReserveMb - 3000, after.Body.GetProperty("cgroup_room_mb").GetInt64());
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(rig, $"?cgroup_used={Gib}")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(rig, "?cgroup_used=x&cgroup_max=1")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Get(rig, "?cgroup_used=1&cgroup_max=0")).Status);
        Assert.False((await Get(rig, "")).Body.TryGetProperty("cgroup_room_mb", out _));
    }

    [Fact]
    public async Task A_child_lease_inside_a_parent_is_refused_on_the_cgroup_bound_and_taken_with_the_room_shown_otherwise()
    {
        await using var rig = await RigAsync();
        var parent = (await Take(rig, new { @class = "heavy", width_cores = 4 })).Body.GetProperty("lease_id").GetString();

        var over = await Take(rig, new { @class = "build", width_cores = 1, request_mb = 1000, parent_lease_id = parent, cgroup = new { used_bytes = 7 * Gib + Gib / 2, max_bytes = 8 * Gib } });
        var fits = await Take(rig, new { @class = "build", width_cores = 1, request_mb = 1000, parent_lease_id = parent, cgroup = new { used_bytes = 2 * Gib, max_bytes = 8 * Gib } });
        var plain = await Take(rig, new { @class = "build", width_cores = 1, parent_lease_id = parent });
        var bad = await Take(rig, new { @class = "build", parent_lease_id = parent, cgroup = "full" });

        Assert.False(over.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(("memory", "cgroup"), (over.Body.GetProperty("limit").GetString(), over.Body.GetProperty("bound").GetString()));
        Assert.Equal(HttpStatusCode.Created, fits.Status);
        Assert.Equal(8 * 1024 - 2 * 1024 - ReserveMb, fits.Body.GetProperty("cgroup_room_mb").GetInt64());
        Assert.Equal("parent", plain.Body.GetProperty("room_from").GetString());
        Assert.False(plain.Body.TryGetProperty("bound", out _));
        Assert.False(plain.Body.TryGetProperty("cgroup_room_mb", out _));
        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
    }
}
