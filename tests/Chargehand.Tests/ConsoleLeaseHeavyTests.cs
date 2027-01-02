using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Driven;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;
using Chargehand.Server;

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
        private long _free = 1000, _total = 2000, _nice;

        public int Idle { get; set; } = Cores;

        public int Niced { get; set; }

        public ManualTimeProvider? Clock { get; set; }

        public TimeSpan Step { get; set; } = TimeSpan.FromSeconds(WindowSeconds);

        public double Load { get; set; } = 0.1;

        public double? CpuPressure { get; set; }

        public Task<HostSnapshot?> ReadAsync(CancellationToken ct)
        {
            _free += (long)(Idle + Niced) * WindowSeconds * 100;
            _nice += (long)Niced * WindowSeconds * 100;
            _total += (long)Cores * WindowSeconds * 100;
            Clock?.Advance(Step);
            return Task.FromResult<HostSnapshot?>(new HostSnapshot(1_000_000, 2_000_000, null, null, Load, Cores, State: "ok", Cpu: new CpuTicks(_free, _total, Cores, _nice), CpuPressureAvg60: CpuPressure));
        }
    }

    private const string LaneKey = "only-the-landing-service-reads-this";

    private static string KeyFile(string root)
    {
        var path = Path.Combine(root, "landing.key");
        File.WriteAllText(path, LaneKey + "\n");
        return path;
    }

    private static async Task<ConsoleRig> RigAsync(IdleHost host, bool keyed = true)
    {
        var rig = await ConsoleRig.StartAsync(profile: root => Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"], Admission: new DrivenAdmission(MaxLoadPerCpu: 1, LandingKeyFile: keyed ? KeyFile(root) : null)) },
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
        // At once: none of the leases is past its start-up by the time the last ask is answered.
        host.Step = TimeSpan.FromSeconds(1);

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

    private static object Wide(int width, int min) => new { @class = "heavy", width_cores = width, min_cores = min, request_mb = 10, ttl_seconds = 36000 };

    [Theory]
    [InlineData(4, Cores, 6)]
    [InlineData(1, 4, 4)]
    public async Task Ten_asks_in_the_same_second_do_not_all_get_in(int width, int idle, int admitted)
    {
        var host = new IdleHost { CpuPressure = 5 };
        await using var rig = await RigAsync(host);
        (host.Step, host.Idle) = (TimeSpan.Zero, idle);

        var answers = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => TakeAsync(rig, Wide(width, width))));

        Assert.Equal(admitted, answers.Count(a => a.Status == HttpStatusCode.Created));
    }

    private static object AheadOf(int i) => new { @class = "heavy", lane = "landing", lane_key = LaneKey, holder = $"land:{i}", ahead = true, width_cores = 13, min_cores = 1, request_mb = 10, ttl_seconds = 36000 };

    [Fact]
    public async Task A_free_landing_slot_goes_to_the_check_at_the_front_before_the_checks_run_ahead_that_asked_first()
    {
        var host = new IdleHost { CpuPressure = 5 };
        await using var rig = await RigAsync(host);
        host.Step = TimeSpan.FromSeconds(1);
        var running = new[] { await TakeAsync(rig, LandingOf(1)), await TakeAsync(rig, LandingOf(2)), await TakeAsync(rig, LandingOf(3)) };
        Assert.All(running, r => Assert.Equal(HttpStatusCode.Created, r.Status));
        foreach (var i in new[] { 4, 5, 6 })
            Assert.False((await TakeAsync(rig, AheadOf(i))).Body.GetProperty("admit").GetBoolean());
        Assert.False((await TakeAsync(rig, LandingOf(7))).Body.GetProperty("admit").GetBoolean());

        await ReleaseAsync(rig, running[0]);
        var (_, early) = await TakeAsync(rig, AheadOf(4));
        var front = await TakeAsync(rig, LandingOf(7));

        Assert.False(early.GetProperty("admit").GetBoolean());
        Assert.Equal("1 landing check(s) at the front of their queue wait and go first", early.GetProperty("detail").GetString());
        Assert.Equal(HttpStatusCode.Created, front.Status);
        // no check at the front waits any more: the next free slot is a run-ahead check's
        await ReleaseAsync(rig, running[1]);
        Assert.Equal(HttpStatusCode.Created, (await TakeAsync(rig, AheadOf(4))).Status);
    }

    [Fact]
    public async Task Checks_at_the_front_of_their_queues_get_free_slots_oldest_first_and_one_that_stops_asking_loses_its_place()
    {
        var host = new IdleHost { CpuPressure = 5 };
        await using var rig = await RigAsync(host);
        host.Step = TimeSpan.FromSeconds(1);
        var running = new[] { await TakeAsync(rig, LandingOf(1)), await TakeAsync(rig, LandingOf(2)), await TakeAsync(rig, LandingOf(3)) };
        await TakeAsync(rig, LandingOf(4));
        await TakeAsync(rig, AheadOf(5));
        await TakeAsync(rig, LandingOf(6));

        await ReleaseAsync(rig, running[0]);
        var younger = await TakeAsync(rig, LandingOf(6));
        // its change came to the front while its early check waited: it goes by the time it first asked
        var promoted = await TakeAsync(rig, LandingOf(5));
        var older = await TakeAsync(rig, LandingOf(4));

        Assert.False(younger.Body.GetProperty("admit").GetBoolean());
        Assert.False(promoted.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(HttpStatusCode.Created, older.Status);
        await ReleaseAsync(rig, running[1]);
        // 5 stops asking: it keeps its place for 15 seconds of silence and then 6 goes
        rig.Clock.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal(HttpStatusCode.OK, (await TakeAsync(rig, LandingOf(6))).Status);
        rig.Clock.Advance(TimeSpan.FromSeconds(8));
        Assert.Equal(HttpStatusCode.Created, (await TakeAsync(rig, LandingOf(6))).Status);
    }

    private static object Landing => LandingOf(1);

    private static object LandingOf(int i, string? key = LaneKey) => new { @class = "heavy", lane = "landing", lane_key = key, holder = $"land:{i}", width_cores = 13, min_cores = 1, request_mb = 10, ttl_seconds = 36000 };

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

    [Fact]
    public async Task A_high_load_average_holds_neither_a_run_nor_a_landing_while_cores_are_free_and_the_cpu_is_not_pressed()
    {
        var host = new IdleHost { Load = 2.5 * Cores, CpuPressure = 30 };
        await using var rig = await RigAsync(host);

        var landing = await TakeAsync(rig, Landing);
        var other = await TakeAsync(rig, Heavy);

        Assert.Equal(HttpStatusCode.Created, landing.Status);
        Assert.Equal(Cores / 6, landing.Body.GetProperty("granted_cores").GetInt32());
        Assert.Equal(HttpStatusCode.Created, other.Status);
    }

    [Theory]
    [InlineData("build")]
    [InlineData("test")]
    [InlineData("heavy")]
    public async Task A_run_waits_while_the_cpu_is_pressed_whatever_the_load_average_says(string kind)
    {
        var host = new IdleHost { CpuPressure = 50 };
        await using var rig = await RigAsync(host);

        var (_, body) = await TakeAsync(rig, new { @class = kind, width_cores = 2, min_cores = 1, request_mb = 10 });

        Assert.False(body.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", body.GetProperty("limit").GetString());
        Assert.Equal("CPU pressure 50 % of the last minute, a run waits at 50 %", body.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData(2.5 * Cores, 5, false)]
    [InlineData(0.1, 90, true)]
    public async Task A_session_start_goes_by_the_load_average_and_not_by_cpu_pressure(double load, double pressure, bool admitted)
    {
        var host = new IdleHost { Load = load, CpuPressure = pressure };
        await using var rig = await RigAsync(host);

        var (_, body) = await TakeAsync(rig, new { @class = "interactive", width_cores = 1, min_cores = 1, request_mb = 10 });

        Assert.Equal(admitted, body.GetProperty("admit").GetBoolean());
    }

    [Fact]
    public async Task A_run_waits_when_no_core_is_free_though_the_cpu_is_not_pressed()
    {
        var host = new IdleHost { Idle = 0, CpuPressure = 30 };
        await using var rig = await RigAsync(host);

        var (_, body) = await TakeAsync(rig, Heavy);

        Assert.False(body.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", body.GetProperty("limit").GetString());
        Assert.Equal(0, body.GetProperty("room_cores").GetInt32());
    }

    [Fact]
    public async Task A_run_on_a_host_that_cannot_say_its_pressure_waits_by_the_load_average()
    {
        var host = new IdleHost { Load = 2.5 * Cores, CpuPressure = null };
        await using var rig = await RigAsync(host);

        var (_, body) = await TakeAsync(rig, Heavy);

        Assert.False(body.GetProperty("admit").GetBoolean());
        Assert.StartsWith("waiting for load", body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(50.0, Cores)]
    [InlineData(90.0, 0)]
    public async Task The_only_landing_starts_on_a_saturated_box_and_the_next_one_waits(double pressure, int idle)
    {
        var host = new IdleHost { Load = 5 * Cores, CpuPressure = pressure, Idle = idle, Niced = Cores - idle };
        await using var rig = await RigAsync(host);

        var first = await TakeAsync(rig, LandingOf(1));
        var second = await TakeAsync(rig, LandingOf(2));
        await rig.Owner.DeleteAsync($"/v1/admit/leases/{first.Body.GetProperty("lease_id").GetString()}");
        var afterRelease = await TakeAsync(rig, LandingOf(2));

        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal(Cores / 6, first.Body.GetProperty("granted_cores").GetInt32());
        Assert.False(second.Body.GetProperty("admit").GetBoolean());
        Assert.StartsWith($"CPU pressure {pressure:0} %", second.Body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, afterRelease.Status);
    }

    [Fact]
    public async Task A_landing_on_a_host_that_cannot_say_its_pressure_waits_by_the_rules_of_every_other_ask()
    {
        var host = new IdleHost { Load = 2.5 * Cores, CpuPressure = null };
        await using var rig = await RigAsync(host);

        var landing = await TakeAsync(rig, Landing);

        Assert.False(landing.Body.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", landing.Body.GetProperty("limit").GetString());
        Assert.StartsWith("waiting for load", landing.Body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Three_landings_run_at_once_on_half_the_box_past_the_grants_of_other_heavy_work()
    {
        var host = new IdleHost { CpuPressure = 30 };
        await using var rig = await RigAsync(host);
        await TakeAsync(rig, new { @class = "heavy", width_cores = Cores, min_cores = 1, request_mb = 10, ttl_seconds = 36000 });

        // The other work's grant is older than a minute by the first landing's ask: it shows as idle and holds nothing.
        host.Step = TimeSpan.FromSeconds(61);

        var landings = new List<(HttpStatusCode Status, JsonElement Body)>();
        for (var i = 1; i <= 4; i++)
            landings.Add(await TakeAsync(rig, LandingOf(i)));

        Assert.Equal(Cores / 2, landings.Take(3).Sum(a => a.Body.GetProperty("granted_cores").GetInt32()));
        Assert.False(landings[3].Body.GetProperty("admit").GetBoolean());
        Assert.Equal("capacity", landings[3].Body.GetProperty("limit").GetString());
    }

    [Fact]
    public async Task A_landing_that_names_a_wider_minimum_than_its_slot_starts_at_the_slot_width()
    {
        await using var rig = await RigAsync(new IdleHost { CpuPressure = 20 });

        var wide = await TakeAsync(rig, new { @class = "heavy", lane = "landing", lane_key = LaneKey, holder = "land:wide", width_cores = 16, min_cores = 12, request_mb = 100 });

        Assert.True(wide.Body.GetProperty("admit").GetBoolean(), wide.Body.ToString());
        Assert.Equal(Cores / (2 * 3), wide.Body.GetProperty("granted_cores").GetInt32());
    }

    [Fact]
    public async Task A_core_held_by_niced_work_is_not_free_to_a_second_landing()
    {
        var host = new IdleHost { Idle = 0, Niced = 6, CpuPressure = 30 };
        await using var rig = await RigAsync(host);

        await TakeAsync(rig, LandingOf(1));
        var landing = await TakeAsync(rig, LandingOf(2));

        Assert.False(landing.Body.GetProperty("admit").GetBoolean());
        Assert.StartsWith("0 cores free", landing.Body.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Landings_asking_back_to_back_are_not_each_told_the_same_idle_cores()
    {
        var host = new IdleHost { Idle = 6, CpuPressure = 30 };
        await using var rig = await RigAsync(host);
        host.Step = TimeSpan.FromSeconds(1);

        var first = await TakeAsync(rig, LandingOf(1));
        var second = await TakeAsync(rig, LandingOf(2));
        var third = await TakeAsync(rig, LandingOf(3));

        Assert.Equal(4, first.Body.GetProperty("granted_cores").GetInt32());
        Assert.Equal(2, second.Body.GetProperty("granted_cores").GetInt32());
        Assert.False(third.Body.GetProperty("admit").GetBoolean());
    }

    [Theory]
    [InlineData(true, null, "the ask carries no lane_key")]
    [InlineData(true, "a-guess", "the lane_key does not match")]
    [InlineData(false, LaneKey, "driven.admission.landing_key_file is not set")]
    public async Task A_lane_that_is_not_honoured_is_an_ordinary_ask_and_the_door_says_why_without_the_key(bool keyed, string? offered, string why)
    {
        var host = new IdleHost { Load = 2.5 * Cores, CpuPressure = null };
        await using var rig = await RigAsync(host, keyed);

        var claimed = await TakeAsync(rig, LandingOf(1, offered));

        var body = claimed.Body.GetRawText();
        Assert.False(claimed.Body.GetProperty("admit").GetBoolean());
        Assert.StartsWith("waiting for load", claimed.Body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.EndsWith($"; landing lane ignored: {why}", claimed.Body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal($"landing lane ignored: {why}", claimed.Body.GetProperty("lane_ignored").GetString());
        Assert.DoesNotContain(LaneKey, body, StringComparison.Ordinal);
        if (offered is not null)
            Assert.DoesNotContain(offered, body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_lane_not_honoured_is_said_on_an_admitted_ask_too()
    {
        var host = new IdleHost();
        await using var rig = await RigAsync(host, keyed: false);

        var claimed = await TakeAsync(rig, Landing);

        Assert.Equal(HttpStatusCode.Created, claimed.Status);
        Assert.Equal("landing lane ignored: driven.admission.landing_key_file is not set", claimed.Body.GetProperty("lane_ignored").GetString());
    }

    private static object Of(string? session, int width, int min = 1, string? holder = null) => new { @class = "heavy", session, holder, width_cores = width, min_cores = min, request_mb = 10, ttl_seconds = 36000 };

    private static async Task<int> GrantedAsync(ConsoleRig rig, object ask)
    {
        var (status, body) = await TakeAsync(rig, ask);
        Assert.Equal(HttpStatusCode.Created, status);
        return body.GetProperty("granted_cores").GetInt32();
    }

    private static async Task RefusedAsync(ConsoleRig rig, object ask, string limit)
    {
        var (_, body) = await TakeAsync(rig, ask);
        Assert.False(body.GetProperty("admit").GetBoolean());
        Assert.Equal(limit, body.GetProperty("limit").GetString());
    }

    private static async Task<(IdleHost Host, ConsoleRig Rig)> SharedAsync()
    {
        var host = new IdleHost();
        var rig = await RigAsync(host);
        host.Step = TimeSpan.FromSeconds(1);
        return (host, rig);
    }

    /// <summary>Puts the leases taken so far behind the CPU window, so the grants alone bound the next ask.</summary>
    private static async Task AgeAsync(IdleHost host, ConsoleRig rig)
    {
        host.Step = TimeSpan.FromSeconds(WindowSeconds);
        await ConsoleRig.Get(rig.Owner, "/v1/admit");
        host.Step = TimeSpan.FromSeconds(1);
    }

    [Fact]
    public async Task A_session_alone_takes_the_whole_box_and_drops_to_an_equal_share_while_another_waits()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        var first = await TakeAsync(rig, Of("a", 12, holder: "a1"));
        await AgeAsync(host, rig);
        Assert.Equal(12, await GrantedAsync(rig, Of("a", 12, holder: "a2")));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, first);

        await RefusedAsync(rig, Of("a", 12, holder: "a3"), "share");
        Assert.Equal(12, await GrantedAsync(rig, Of("b", 12, holder: "b1")));
    }

    [Fact]
    public async Task A_session_under_its_share_is_granted_only_up_to_it_while_another_waits()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        var wide = await TakeAsync(rig, Of("a", 20, holder: "a1"));
        await TakeAsync(rig, Of("a", 4, holder: "a2"));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, wide);

        Assert.Equal(8, await GrantedAsync(rig, Of("a", 20, holder: "a3")));
    }

    [Fact]
    public async Task A_waiter_that_stops_asking_holds_nobody_to_a_share()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        var wide = await TakeAsync(rig, Of("a", Cores, holder: "a1"));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, wide);
        rig.Clock.Advance(AdmitLeases.LandingSilence + TimeSpan.FromSeconds(1));

        Assert.Equal(Cores, await GrantedAsync(rig, Of("a", Cores, holder: "a2")));
    }

    [Fact]
    public async Task An_ask_that_names_no_session_is_outside_the_share()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        var wide = await TakeAsync(rig, Of(null, Cores));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, wide);

        Assert.Equal(Cores, await GrantedAsync(rig, Of(null, Cores)));
    }

    [Fact]
    public async Task A_session_with_nothing_starts_at_its_minimum_even_above_its_share()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        var wide = await TakeAsync(rig, Of("a", Cores, holder: "a1"));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, wide);

        Assert.Equal(14, await GrantedAsync(rig, Of("c", 20, min: 14, holder: "c1")));
    }

    [Fact]
    public async Task A_waiter_that_was_served_holds_nobody_to_a_share()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        var wide = await TakeAsync(rig, Of("a", Cores, holder: "a1"));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 4, holder: "b1"), "cpu");
        await ReleaseAsync(rig, wide);
        Assert.Equal(4, await GrantedAsync(rig, Of("b", 4, holder: "b1")));

        Assert.Equal(Cores - 4, await GrantedAsync(rig, Of("a", Cores, holder: "a2")));
    }

    [Fact]
    public async Task A_session_refused_for_its_share_is_not_a_waiter()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        var first = await TakeAsync(rig, Of("a", 12, holder: "a1"));
        await AgeAsync(host, rig);
        var second = await TakeAsync(rig, Of("a", 12, holder: "a2"));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, first);
        await RefusedAsync(rig, Of("a", 12, holder: "a3"), "share");
        Assert.Equal(12, await GrantedAsync(rig, Of("b", 12, holder: "b1")));
        await ReleaseAsync(rig, second);

        Assert.Equal(12, await GrantedAsync(rig, Of("b", 12, holder: "b2")));
    }

    /// <summary>Session a holds the box, b's run is refused for cores, and a lets go: the state in which b holds a to its share.</summary>
    private static async Task<(IdleHost Host, ConsoleRig Rig)> WaitedOnAsync(params object[] refused)
    {
        var (host, rig) = await SharedAsync();
        var wide = await TakeAsync(rig, Of("a", Cores, holder: "a1"));
        await AgeAsync(host, rig);
        foreach (var ask in refused)
            await RefusedAsync(rig, ask, "cpu");
        await ReleaseAsync(rig, wide);
        return (host, rig);
    }

    [Fact]
    public async Task A_served_run_leaves_the_wait_of_its_sessions_other_run()
    {
        var (_, rig) = await WaitedOnAsync(Of("b", 4, holder: "b1"), Of("b", 20, min: 20, holder: "b2"));
        await using var _1 = rig;
        Assert.Equal(4, await GrantedAsync(rig, Of("b", 4, holder: "b1")));

        Assert.Equal(12, await GrantedAsync(rig, Of("a", Cores, holder: "a2")));
    }

    [Fact]
    public async Task A_waiter_then_refused_for_memory_holds_nobody_to_a_share()
    {
        var (_, rig) = await WaitedOnAsync(Of("b", 12, holder: "b1"));
        await using var _1 = rig;
        await RefusedAsync(rig, new { @class = "heavy", session = "b", holder = "b1", width_cores = 12, min_cores = 1, request_mb = 2_000_000, ttl_seconds = 36000 }, "memory");

        Assert.Equal(Cores, await GrantedAsync(rig, Of("a", Cores, holder: "a2")));
    }

    [Fact]
    public async Task An_ask_wider_than_the_box_holds_nobody_to_a_share()
    {
        var (_, rig) = await WaitedOnAsync(Of("b", Cores + 1, min: Cores + 1, holder: "b1"));
        await using var _1 = rig;

        Assert.Equal(Cores, await GrantedAsync(rig, Of("a", Cores, holder: "a2")));
    }

    [Fact]
    public async Task A_session_that_lets_a_landing_go_first_is_a_waiter()
    {
        var (_, rig) = await WaitedOnAsync(Landing);
        await using var _1 = rig;
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, await TakeAsync(rig, Landing)); // held, its 13 cores would bound the next ask before the share does

        Assert.Equal(12, await GrantedAsync(rig, Of("a", Cores, holder: "a2")));
    }

    [Fact]
    public async Task A_session_name_longer_than_an_id_is_refused()
    {
        var (_, rig) = await SharedAsync();
        await using var _1 = rig;

        Assert.Equal(HttpStatusCode.BadRequest, (await TakeAsync(rig, Of(new string('x', 129), 1))).Status);
        Assert.Equal(HttpStatusCode.Created, (await TakeAsync(rig, Of(new string('x', 128), 1))).Status);
    }

    [Fact]
    public async Task A_landing_is_not_held_to_a_share_when_the_host_gives_no_cpu_pressure()
    {
        var (host, rig) = await SharedAsync();
        await using var _ = rig;
        host.CpuPressure = null;
        var wide = await TakeAsync(rig, Of("a", 12, holder: "a1"));
        await AgeAsync(host, rig);
        var rest = await TakeAsync(rig, Of("a", 12, holder: "a2"));
        await AgeAsync(host, rig);
        await RefusedAsync(rig, Of("b", 12, holder: "b1"), "cpu");
        await ReleaseAsync(rig, rest);

        Assert.True(wide.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(12, await GrantedAsync(rig, new { @class = "heavy", session = "a", lane = "landing", lane_key = LaneKey, holder = "land:1", width_cores = 12, min_cores = 1, request_mb = 10, ttl_seconds = 36000 }));
    }

    private static AdmitLease Held(string session, int cores, bool landing = false) => new($"{session}{cores}", "heavy", null, cores, 10, null, null, default, default, TimeSpan.FromHours(1), Landing: landing, Session: session);

    [Fact]
    public void Two_sessions_that_wait_with_their_share_in_hand_do_not_hold_each_other_back()
    {
        var reading = LeaseShare.For("a", 24, [Held("a", 8), Held("b", 8), Held("c", 2)], ["a", "b"]);

        Assert.Null(reading.Room);
    }

    [Fact]
    public void A_landing_does_not_count_against_the_session_it_lands_for()
    {
        var reading = LeaseShare.For("a", 24, [Held("a", 4, landing: true), Held("a", 6)], ["b"]);

        Assert.Equal((6, 12, 6), (reading.Room, reading.Share, reading.Held));
    }

    [Fact]
    public void ASessionsOwnWaitDoesNotHoldItToAShare()
    {
        var reading = LeaseShare.For("a", 24, [Held("a", 4), Held("b", 8)], ["a"]);

        Assert.Null(reading.Room);
        Assert.Equal(0, reading.Waiting);
    }
}
