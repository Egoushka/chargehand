using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Driven;
using Chargehand.Kernel;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Tests;

/// <summary>A restart of the server forgets the leases while their runs go on: holders put them back under the ids they had, and no new heavy run gets in before they could.</summary>
public class ConsoleLeaseRestartTests
{
    private const int Cores = 16;
    private const string Outer = "00000000000000a1", Inner = "00000000000000a2", Other = "00000000000000a3";
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

    private sealed class FixedHost : IHostSource
    {
        public Task<HostSnapshot?> ReadAsync(CancellationToken ct) => Task.FromResult<HostSnapshot?>(new HostSnapshot(64000, 128000, null, null, 0.1, Cores, State: "ok"));
    }

    /// <summary>A server that has just started: it holds no lease.</summary>
    private static Task<ConsoleRig> RigAsync() =>
        ConsoleRig.StartAsync(restartGrace: Grace, profile: root => Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"]) },
            services: _ => new(new DrivenFakes.FakeEngine(), new DrivenFakes.FakeEngine(), new DrivenFakes.FakeVolumes(_ => SessionStatus.Completed), _ => throw new NotSupportedException(), null,
                (_, _, _) => Task.FromResult(new DrivenCheckout("/srv/checkouts/repo", ConsoleRig.Commit, "https://github.com/o/r.git", "main")), new DrivenRunTests.NoEvidenceProblems(),
                name => $"value-of-{name}", Host: new FixedHost()));

