using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Chargehand.Tests;

/// <summary>The uploaded rung data decides every class's engine, tagged classes and engines beyond the ladder included, and an engine whose share is zero hands its classes to their next rung; a pin still wins.</summary>
public class RungShareTests
{
    private static object Data(double? opusShare = 0) => new
    {
        classes = new Dictionary<string, object>
        {
            ["build"] = new { chain = new[] { "sonnet" }, prefixes = new[] { "build" } },
            ["design"] = new { chain = new[] { "opus", "sonnet" }, tag = "design", prefixes = new[] { "design" } },
            ["gate"] = new { chain = new[] { "opus", "haiku" }, tag = "gate", prefixes = new[] { "gate" } },
            ["escalate"] = new { chain = new[] { "opus" }, tag = "escalate", prefixes = new[] { "escalate" } },
            ["ui-design"] = new { chain = new[] { "fable" }, prefixes = new[] { "ui-design" } },
        },
        route = new { default_class = "build", read_only_class = "build", build_verbs = new[] { "fix" }, order = new[] { "ui-design", "design", "gate", "escalate", "build" } },
        engines = new[] { "fable" },
        model_share = opusShare is { } share ? new Dictionary<string, double> { ["opus"] = share } : new Dictionary<string, double>(),
    };

    private static async Task<ConsoleRig> Start(double? opusShare = 0)
    {
        var rig = await ConsoleRig.StartAsync(stateDirectory: true);
        Assert.Equal(HttpStatusCode.OK, (await rig.Owner.PutAsJsonAsync("/v1/route/rungs", Data(opusShare))).StatusCode);
        return rig;
    }

    private static async Task<JsonElement> Decide(HttpClient http, object ask)
    {
        var res = await http.PostAsJsonAsync("/v1/route/rung", ask);
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{(int)res.StatusCode} {await res.Content.ReadAsStringAsync()}");
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string Engine(JsonElement d) => d.GetProperty("engine").GetString()!;

    [Fact]
    public async Task A_tagged_class_follows_its_uploaded_chain_and_an_opus_share_of_zero_moves_it_to_the_next_rung_with_the_reason()
    {
        await using var rig = await Start();

        var design = await Decide(rig.Owner, new { title = "design: page layout" });
        var gate = await Decide(rig.Owner, new { title = "gate: is this safe" });
        var escalate = await Decide(rig.Owner, new { title = "escalate: stuck" });

        Assert.Equal(("sonnet", "design"), (Engine(design), design.GetProperty("class").GetString()));
        Assert.Contains("opus is off by its share, so sonnet", design.GetProperty("why").GetString());
        Assert.Equal("haiku", Engine(gate));
        Assert.Equal("sonnet", Engine(escalate));
    }

    [Fact]
    public async Task A_pin_to_opus_still_returns_opus_while_its_share_is_zero()
    {
        await using var rig = await Start();

        var pinned = await Decide(rig.Owner, new { title = "design: page layout", pin = "opus" });

        Assert.Equal(("opus", "override", true), (Engine(pinned), pinned.GetProperty("by").GetString(), pinned.GetProperty("pinned").GetBoolean()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.5)]
    public async Task Opus_stays_on_without_a_share_of_zero_and_a_tagged_class_starts_on_the_first_engine_of_its_chain(double? share)
    {
        await using var rig = await Start(share);

        var design = await Decide(rig.Owner, new { title = "design: page layout" });
        var gate = await Decide(rig.Owner, new { title = "gate: is this safe" });

        Assert.Equal("opus", Engine(design));
        Assert.Equal("opus", Engine(gate));
        Assert.DoesNotContain("share", design.GetProperty("why").GetString());
    }

    [Fact]
    public async Task Ui_design_is_a_class_of_its_own_that_routes_to_fable_and_design_stays_apart()
    {
        await using var rig = await Start();

        var ui = await Decide(rig.Owner, new { title = "ui-design: page layout" });
        var plain = await Decide(rig.Owner, new { title = "design: page layout" });
        var pinned = await Decide(rig.Owner, new { title = "build: x", pin = "fable" });

        Assert.Equal(("fable", "ui-design"), (Engine(ui), ui.GetProperty("class").GetString()));
        Assert.Equal("design", plain.GetProperty("class").GetString());
        Assert.Equal(("fable", true), (Engine(pinned), pinned.GetProperty("pinned").GetBoolean()));
    }

    [Fact]
    public async Task An_engine_the_data_does_not_name_is_not_a_pin()
    {
        await using var rig = await ConsoleRig.StartAsync(stateDirectory: true);
        var withoutEngines = new { classes = new Dictionary<string, object> { ["build"] = new { chain = new[] { "sonnet" } } }, route = new { default_class = "build" } };
        await rig.Owner.PutAsJsonAsync("/v1/route/rungs", withoutEngines);

        var refused = await rig.Owner.PostAsJsonAsync("/v1/route/rung", new { title = "build: x", pin = "fable" });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task The_share_and_the_engines_are_kept_and_read_back_with_the_data()
    {
        await using var rig = await Start();

        var back = await ConsoleRig.Get(rig.Owner, "/v1/route/rungs");

        Assert.Equal(0, back.GetProperty("model_share").GetProperty("opus").GetDouble());
        Assert.Equal("fable", back.GetProperty("engines")[0].GetString());
    }
}
