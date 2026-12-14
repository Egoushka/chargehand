using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Chargehand.Modules.Accounts.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>The plan-window hold (<c>POST /v1/admit/plan</c>): the decision wheelhouse's usage governor used to make, from the readings the caller posts.</summary>
public class PlanHoldTests
{
    private static readonly DateTimeOffset Began = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Five = TimeSpan.FromHours(5);

    private sealed class Rig
    {
        public ManualTimeProvider Clock { get; } = new();

        public PlanHold Hold { get; }

        public Rig()
        {
            Clock.Advance(Began - Clock.GetUtcNow());
            Hold = new PlanHold(Clock);
        }

        /// <summary>The window began at <see cref="Began"/>; a read at <paramref name="minutes"/> into it finds <paramref name="used"/> spent.</summary>
        public PlanState Read(int minutes, double used, IReadOnlyList<PlanSession>? sessions = null, double? pause = null, bool? lifted = null)
        {
            Clock.Advance(Began.AddMinutes(minutes) - Clock.GetUtcNow());
            var windows = new[] { new PlanWindow("five_hour", used, (Began + Five).ToUnixTimeMilliseconds()) };
            return Hold.Take(new PlanReading(windows, sessions, pause is not null, pause, lifted, new Dictionary<string, double>(), null));
        }
    }

    private static PlanSession Working(string id) => new(id, true, false, false, 0);

    [Fact]
    public void Before_any_reading_nothing_is_held()
    {
        var rig = new Rig();

        var state = rig.Hold.Take(new PlanReading([], null, false, null, null, new Dictionary<string, double>(), null));

        Assert.Equal(PlanLevel.Ok, state.Level);
        Assert.False(state.Start.Wait);
        Assert.False(state.Urgent.Wait);
    }

    [Fact]
    public void A_window_spending_at_a_pace_that_runs_it_dry_holds_a_start_but_not_an_urgent_one()
    {
        var rig = new Rig();
        PlanState state = null!;
        foreach (var (minutes, used) in new[] { (60, 0.40), (65, 0.43), (70, 0.46), (75, 0.49) })
            state = rig.Read(minutes, used);

        Assert.Equal(PlanLevel.Hold, state.Level);
        Assert.True(state.Start.Wait);
        Assert.StartsWith("Usage hold: ", state.Start.Why);
        Assert.False(state.Urgent.Wait);
        Assert.Contains(state.Reasons, r => r.Rule == "five_hour_projection");
    }

    [Fact]
    public void A_window_on_a_slow_pace_holds_nothing()
    {
        var rig = new Rig();
        PlanState state = null!;
        foreach (var (minutes, used) in new[] { (60, 0.10), (65, 0.11), (70, 0.12) })
            state = rig.Read(minutes, used);

        Assert.Equal(PlanLevel.Ok, state.Level);
        Assert.False(state.Start.Wait);
        Assert.Equal(0.5, state.ProjectedFiveHour, 1);
    }

    [Fact]
    public void The_owners_pause_knob_holds_even_an_urgent_start_and_a_lift_does_not_undo_it()
    {
        var rig = new Rig();
        rig.Read(60, 0.10);

        var state = rig.Read(65, 0.45, pause: 40, lifted: true);

        Assert.Equal(PlanLevel.Hold, state.Level);
        Assert.True(state.Start.Wait);
        Assert.True(state.Urgent.Wait);
        Assert.Equal("five_hour_pause_percent", state.Reasons[0].Rule);
    }

    [Fact]
    public void A_lift_turns_the_derived_holds_off_and_says_so()
    {
        var rig = new Rig();
        PlanState state = null!;
        foreach (var (minutes, used) in new[] { (60, 0.40), (65, 0.43), (70, 0.46), (75, 0.49) })
            state = rig.Read(minutes, used, lifted: true);

        Assert.Equal(PlanLevel.Ok, state.Level);
        Assert.False(state.Start.Wait);
        Assert.Equal("owner_lift", state.Reasons[0].Rule);
        Assert.Contains(state.Reasons, r => r.Rule == "five_hour_projection");
    }

