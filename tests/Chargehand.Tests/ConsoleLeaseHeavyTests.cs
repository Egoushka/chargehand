using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Driven;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Workspace;

namespace Chargehand.Tests;

/// <summary>A queue of <c>heavy</c> asks on a box whose CPU still reads idle: each grant must come out of the cores the live heavy leases have not been granted, not out of what the load shows.</summary>
public class ConsoleLeaseHeavyTests
{
    private const int Cores = 24;

    // derive: one CPU window of the fake host, in seconds; a lease is older than the window by the next ask, so the window no longer counts it as unseen.
    private const int WindowSeconds = 10;

    /// <summary>A box that is idle at every look and a clock that moves a window between looks: leases are older than the CPU window when the next ask arrives, and their processes have not started burning CPU.</summary>
    private sealed class IdleHost : IHostSource
    {
        private long _free = 1000, _total = 2000;

        public ManualTimeProvider? Clock { get; set; }

        public TimeSpan Step { get; set; } = TimeSpan.FromSeconds(WindowSeconds);

        public Task<HostSnapshot?> ReadAsync(CancellationToken ct)
        {
            var ticks = (long)Cores * WindowSeconds * 100;
            _free += ticks;
            _total += ticks;
            Clock?.Advance(Step);
            return Task.FromResult<HostSnapshot?>(new HostSnapshot(1_000_000, 2_000_000, null, null, 0.1, Cores, State: "ok", Cpu: new CpuTicks(_free, _total, Cores)));
        }
    }

    private static async Task<ConsoleRig> RigAsync(IdleHost host)
    {
        var rig = await ConsoleRig.StartAsync(profile: root => Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"]) },
            services: _ => new(new DrivenFakes.FakeEngine(), new DrivenFakes.FakeEngine(), new DrivenFakes.FakeVolumes(_ => SessionStatus.Completed), _ => throw new NotSupportedException(), null,
                (_, _, _) => Task.FromResult(new DrivenCheckout("/srv/checkouts/repo", ConsoleRig.Commit, "https://github.com/o/r.git", "main")), new DrivenRunTests.NoEvidenceProblems(),
                name => $"value-of-{name}", Host: host));
        host.Clock = rig.Clock;
        // The first look at a box has no earlier sample and settles; take it before the asks.
        await ConsoleRig.Get(rig.Owner, "/v1/admit");
        return rig;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> TakeAsync(ConsoleRig rig, object body)
    {
        var response = await rig.Owner.PostAsJsonAsync("/v1/admit/leases", body);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static object Heavy => new { @class = "heavy", width_cores = 13, min_cores = 1, request_mb = 10, ttl_seconds = 36000 };

    [Fact]
    public async Task Thirty_two_heavy_asks_at_once_are_granted_no_more_cores_than_the_host_has_and_a_release_admits_the_next()
    {
        var host = new IdleHost();
        await using var rig = await RigAsync(host);

        var answers = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => TakeAsync(rig, Heavy)));

        var granted = answers.Where(a => a.Status == HttpStatusCode.Created).ToList();
        Assert.Equal(Cores, granted.Sum(a => a.Body.GetProperty("granted_cores").GetInt32()));
        Assert.Equal(2, granted.Count);
        var refused = answers.Where(a => a.Status != HttpStatusCode.Created).ToList();
        Assert.Equal(30, refused.Count);
        Assert.All(refused, a =>
        {
            Assert.Equal(HttpStatusCode.OK, a.Status);
            Assert.False(a.Body.GetProperty("admit").GetBoolean());
            Assert.Equal("cpu", a.Body.GetProperty("limit").GetString());
            Assert.Contains("granted to heavy leases", a.Body.GetProperty("detail").GetString());
        });

        var freed = granted[0];
        var release = await rig.Owner.DeleteAsync($"/v1/admit/leases/{freed.Body.GetProperty("lease_id").GetString()}");
        var next = await TakeAsync(rig, Heavy);
        var after = await TakeAsync(rig, Heavy);

        Assert.Equal(HttpStatusCode.NoContent, release.StatusCode);
        Assert.Equal(HttpStatusCode.Created, next.Status);
        Assert.Equal(freed.Body.GetProperty("granted_cores").GetInt32(), next.Body.GetProperty("granted_cores").GetInt32());
        Assert.False(after.Body.GetProperty("admit").GetBoolean());
    }