    private static async Task<(HttpStatusCode Status, JsonElement Body)> Read(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> TakeAsync(ConsoleRig rig, object body) =>
        await Read(await rig.Owner.PostAsJsonAsync("/v1/admit/leases", body));

    private static async Task<(HttpStatusCode Status, JsonElement Body)> RestoreAsync(ConsoleRig rig, string id, int width, string? parent = null) =>
        await Read(await rig.Owner.PutAsJsonAsync($"/v1/admit/leases/{id}",
            new { @class = "heavy", width_cores = width, request_mb = 512, ttl_seconds = 60, running_seconds = 500, parent_lease_id = parent }));

    private static async Task<JsonElement[]> LeasesAsync(ConsoleRig rig) =>
        [.. (await ConsoleRig.Get(rig.Owner, "/v1/admit/leases")).GetProperty("leases").EnumerateArray()];

    [Fact]
    public async Task Holders_get_their_widths_back_and_no_new_heavy_run_gets_in_before_them()
    {
        await using var rig = await RigAsync();
        var ask = new { @class = "heavy", width_cores = 4, min_cores = 4 };

        var early = await TakeAsync(rig, ask);
        Assert.False(early.Body.GetProperty("admit").GetBoolean());
        Assert.Equal("restart", early.Body.GetProperty("limit").GetString());

        // The inner lease comes back before the one it is inside: the holders renew in no order.
        foreach (var (id, width, parent) in new[] { (Inner, 4, Outer), (Outer, 6, null), (Other, 8, (string?)null) })
            Assert.Equal(HttpStatusCode.OK, (await RestoreAsync(rig, id, width, parent)).Status);

        var held = await LeasesAsync(rig);
        Assert.Equal(14, held.Where(l => !l.TryGetProperty("parent_lease_id", out var p) || p.ValueKind == JsonValueKind.Null).Sum(l => l.GetProperty("granted_cores").GetInt32()));
        Assert.Equal(Outer, held.Single(l => l.GetProperty("lease_id").GetString() == Inner).GetProperty("parent_lease_id").GetString());
        Assert.All(held, l => Assert.Equal(rig.Clock.GetUtcNow() - TimeSpan.FromSeconds(500), l.GetProperty("acquired_at").GetDateTimeOffset()));
        Assert.Equal("restart", (await TakeAsync(rig, ask)).Body.GetProperty("limit").GetString());
        // Inside a lease that is back, and for a small ask that is not heavy, the start of the server holds nothing.
        Assert.Equal(HttpStatusCode.Created, (await TakeAsync(rig, new { @class = "heavy", width_cores = 2, parent_lease_id = Other })).Status);
        Assert.Equal(HttpStatusCode.Created, (await TakeAsync(rig, new { @class = "test" })).Status);

        rig.Clock.Advance(Grace);
        var late = await TakeAsync(rig, ask);

        Assert.False(late.Body.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", late.Body.GetProperty("limit").GetString());
    }

    [Fact]
    public async Task A_landing_held_by_the_start_still_goes_first_when_the_hold_ends()
    {
        const string key = "only-the-landing-service-reads-this";
        await using var rig = await ConsoleRig.StartAsync(restartGrace: Grace, profile: root =>
        {
            var file = Path.Combine(root, "landing.key");
            File.WriteAllText(file, key + "\n");
            return Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"], Admission: new DrivenAdmission(LandingKeyFile: file)) };
        }, services: _ => new(new DrivenFakes.FakeEngine(), new DrivenFakes.FakeEngine(), new DrivenFakes.FakeVolumes(_ => SessionStatus.Completed), _ => throw new NotSupportedException(), null,
            (_, _, _) => Task.FromResult(new DrivenCheckout("/srv/checkouts/repo", ConsoleRig.Commit, "https://github.com/o/r.git", "main")), new DrivenRunTests.NoEvidenceProblems(),
            name => $"value-of-{name}", Host: new FixedHost()));
        var landing = new { @class = "heavy", lane = "landing", lane_key = key, holder = "land:1", width_cores = 4, min_cores = 1 };

        rig.Clock.Advance(Grace - TimeSpan.FromSeconds(10));
        Assert.Equal("restart", (await TakeAsync(rig, landing)).Body.GetProperty("limit").GetString());
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        var other = await TakeAsync(rig, new { @class = "heavy", width_cores = 4 });

        Assert.False(other.Body.GetProperty("admit").GetBoolean());
        Assert.Contains("landing", other.Body.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Created, (await TakeAsync(rig, landing)).Status);
    }

    [Fact]
    public async Task A_run_that_already_goes_is_taken_back_on_a_full_box()
    {
        await using var rig = await RigAsync();

        Assert.Equal(HttpStatusCode.OK, (await RestoreAsync(rig, Outer, Cores)).Status);
        Assert.Equal(HttpStatusCode.OK, (await RestoreAsync(rig, Other, Cores)).Status);
        var again = await RestoreAsync(rig, Other, 1);

        Assert.Equal(Cores, again.Body.GetProperty("granted_cores").GetInt32());
        Assert.Equal(2, (await LeasesAsync(rig)).Length);
    }

    [Fact]
    public async Task A_child_waits_for_its_parent_to_come_back_and_is_told_it_is_gone_afterwards()
    {
        await using var rig = await RigAsync();
        var ask = new { @class = "heavy", width_cores = 2, parent_lease_id = Outer };

        var early = await TakeAsync(rig, ask);

        Assert.Equal(HttpStatusCode.OK, early.Status);
        Assert.False(early.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(30, early.Body.GetProperty("retry_after_seconds").GetInt32());
        rig.Clock.Advance(Grace);
        Assert.Equal(HttpStatusCode.NotFound, (await TakeAsync(rig, ask)).Status);
    }

    [Fact]
    public async Task A_restore_names_a_lease_id_and_how_long_the_run_has_gone()
    {
        await using var rig = await RigAsync();

        var unnamed = await RestoreAsync(rig, "not-an-id", 1);
        var unaged = await Read(await rig.Owner.PutAsJsonAsync($"/v1/admit/leases/{Outer}", new { @class = "heavy" }));

        Assert.Equal(HttpStatusCode.BadRequest, unnamed.Status);
        Assert.Equal(HttpStatusCode.BadRequest, unaged.Status);
        Assert.Empty(await LeasesAsync(rig));
    }
}