    [Fact]
    public void At_tight_a_start_waits_only_once_the_working_sessions_fill_what_the_room_carries()
    {
        var rig = new Rig();
        rig.Read(60, 0.40, [Working("a")]);

        var state = rig.Read(65, 0.43, [Working("a")]);

        Assert.Equal(PlanLevel.Tight, state.Level);
        Assert.Equal(1, state.Allowance);
        Assert.True(state.Start.Wait);
        Assert.StartsWith("Usage tight: 1 sessions working", state.Start.Why);
        Assert.False(state.Urgent.Wait);

        var idle = rig.Hold.Take(new PlanReading([], [], false, null, null, new Dictionary<string, double>(), null));
        Assert.False(idle.Start.Wait);
    }

    [Fact]
    public void A_new_window_starts_its_history_over()
    {
        var rig = new Rig();
        foreach (var (minutes, used) in new[] { (60, 0.40), (65, 0.43), (70, 0.46), (75, 0.49) })
            rig.Read(minutes, used);

        // the next window: use falls and the reset moves a whole length on
        rig.Clock.Advance(Began.AddMinutes(310) - rig.Clock.GetUtcNow());
        var windows = new[] { new PlanWindow("five_hour", 0.01, (Began + Five + Five).ToUnixTimeMilliseconds()) };
        var state = rig.Hold.Take(new PlanReading(windows, null, false, null, null, new Dictionary<string, double>(), null));

        Assert.Equal(PlanLevel.Ok, state.Level);
        Assert.False(state.Start.Wait);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(HttpClient client, object body)
    {
        var response = await client.PostAsJsonAsync("/v1/admit/plan", body);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    [Fact]
    public async Task The_door_takes_a_reading_answers_per_start_and_keeps_the_last_state()
    {
        await using var rig = await ConsoleRig.StartAsync();
        var first = await ConsoleRig.Get(rig.Owner, "/v1/admit/plan");
        Assert.Equal("ok", first.GetProperty("level").GetString());

        var resets = DateTimeOffset.UtcNow.AddHours(4).ToUnixTimeMilliseconds();
        var posted = await PostAsync(rig.Owner, new
        {
            windows = new object[] { new { id = "five_hour", used = 0.2, resets_at = resets }, new { id = "seven_day", used = 0.1, resets_at = DateTimeOffset.UtcNow.AddDays(5).ToUnixTimeMilliseconds() } },
            sessions = new object[] { new { id = "s1", working = true, has_wait = false, typing = false, updated_at = 1 } },
            pause_percent = (double?)null,
            lifted = false,
        });

        Assert.Equal(HttpStatusCode.OK, posted.Status);
        Assert.Equal("ok", posted.Body.GetProperty("level").GetString());
        Assert.False(posted.Body.GetProperty("start").GetProperty("wait").GetBoolean());
        Assert.Equal(1, posted.Body.GetProperty("working").GetInt32());
        var again = await ConsoleRig.Get(rig.Owner, "/v1/admit/plan");
        Assert.Equal(posted.Body.GetProperty("updated").GetInt64(), again.GetProperty("updated").GetInt64());
    }

    [Fact]
    public async Task The_door_refuses_a_malformed_body_and_an_account_key()
    {
        await using var rig = await ConsoleRig.StartAsync(accounts: [new AccountSettings("alice", Driven: true, AllowServerCredential: true)]);
        var bad = await PostAsync(rig.Owner, new { windows = new object[] { new { id = "five_hour", used = "much" } } });

        Assert.Equal(HttpStatusCode.BadRequest, bad.Status);
        var alice = rig.As("alice");
        Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostAsJsonAsync("/v1/admit/plan", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await ConsoleRig.Status(alice, "/v1/admit/plan"));
    }
}
