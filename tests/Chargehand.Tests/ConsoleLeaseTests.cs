using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Config;
using Chargehand.Contracts;
using Chargehand.Driven;
using Chargehand.Kernel;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Modules.Research.Api;
using Chargehand.Modules.Runners.Api;
using Chargehand.Modules.Sessions.Api;

namespace Chargehand.Tests;

/// <summary><c>POST /v1/admit/leases</c>: admission that takes a claim, so askers that arrive together see each other's. Cores come out of the host's, memory out of what is free after the reserve.</summary>
public class ConsoleLeaseTests
{
    private sealed class FixedHost(HostSnapshot snapshot) : IHostSource
    {
        public Task<HostSnapshot?> ReadAsync(CancellationToken ct) => Task.FromResult<HostSnapshot?>(snapshot);
    }

    private static Task<ConsoleRig> RigAsync(int cpus, long availableMb = 64000, IReadOnlyList<AccountSettings>? accounts = null) =>
        ConsoleRig.StartAsync(accounts: accounts, profile: root => Runs.Profile(root) with { Driven = new DrivenSettings(true, Images: ["registry.test/loose:latest"]) },
            services: _ => new(new DrivenFakes.FakeEngine(), new DrivenFakes.FakeEngine(), new DrivenFakes.FakeVolumes(_ => SessionStatus.Completed), _ => throw new NotSupportedException(), null,
                (_, _, _) => Task.FromResult(new DrivenCheckout("/srv/checkouts/repo", ConsoleRig.Commit, "https://github.com/o/r.git", "main")), new DrivenRunTests.NoEvidenceProblems(),
                name => $"value-of-{name}", Host: new FixedHost(new HostSnapshot(availableMb, 128000, null, null, 0.1, cpus, State: "ok"))));

    private static async Task<(HttpStatusCode Status, JsonElement Body)> TakeAsync(ConsoleRig rig, object body)
    {
        var response = await rig.Owner.PostAsJsonAsync("/v1/admit/leases", body);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task A_burst_of_askers_at_once_is_admitted_only_as_far_as_the_cores_go()
    {
        await using var rig = await RigAsync(cpus: 4);

        var answers = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => TakeAsync(rig, new { @class = "build" })));

