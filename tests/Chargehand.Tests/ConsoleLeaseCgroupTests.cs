using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Driven;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Tests;

/// <summary><c>POST /v1/admit/leases</c> with the caller's own cgroup reading: the box shows room while the container is at its ceiling, so the lease is refused on the container's bound (<c>bound</c> cgroup)
/// and the bound is derived from the request, the reserve and what its earlier leases still have to grow into.</summary>
public class ConsoleLeaseCgroupTests
{
    private const long Gib = 1024L * 1024 * 1024;
    private const int ReserveMb = 1024;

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

    private static object Ask(int requestMb, long usedBytes, long maxBytes = 8 * Gib) =>
        new { @class = "build", request_mb = requestMb, cgroup = new { used_bytes = usedBytes, max_bytes = maxBytes } };

    [Fact]
    public async Task A_lease_with_room_in_the_cgroup_is_taken_and_the_answer_shows_the_room_left_before_it()
    {
        await using var rig = await RigAsync();

        var taken = await TakeAsync(rig, Ask(1000, 2 * Gib));

        Assert.Equal(HttpStatusCode.Created, taken.Status);
        Assert.Equal(8 * 1024 - 2 * 1024 - ReserveMb, taken.Body.GetProperty("cgroup_room_mb").GetInt64());
        Assert.False(taken.Body.TryGetProperty("bound", out _));
    }

    [Fact]
    public async Task A_container_at_its_ceiling_is_refused_on_the_cgroup_bound_while_the_box_still_has_room()
    {
        await using var rig = await RigAsync();

        var refused = await TakeAsync(rig, Ask(1000, 7 * Gib + Gib / 2));

        Assert.Equal(HttpStatusCode.OK, refused.Status);
        Assert.False(refused.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(("memory", "cgroup"), (refused.Body.GetProperty("limit").GetString(), refused.Body.GetProperty("bound").GetString()));
        Assert.Contains("1000 MiB asked", refused.Body.GetProperty("detail").GetString());
        Assert.True(refused.Body.GetProperty("host").GetProperty("free_after_reserve_mb").GetInt64() > 1000);
    }

    [Fact]
    public async Task The_bound_moves_with_the_request_and_is_not_a_share_of_the_maximum()
    {
        await using var rig = await RigAsync();
        var used = 6 * Gib;
        var left = 8 * 1024 - 6 * 1024 - ReserveMb;

        var fits = await TakeAsync(rig, Ask(left, used));
        var over = await TakeAsync(rig, Ask(left + 1, used));
        var small = await TakeAsync(rig, Ask(100, 7 * Gib));

        Assert.Equal(HttpStatusCode.Created, fits.Status);
        Assert.Equal("cgroup", over.Body.GetProperty("bound").GetString());
        Assert.Equal("cgroup", small.Body.GetProperty("bound").GetString());
    }

    [Fact]
    public async Task Leases_taken_against_the_cgroup_count_for_the_next_ask_until_their_memory_is_in_use()
    {
        await using var rig = await RigAsync();

        var first = await TakeAsync(rig, Ask(3000, Gib));
        var second = await TakeAsync(rig, Ask(3000, Gib));
        var third = await TakeAsync(rig, Ask(3000, Gib));

        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal(HttpStatusCode.Created, second.Status);
        Assert.False(third.Body.GetProperty("admit").GetBoolean());
        Assert.Equal("cgroup", third.Body.GetProperty("bound").GetString());
        Assert.Equal(7 * 1024 - ReserveMb - 6000, third.Body.GetProperty("cgroup_room_mb").GetInt64());
    }

    [Fact]
    public async Task A_request_the_box_cannot_hold_is_refused_on_the_host_bound_and_a_call_without_a_reading_is_unchanged()
    {
        await using var rig = await RigAsync();

        var host = await TakeAsync(rig, Ask(70000, Gib, 512 * Gib));
        var plain = await TakeAsync(rig, new { @class = "build", request_mb = 1000 });

        Assert.Equal(("memory", "host"), (host.Body.GetProperty("limit").GetString(), host.Body.GetProperty("bound").GetString()));
        Assert.Equal(HttpStatusCode.Created, plain.Status);
        Assert.False(plain.Body.TryGetProperty("cgroup_room_mb", out _));
    }

    [Fact]
    public async Task A_malformed_cgroup_reading_is_a_bad_request()
    {
        await using var rig = await RigAsync();

        var zero = await TakeAsync(rig, Ask(100, Gib, 0));
        var negative = await TakeAsync(rig, Ask(100, -1));
        var text = await TakeAsync(rig, new { @class = "build", cgroup = "full" });
        var half = await TakeAsync(rig, new { @class = "build", cgroup = new { used_bytes = Gib } });

        Assert.All(new[] { zero, negative, text, half }, r => Assert.Equal(HttpStatusCode.BadRequest, r.Status));
    }
}