    [Fact]
    public async Task A_heavy_lease_that_lapses_without_a_renewal_frees_its_share()
    {
        var host = new IdleHost();
        await using var rig = await RigAsync(host);
        host.Step = TimeSpan.Zero;
        var wide = await TakeAsync(rig, new { @class = "heavy", width_cores = Cores, min_cores = 1, request_mb = 10, ttl_seconds = 5 });
        var blocked = await TakeAsync(rig, Heavy);

        // From here every look moves the clock a window on, past the five seconds the first lease lives without a renewal.
        host.Step = TimeSpan.FromSeconds(WindowSeconds);
        var after = await TakeAsync(rig, Heavy);

        Assert.Equal(Cores, wide.Body.GetProperty("granted_cores").GetInt32());
        Assert.False(blocked.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, after.Status);
        Assert.Equal(13, after.Body.GetProperty("granted_cores").GetInt32());
    }

    private static object Landing => new { @class = "heavy", lane = "landing", holder = "land:1", width_cores = 13, min_cores = 1, request_mb = 10, ttl_seconds = 36000 };

    private static async Task ReleaseAsync(ConsoleRig rig, (HttpStatusCode Status, JsonElement Body) lease) =>
        Assert.Equal(HttpStatusCode.NoContent, (await rig.Owner.DeleteAsync($"/v1/admit/leases/{lease.Body.GetProperty("lease_id").GetString()}")).StatusCode);

    [Fact]
    public async Task A_refused_landing_gets_the_cores_that_come_free_before_an_ask_that_polls_first()
    {
        var host = new IdleHost();
        await using var rig = await RigAsync(host);
        host.Step = TimeSpan.FromSeconds(1);
        var wide = await TakeAsync(rig, new { @class = "heavy", width_cores = Cores, min_cores = 1, request_mb = 10, ttl_seconds = 36000 });
        host.Step = TimeSpan.FromSeconds(WindowSeconds);
        await ConsoleRig.Get(rig.Owner, "/v1/admit");
        host.Step = TimeSpan.FromSeconds(1);
        var landing = await TakeAsync(rig, Landing);
        await ReleaseAsync(rig, wide);

        var other = await TakeAsync(rig, Heavy);
        var landed = await TakeAsync(rig, Landing);
        var next = await TakeAsync(rig, Heavy);

        Assert.False(landing.Body.GetProperty("admit").GetBoolean());
        Assert.False(other.Body.GetProperty("admit").GetBoolean());
        Assert.Contains("go first", other.Body.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Created, landed.Status);
        Assert.Equal(HttpStatusCode.Created, next.Status);
    }

    [Fact]
    public async Task A_landing_that_stops_asking_holds_nothing()
    {
        var host = new IdleHost();
        await using var rig = await RigAsync(host);
        var wide = await TakeAsync(rig, new { @class = "heavy", width_cores = Cores, min_cores = 1, request_mb = 10, ttl_seconds = 36000 });
        var landing = await TakeAsync(rig, Landing);
        await ReleaseAsync(rig, wide);

        host.Step = TimeSpan.FromSeconds(2 * WindowSeconds);
        var other = await TakeAsync(rig, Heavy);

        Assert.False(landing.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, other.Status);
    }

    [Fact]
    public async Task A_waiting_landing_does_not_hold_back_a_run_inside_a_lease_or_an_agent_start()
    {
        var host = new IdleHost();
        await using var rig = await RigAsync(host);
        var wide = await TakeAsync(rig, new { @class = "heavy", width_cores = Cores, min_cores = 1, request_mb = 10, ttl_seconds = 36000 });
        host.Step = TimeSpan.FromSeconds(1);
        var landing = await TakeAsync(rig, Landing);

        var inside = await TakeAsync(rig, new { @class = "heavy", width_cores = 2, min_cores = 1, ttl_seconds = 60, parent_lease_id = wide.Body.GetProperty("lease_id").GetString() });
        var agent = await TakeAsync(rig, new { @class = "interactive", width_cores = 1, min_cores = 1, request_mb = 10, ttl_seconds = 60 });

        Assert.False(landing.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, inside.Status);
        Assert.Equal(HttpStatusCode.Created, agent.Status);
    }
}