        Assert.Equal(4, answers.Count(a => a.Status == HttpStatusCode.Created));
        Assert.Equal(8, answers.Count(a => a.Status == HttpStatusCode.OK && !a.Body.GetProperty("admit").GetBoolean()));
        Assert.Equal(4, answers.Select(a => a.Body.TryGetProperty("lease_id", out var id) ? id.GetString() : null).Where(id => id is not null).Distinct().Count());
        var peek = await ConsoleRig.Get(rig.Owner, "/v1/admit");
        Assert.False(peek.GetProperty("admit").GetBoolean());
        Assert.Equal("cpu", peek.GetProperty("limit").GetString());
        Assert.Equal(4, peek.GetProperty("leases").GetInt32());
        Assert.Equal(0, peek.GetProperty("room_cores").GetInt32());
    }

    [Fact]
    public async Task The_answer_carries_the_width_the_caller_is_pinned_to_and_the_room_that_is_left()
    {
        await using var rig = await RigAsync(cpus: 4);

        var first = await TakeAsync(rig, new { @class = "heavy", width_cores = 3, min_cores = 1 });
        var second = await TakeAsync(rig, new { @class = "heavy", width_cores = 3, min_cores = 1 });
        var third = await TakeAsync(rig, new { @class = "heavy", width_cores = 3, min_cores = 1 });

        Assert.Equal(3, first.Body.GetProperty("granted_cores").GetInt32());
        Assert.Equal(4, first.Body.GetProperty("room_cores").GetInt32());
        Assert.Equal(1, second.Body.GetProperty("granted_cores").GetInt32());
        Assert.False(third.Body.GetProperty("admit").GetBoolean());
        Assert.Equal(0, third.Body.GetProperty("room_cores").GetInt32());
        var tooWide = await TakeAsync(rig, new { width_cores = 4, min_cores = 4 });
        Assert.False(tooWide.Body.GetProperty("admit").GetBoolean());
    }

    [Fact]
    public async Task Memory_is_counted_for_the_leases_that_have_not_shown_in_the_host_yet()
    {
        await using var rig = await RigAsync(cpus: 16, availableMb: 8000);
        var ask = new { @class = "test", request_mb = 3000 };

        var first = await TakeAsync(rig, ask);
        var second = await TakeAsync(rig, ask);
        var third = await TakeAsync(rig, ask);

        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal(HttpStatusCode.Created, second.Status);
        Assert.Equal("memory", third.Body.GetProperty("limit").GetString());
        Assert.Equal(6000, third.Body.GetProperty("leased_mb").GetInt32());
    }

    [Fact]
    public async Task A_reported_rss_replaces_the_request_in_the_count_and_sizes_the_next_asker_that_names_none()
    {
        await using var rig = await RigAsync(cpus: 16, availableMb: 8000);
        var first = await TakeAsync(rig, new { @class = "test", request_mb = 3000 });
        var id = first.Body.GetProperty("lease_id").GetString();

        var renewed = await rig.Owner.PostAsJsonAsync($"/v1/admit/leases/{id}/renew", new { rss_mb = 2900 });
        var next = await TakeAsync(rig, new { @class = "test" });

        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        Assert.Equal(2900, next.Body.GetProperty("request_mb").GetInt32());
        Assert.Equal(100 + 2900, next.Body.GetProperty("leased_mb").GetInt32());
    }

    [Fact]
    public async Task Releasing_frees_the_claim_and_a_second_release_is_not_found()
    {
        await using var rig = await RigAsync(cpus: 1);
        var held = await TakeAsync(rig, new { });
        Assert.False((await TakeAsync(rig, new { })).Body.GetProperty("admit").GetBoolean());
        var id = held.Body.GetProperty("lease_id").GetString();

        Assert.Equal(HttpStatusCode.NoContent, (await rig.Owner.DeleteAsync($"/v1/admit/leases/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await TakeAsync(rig, new { })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Owner.DeleteAsync($"/v1/admit/leases/{id}")).StatusCode);
    }

    [Fact]
    public async Task A_holder_that_goes_silent_loses_its_claim_and_a_sign_of_life_keeps_it()
    {
        await using var rig = await RigAsync(cpus: 2);
        var quiet = (await TakeAsync(rig, new { })).Body;
        var alive = (await TakeAsync(rig, new { })).Body;
        var window = (quiet.GetProperty("expires_at").GetDateTimeOffset() - ConsoleRig.Now).TotalSeconds;

        rig.Clock.Advance(TimeSpan.FromSeconds(window - 1));
        var renew = await rig.Owner.PostAsync($"/v1/admit/leases/{alive.GetProperty("lease_id").GetString()}/renew", null);
        rig.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(HttpStatusCode.OK, renew.StatusCode);
        var list = await ConsoleRig.Get(rig.Owner, "/v1/admit/leases");
        Assert.Equal(alive.GetProperty("lease_id").GetString(), Assert.Single(list.GetProperty("leases").EnumerateArray()).GetProperty("lease_id").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await rig.Owner.PostAsync($"/v1/admit/leases/{quiet.GetProperty("lease_id").GetString()}/renew", null)).StatusCode);
    }

    [Fact]
    public async Task The_expiry_of_a_class_follows_the_longest_silence_seen_between_two_signs_of_its_leases()
    {
        await using var rig = await RigAsync(cpus: 4);
        var first = (await TakeAsync(rig, new { @class = "heavy" })).Body;
        var window = (first.GetProperty("expires_at").GetDateTimeOffset() - ConsoleRig.Now).TotalSeconds;
        rig.Clock.Advance(TimeSpan.FromSeconds(window - 1));
        await rig.Owner.PostAsync($"/v1/admit/leases/{first.GetProperty("lease_id").GetString()}/renew", null);

        var next = (await TakeAsync(rig, new { @class = "heavy" })).Body;
        var other = (await TakeAsync(rig, new { @class = "build" })).Body;

        Assert.Equal((window - 1) * 2, (next.GetProperty("expires_at").GetDateTimeOffset() - ConsoleRig.Now.AddSeconds(window - 1)).TotalSeconds);
        Assert.Equal(window, (other.GetProperty("expires_at").GetDateTimeOffset() - ConsoleRig.Now.AddSeconds(window - 1)).TotalSeconds);
    }

    [Fact]
    public async Task A_halted_server_takes_no_lease()
    {
        await using var rig = await RigAsync(cpus: 4);
        await rig.Owner.PostAsync("/v1/halt", null);

        var answer = await TakeAsync(rig, new { });

        Assert.Equal("halt", answer.Body.GetProperty("limit").GetString());
        Assert.Empty((await ConsoleRig.Get(rig.Owner, "/v1/admit/leases")).GetProperty("leases").EnumerateArray());
    }

    [Theory]
    [InlineData("{\"class\":\"gpu\"}")]
    [InlineData("{\"width_cores\":0}")]
    [InlineData("{\"width_cores\":2,\"min_cores\":3}")]
    [InlineData("{\"request_mb\":-1}")]
    [InlineData("{\"ttl_seconds\":0}")]
    [InlineData("[1]")]
    [InlineData("{nope")]
    public async Task A_body_that_cannot_work_is_a_bad_request_and_takes_nothing(string body)
    {
        await using var rig = await RigAsync(cpus: 4);

        var response = await rig.Owner.PostAsync("/v1/admit/leases", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty((await ConsoleRig.Get(rig.Owner, "/v1/admit/leases")).GetProperty("leases").EnumerateArray());
    }

    [Fact]
    public async Task An_account_key_is_refused_on_every_lease_route()
    {
        await using var rig = await RigAsync(cpus: 4, accounts: [new AccountSettings("alice", Driven: true, AllowServerCredential: true)]);
        var alice = rig.As("alice");

        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostAsJsonAsync("/v1/admit/leases", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await ConsoleRig.Status(alice, "/v1/admit/leases"));
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.DeleteAsync("/v1/admit/leases/x")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostAsync("/v1/admit/leases/x/renew", null)).StatusCode);
    }
}
