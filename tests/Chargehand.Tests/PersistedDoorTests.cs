using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chargehand.Tests;

/// <summary>What the rung and plan doors keep across a restart: a caller that uploaded once must not have to upload again after a deploy (it saw design: answer opus until it did).</summary>
public class PersistedDoorTests
{
    private static readonly DateTimeOffset Began = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

    private static readonly object Rungs = new
    {
        classes = new Dictionary<string, object>
        {
            ["build"] = new { chain = new[] { "sonnet" }, prefixes = new[] { "build" } },
            ["design"] = new { chain = new[] { "sonnet" }, tag = "design", prefixes = new[] { "design" } },
        },
        route = new { default_class = "build", build_verbs = new[] { "fix" }, order = new[] { "design", "build" } },
    };

    private static async Task<TestServer> Boot(string state, ManualTimeProvider clock)
    {
        clock.Advance(Began - clock.GetUtcNow());
        return await TestServer.StartAsync(new ScriptedRuntime(Runs.DraftReply), clock: clock, tweak: (_, s) => s with { StateDirectory = state });
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode} {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    [Fact]
    public async Task Uploaded_rung_data_answers_at_once_after_a_restart()
    {
        using var dir = new TempDir();
        var state = Path.Combine(dir.Path, "state");
        await using (var first = await Boot(state, new ManualTimeProvider()))
            Assert.Equal(HttpStatusCode.OK, (await first.Http.PutAsJsonAsync("/v1/route/rungs", Rungs)).StatusCode);

        await using var second = await Boot(state, new ManualTimeProvider());
        var design = await Json(await second.Http.PostAsJsonAsync("/v1/route/rung", new { title = "design: x" }));

        Assert.Equal(("sonnet", "design"), (design.GetProperty("engine").GetString(), design.GetProperty("class").GetString()));
    }

    [Fact]
    public async Task An_unreadable_rung_file_is_kept_aside_not_overwritten()
    {
        using var dir = new TempDir();
        var state = Path.Combine(dir.Path, "state");
        Directory.CreateDirectory(state);
        await File.WriteAllTextAsync(Path.Combine(state, "route-rungs.json"), "{ not json");

        await using var server = await Boot(state, new ManualTimeProvider());
        var read = await server.Http.GetAsync("/v1/route/rungs");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal("{ not json", await File.ReadAllTextAsync(Path.Combine(state, "route-rungs.json.bad")));
    }

    [Fact]
    public async Task The_plan_hold_keeps_the_last_reading_and_the_owners_knob_and_says_how_old_it_is()
    {
        using var dir = new TempDir();
        var state = Path.Combine(dir.Path, "state");
        var resets = (Began + TimeSpan.FromHours(5)).ToUnixTimeMilliseconds();
        var reading = new { windows = new[] { new { id = "five_hour", used = 0.6, resets_at = resets } }, pause_percent = 50 };
        await using (var first = await Boot(state, new ManualTimeProvider()))
        {
            var posted = await Json(await first.Http.PostAsJsonAsync("/v1/admit/plan", reading));
            Assert.True(posted.GetProperty("start").GetProperty("wait").GetBoolean());
            Assert.Equal(0, posted.GetProperty("age_seconds").GetInt64());
        }

        var clock = new ManualTimeProvider();
        await using var second = await Boot(state, clock);
        clock.Advance(TimeSpan.FromMinutes(10));
        var after = await Json(await second.Http.GetAsync("/v1/admit/plan"));

        Assert.True(after.GetProperty("start").GetProperty("wait").GetBoolean());
        Assert.Equal(50, after.GetProperty("pause_percent").GetDouble());
        Assert.Equal(600, after.GetProperty("age_seconds").GetInt64());
        Assert.Equal(Began.ToUnixTimeSeconds(), after.GetProperty("updated").GetInt64());
    }

    [Fact]
    public async Task A_plan_file_that_cannot_be_read_is_set_aside_and_the_door_answers_no_hold()
    {
        using var dir = new TempDir();
        var state = Path.Combine(dir.Path, "state");
        Directory.CreateDirectory(state);
        await File.WriteAllTextAsync(Path.Combine(state, "plan-reading.json"), "[1,2");

        await using var server = await Boot(state, new ManualTimeProvider());
        var now = await Json(await server.Http.GetAsync("/v1/admit/plan"));

        Assert.False(now.GetProperty("start").GetProperty("wait").GetBoolean());
        Assert.True(File.Exists(Path.Combine(state, "plan-reading.json.bad")));
    }
}
