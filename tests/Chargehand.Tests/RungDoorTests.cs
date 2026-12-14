using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chargehand.Tests;

/// <summary>The engine rung decided in chargehand: <c>POST /v1/route/rung</c> over the data held by <c>/v1/route/rungs</c> (the board's router, moved here).</summary>
public class RungDoorTests
{
    private static readonly string[] Work = ["work"];
    private static readonly string[] Chore = ["chore"];

    private static readonly object Data = new
    {
        classes = new Dictionary<string, object>
        {
            ["build"] = new { chain = new[] { "sonnet" }, prefixes = new[] { "build" } },
            ["read"] = new { chain = new[] { "haiku" }, free_task = "ask", free_first = true, prefixes = new[] { "read" } },
            ["design"] = new { chain = new[] { "opus" }, tag = "design", prefixes = new[] { "design" } },
        },
        route = new { default_class = "build", read_only_class = "read", build_verbs = new[] { "fix", "add" }, read_only = new[] { "what is" }, order = new[] { "design", "read", "build" } },
        kinds = new Dictionary<string, object> { ["triage"] = new { model_class = "read", data = "public" } },
        rules = new[] { "use haiku for #chore" },
    };

    private static async Task<ConsoleRig> Start()
    {
        var rig = await ConsoleRig.StartAsync(stateDirectory: true);
        Assert.Equal(HttpStatusCode.OK, (await rig.Owner.PutAsJsonAsync("/v1/route/rungs", Data)).StatusCode);
        return rig;
    }

    private static async Task<JsonElement> Decide(HttpClient http, object ask)
    {
        var res = await http.PostAsJsonAsync("/v1/route/rung", ask);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task A_read_goes_to_the_free_model_and_a_work_item_never_does()
    {
        await using var rig = await Start();

        var free = await Decide(rig.Owner, new { title = "read: what changed in the log" });
        Assert.Equal(("free", "read", "ask", "private"), (free.GetProperty("engine").GetString(), free.GetProperty("class").GetString(), free.GetProperty("free_task").GetString(), free.GetProperty("tier").GetString()));

        var work = await Decide(rig.Owner, new { title = "read: what changed in the log", tags = Work });
        Assert.Equal("haiku", work.GetProperty("engine").GetString());
        Assert.Contains("never go to a hosted free model", work.GetProperty("why").GetString());
        Assert.Equal("refused-by-fence", work.GetProperty("fallback").GetProperty("why").GetString());
    }

    [Fact]
    public async Task A_pin_wins_a_tagged_class_is_opus_and_a_kind_names_the_class_and_the_data_tier()
    {
        await using var rig = await Start();

        var pinned = await Decide(rig.Owner, new { title = "build: x", pin = "opus" });
        Assert.Equal(("opus", "override", true), (pinned.GetProperty("engine").GetString(), pinned.GetProperty("by").GetString(), pinned.GetProperty("pinned").GetBoolean()));

        var design = await Decide(rig.Owner, new { title = "design: the new door" });
        Assert.Equal(("opus", "design"), (design.GetProperty("engine").GetString(), design.GetProperty("class").GetString()));

        var kind = await Decide(rig.Owner, new { title = "sort these", kind = "triage" });
        Assert.Equal(("free", "read", "public"), (kind.GetProperty("engine").GetString(), kind.GetProperty("class").GetString(), kind.GetProperty("tier").GetString()));
    }

    [Fact]
    public async Task What_an_outcome_taught_steps_the_class_up_and_zero_clears_it()
    {
        await using var rig = await Start();

        var set = await rig.Owner.PostAsJsonAsync("/v1/route/rungs/up", new { @class = "read", steps = 1 });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var up = await Decide(rig.Owner, new { title = "read: the log" });
        Assert.Equal(("haiku", "learned", 1), (up.GetProperty("engine").GetString(), up.GetProperty("by").GetString(), up.GetProperty("steps").GetInt32()));

        await rig.Owner.PostAsJsonAsync("/v1/route/rungs/up", new { key = "class:read", steps = 0 });
        Assert.Equal("free", (await Decide(rig.Owner, new { title = "read: the log" })).GetProperty("engine").GetString());
    }

    [Fact]
    public async Task An_intake_rule_in_the_owners_words_decides_for_its_tag()
    {
        await using var rig = await Start();

        var chore = await Decide(rig.Owner, new { title = "build: tidy", tags = Chore });
        Assert.Equal(("haiku", "rules"), (chore.GetProperty("engine").GetString(), chore.GetProperty("by").GetString()));
        Assert.Contains("intake rule", chore.GetProperty("why").GetString());

        Assert.Equal("sonnet", (await Decide(rig.Owner, new { title = "build: tidy" })).GetProperty("engine").GetString());
    }

    [Fact]
    public async Task A_bad_pin_a_bad_body_and_no_data_are_refused_and_the_data_reads_back()
    {
        await using var rig = await ConsoleRig.StartAsync(stateDirectory: true);
        Assert.Equal(HttpStatusCode.Conflict, (await rig.Owner.PostAsJsonAsync("/v1/route/rung", new { title = "x" })).StatusCode);

        await rig.Owner.PutAsJsonAsync("/v1/route/rungs", Data);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Owner.PostAsJsonAsync("/v1/route/rung", new { title = "x", pin = "gpt" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.Owner.PostAsJsonAsync("/v1/route/rungs/up", new { steps = 1 })).StatusCode);
        var back = await ConsoleRig.Get(rig.Owner, "/v1/route/rungs");
        Assert.Equal("use haiku for #chore", back.GetProperty("rules")[0].GetString());
    }
}
