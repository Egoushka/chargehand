using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Driven;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Tests;

/// <summary><c>POST /v1/admit/leases</c> v2: room from measured CPU time (work with no lease counts), a lease counted only for the part the CPU window cannot show yet, and a lease taken inside another.</summary>
public class ConsoleLeaseRoomTests
{
    private const int Cores = 4;
    private const long Window = 10 * Cores * 100;

    /// <summary>A host whose CPU counters the test moves: <c>Idle</c> ticks out of <c>Total</c> so far.</summary>
    private sealed class MovingHost : IHostSource
    {
        public long Free { get; set; } = 1000;

        public long Total { get; set; } = 2000;

        public Task<HostSnapshot?> ReadAsync(CancellationToken ct) =>
            Task.FromResult<HostSnapshot?>(new HostSnapshot(64000, 128000, null, null, 0.1, Cores, State: "ok", Cpu: new CpuTicks(Free, Total, Cores)));

        /// <summary>Ten seconds go by in which <paramref name="idleCores"/> of the four cores were idle.</summary>
        public void Pass(double idleCores)
        {
            Free += (long)(idleCores * 10 * 100);
            Total += Window;
        }
    }

    private static async Task<ConsoleRig> RigAsync(MovingHost host)
    {
        var rig = await ConsoleRig.StartAsync(profile: root => Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"]) },
            services: _ => new(new DrivenFakes.FakeEngine(), new DrivenFakes.FakeEngine(), new DrivenFakes.FakeVolumes(_ => SessionStatus.Completed), _ => throw new NotSupportedException(), null,
                (_, _, _) => Task.FromResult(new DrivenCheckout("/srv/checkouts/repo", ConsoleRig.Commit, "https://github.com/o/r.git", "main")), new DrivenRunTests.NoEvidenceProblems(),
                name => $"value-of-{name}", Host: host));
        // The first look at a box has no earlier sample and settles; take it before the test moves the counters.
        await ConsoleRig.Get(rig.Owner, "/v1/admit");
        return rig;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> TakeAsync(ConsoleRig rig, object body)
    {
        var response = await rig.Owner.PostAsJsonAsync("/v1/admit/leases", body);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task Work_that_holds_no_lease_takes_its_cores_out_of_the_room()
    {
        var host = new MovingHost();
        await using var rig = await RigAsync(host);
        host.Pass(idleCores: 1);

        var peek = await ConsoleRig.Get(rig.Owner, "/v1/admit");
        var first = await TakeAsync(rig, new { @class = "build", width_cores = 2, min_cores = 1 });
        var second = await TakeAsync(rig, new { @class = "build", min_cores = 1 });

        Assert.Equal("measured", peek.GetProperty("room_from").GetString());
        Assert.Equal(1, peek.GetProperty("room_cores").GetInt32());
        Assert.Equal(1.0, peek.GetProperty("free_cores").GetDouble(), 2);
        Assert.Equal(10.0, peek.GetProperty("window_seconds").GetDouble(), 1);
        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal(1, first.Body.GetProperty("granted_cores").GetInt32());
        Assert.False(second.Body.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", second.Body.GetProperty("limit").GetString());
        Assert.Contains("idle over", second.Body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task A_lease_holds_its_cores_only_until_the_cpu_window_has_passed_over_it()
    {
        var host = new MovingHost();
        await using var rig = await RigAsync(host);
        host.Pass(idleCores: 4);

        var wide = await TakeAsync(rig, new { @class = "heavy", width_cores = 4 });
        var at0 = await TakeAsync(rig, new { @class = "heavy" });
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        var at5 = await ConsoleRig.Get(rig.Owner, "/v1/admit");
        rig.Clock.Advance(TimeSpan.FromSeconds(5));
        var at10 = await ConsoleRig.Get(rig.Owner, "/v1/admit");

        Assert.Equal(4, wide.Body.GetProperty("granted_cores").GetInt32());
        Assert.False(at0.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(0, at0.Body.GetProperty("room_cores").GetInt32());
        Assert.Equal(4.0, at0.Body.GetProperty("unseen_cores").GetDouble(), 2);
        Assert.Equal(2, at5.GetProperty("room_cores").GetInt32());
        Assert.Equal(2.0, at5.GetProperty("unseen_cores").GetDouble(), 2);
        Assert.Equal(4, at10.GetProperty("room_cores").GetInt32());
        Assert.Equal(0.0, at10.GetProperty("unseen_cores").GetDouble(), 2);
    }

    [Fact]
    public async Task Counters_that_go_back_do_not_make_room_out_of_nothing()
    {
        var host = new MovingHost();
        await using var rig = await RigAsync(host);
        host.Pass(idleCores: 4);
        await ConsoleRig.Get(rig.Owner, "/v1/admit");
        (host.Free, host.Total) = (10, 20);

        var peek = await ConsoleRig.Get(rig.Owner, "/v1/admit");

        Assert.Equal("leases", peek.GetProperty("room_from").GetString());
        Assert.Equal(Cores, peek.GetProperty("room_cores").GetInt32());
    }

    [Fact]
    public async Task A_lease_taken_inside_another_is_not_counted_against_the_box_but_against_its_parent()
    {
        var host = new MovingHost();
        await using var rig = await RigAsync(host);
        host.Pass(idleCores: 4);
        var parent = (await TakeAsync(rig, new { @class = "heavy", width_cores = 4, holder = "ship" })).Body.GetProperty("lease_id").GetString();

        var children = new List<(HttpStatusCode Status, JsonElement Body)>();
        for (var i = 0; i < 5; i++)
            children.Add(await TakeAsync(rig, new { @class = "test", parent_lease_id = parent }));
        var wide = await TakeAsync(rig, new { @class = "test", width_cores = 3, parent_lease_id = parent });
        var peek = await ConsoleRig.Get(rig.Owner, "/v1/admit");
        var listed = (await ConsoleRig.Get(rig.Owner, "/v1/admit/leases")).GetProperty("leases").EnumerateArray().ToList();

        Assert.All(children.Take(4), c =>
        {
            Assert.Equal(HttpStatusCode.Created, c.Status);
            Assert.Equal(1, c.Body.GetProperty("granted_cores").GetInt32());
            Assert.Equal(parent, c.Body.GetProperty("parent_lease_id").GetString());
        });
        Assert.False(children[4].Body.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", children[4].Body.GetProperty("limit").GetString());
        Assert.Equal(0, children[4].Body.GetProperty("room_cores").GetInt32());
        Assert.False(wide.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(1, peek.GetProperty("leases").GetInt32());
        Assert.Equal(4, peek.GetProperty("leased_cores").GetInt32());
        Assert.Equal(5, listed.Count);
        Assert.Equal(4, listed.Count(l => l.TryGetProperty("parent_lease_id", out var inside) && inside.GetString() == parent));
    }

    [Fact]
    public async Task A_child_takes_what_is_left_of_its_parent_when_it_asked_for_more()
    {
        var host = new MovingHost();
        await using var rig = await RigAsync(host);
        host.Pass(idleCores: 4);
        var parent = (await TakeAsync(rig, new { @class = "heavy", width_cores = 3 })).Body.GetProperty("lease_id").GetString();
        await TakeAsync(rig, new { @class = "test", width_cores = 2, parent_lease_id = parent });

        var next = await TakeAsync(rig, new { @class = "test", width_cores = 3, min_cores = 1, parent_lease_id = parent });

        Assert.Equal(1, next.Body.GetProperty("granted_cores").GetInt32());
    }

    [Fact]
    public async Task A_parent_that_is_not_held_is_a_404_and_takes_nothing()
    {
        var host = new MovingHost();
        await using var rig = await RigAsync(host);
        host.Pass(idleCores: 4);
        var parent = (await TakeAsync(rig, new { @class = "heavy" })).Body.GetProperty("lease_id").GetString();
        await rig.Owner.DeleteAsync($"/v1/admit/leases/{parent}");

        var child = await TakeAsync(rig, new { @class = "test", parent_lease_id = parent });
        var stranger = await TakeAsync(rig, new { @class = "test", parent_lease_id = "nope" });

        Assert.Equal(HttpStatusCode.NotFound, child.Status);
        Assert.Equal(HttpStatusCode.NotFound, stranger.Status);
        Assert.Empty((await ConsoleRig.Get(rig.Owner, "/v1/admit/leases")).GetProperty("leases").EnumerateArray());
    }
}
