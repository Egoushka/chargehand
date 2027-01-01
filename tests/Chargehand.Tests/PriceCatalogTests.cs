using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary>The one price table (ADR 0110): <c>prices/models.json</c>.</summary>
public class PriceCatalogTests
{
    private static decimal? Usd(string model, TokenCounts t) => new PriceTable(PriceCatalog.Shipped).PriceUsd(model, t);

    [Fact]
    public void The_file_on_disk_is_what_the_build_embeds_and_the_route_serves()
    {
        // The route serves the seed rows plus refreshed_at and seed_as_of (null until a refresh): the same rows as the file, in the same order.
        var seed = PriceCatalog.Parse(File.ReadAllText(Repo.Path("prices", "models.json")));
        var served = PriceCatalog.Parse(PriceCatalog.Parse(File.ReadAllText(Repo.Path("prices", "models.json"))).Json);
        Assert.Equal(seed.Keys, PriceCatalog.Shipped.Keys);
        Assert.All(seed, kv => Assert.Equal(kv.Value, PriceCatalog.Shipped[kv.Key]));
        Assert.Equal(seed.Keys, served.Keys);
        Assert.All(seed, kv => Assert.Equal(kv.Value, served[kv.Key]));
        using var doc = System.Text.Json.JsonDocument.Parse(seed.Json);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, doc.RootElement.GetProperty("refreshed_at").ValueKind);
        Assert.False(string.IsNullOrEmpty(doc.RootElement.GetProperty("seed_as_of").GetString()));
    }

    [Fact]
    public void Every_speech_engine_row_has_a_source_and_a_date()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(PriceCatalog.Shipped.Json);
        foreach (var e in doc.RootElement.GetProperty("engines").EnumerateArray())
        {
            Assert.False(string.IsNullOrEmpty(e.GetProperty("source_url").GetString()));
            Assert.False(string.IsNullOrEmpty(e.GetProperty("as_of").GetString()));
        }
    }

    [Fact]
    public void Every_row_has_a_source_and_a_date_and_a_row_without_either_is_refused()
    {
        Assert.NotEmpty(PriceCatalog.Shipped);
        const string row = """{"id":"x","match":["x"],"input":1,"output":2,"cache_write":1,"cache_read":0.1""";
        Assert.Throws<InvalidDataException>(() => PriceCatalog.Parse("""{"schema":"prices/v1","models":[""" + row + "}]}"));
        Assert.Throws<InvalidDataException>(() => PriceCatalog.Parse("""{"schema":"prices/v1","models":[""" + row + ""","source_url":"https://x.example"}]}"""));
        Assert.Single(PriceCatalog.Parse("""{"schema":"prices/v1","models":[""" + row + ""","source_url":"https://x.example","as_of":"2026-01-01"}]}"""));
    }

    [Fact]
    public void Every_claude_row_matches_the_provider_pricing_page_and_carries_its_read_date()
    {
        // Read from https://platform.claude.com/docs/en/about-claude/pricing on 2027-01-01 through periscope.
        const string readDate = "2027-01-01";
        var expected = new Dictionary<string, (decimal Input, decimal Output, decimal CacheWrite, decimal CacheWrite1h, decimal CacheRead)>
        {
            ["claude-fable-5-2"] = (8, 40, 10, 16, 0.2m),
            ["claude-fable-5-1"] = (10, 50, 12.5m, 20, 0.25m),
            ["claude-fable-5"] = (10, 50, 12.5m, 20, 1),
            ["claude-opus-5-6"] = (4, 20, 5, 8, 0.2m),
            ["claude-opus-5-5"] = (4, 20, 5, 8, 0.2m),
            ["claude-opus-5"] = (5, 25, 6.25m, 10, 0.5m),
            ["claude-opus-4-5-to-4-8"] = (5, 25, 6.25m, 10, 0.5m),
            ["claude-opus-4-1-and-4"] = (15, 75, 18.75m, 30, 1.5m),
            ["claude-sonnet-5-6"] = (2, 10, 2.5m, 4, 0.1m),
            ["claude-sonnet-5-5"] = (2, 10, 2.5m, 4, 0.1m),
            ["claude-sonnet-5"] = (2, 10, 2.5m, 4, 0.2m),
            ["claude-sonnet-4"] = (3, 15, 3.75m, 6, 0.3m),
            ["claude-haiku-5-5"] = (0.1m, 0.5m, 0.125m, 0.2m, 0.01m),
            ["claude-haiku-4-5"] = (1, 5, 1.25m, 2, 0.1m)
        };
        using var doc = System.Text.Json.JsonDocument.Parse(PriceCatalog.Shipped.Json);
        var rows = doc.RootElement.GetProperty("models").EnumerateArray()
            .Where(r => r.GetProperty("id").GetString()!.StartsWith("claude-", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(expected.Keys.Order(), rows.Select(r => r.GetProperty("id").GetString()!).Order());
        foreach (var row in rows)
        {
            var id = row.GetProperty("id").GetString()!;
            var want = expected[id];
            Assert.Equal(want.Input, row.GetProperty("input").GetDecimal());
            Assert.Equal(want.Output, row.GetProperty("output").GetDecimal());
            Assert.Equal(want.CacheWrite, row.GetProperty("cache_write").GetDecimal());
            Assert.Equal(want.CacheWrite1h, row.GetProperty("cache_write_1h").GetDecimal());
            Assert.Equal(want.CacheRead, row.GetProperty("cache_read").GetDecimal());
            Assert.Equal("https://platform.claude.com/docs/en/about-claude/pricing", row.GetProperty("source_url").GetString());
            Assert.Equal(readDate, row.GetProperty("as_of").GetString());
        }
        var tier = rows.Single(r => r.GetProperty("id").GetString() == "claude-haiku-5-5").GetProperty("long_prompt");
        Assert.Equal(100000, tier.GetProperty("over_tokens").GetInt32());
        Assert.Equal(0.5m, tier.GetProperty("input").GetDecimal());
        Assert.Equal(2.5m, tier.GetProperty("output").GetDecimal());
        Assert.Equal(0.625m, tier.GetProperty("cache_write").GetDecimal());
        Assert.Equal(1m, tier.GetProperty("cache_write_1h").GetDecimal());
        Assert.Equal(0.05m, tier.GetProperty("cache_read").GetDecimal());
    }

    [Theory]
    [InlineData("claude-opus-5-6", 4, 20)]
    [InlineData("claude-sonnet-5-6", 2, 10)]
    [InlineData("anthropic/claude-sonnet-5-6", 2, 10)]
    [InlineData("claude-opus-5-5", 4, 20)]
    [InlineData("anthropic/claude-sonnet-5-5", 2, 10)]
    [InlineData("sonnet[1m]", 2, 10)]
    [InlineData("opus", 4, 20)]
    [InlineData("claude-opus-4-8", 5, 25)]
    [InlineData("claude-opus-4-1-20250805", 15, 75)]
    [InlineData("claude-sonnet-4-6", 3, 15)]
    [InlineData("claude-haiku-4-5", 1, 5)]
    [InlineData("claude-fable-5-2", 8, 40)]
    [InlineData("bifrost/opencode-go-plan/deepseek-v4.1-flash", 0.30, 1.20)]
    [InlineData("deepseek-api/deepseek-flash", 0.30, 1.20)]
    [InlineData("gemini/gemini-3.1-pro-preview", 2, 12)]
    [InlineData("openrouter/deepseek/deepseek-v4.1-flash-1214", 0.15, 0.60)]
    [InlineData("opencode-go-plan/hy4-flash", 0.07, 0.281)]
    [InlineData("commandcode/zai-org/GLM-5.4", 1.4, 4.4)]
    [InlineData("commandcode/moonshotai/Kimi-K3.1-Pro", 2, 10)]
    public void A_model_id_or_alias_finds_the_first_matching_row(string model, decimal input, decimal output)
    {
        Assert.True(PriceCatalog.Shipped.TryGetValue(model, out var p));
        Assert.Equal((input, output), (p!.Input, p.Output));
    }

    [Fact]
    public void A_total_over_many_requests_is_priced_at_base_rates_and_one_long_request_at_the_tier()
    {
        var table = new PriceTable(PriceCatalog.Shipped);
        var total = new TokenCounts(500, 200, 0, 300_000, 0); // 30 requests of 10k each: no request is over the tier
        Assert.Equal((500 * 0.1m + 200 * 0.5m + 300_000 * 0.01m) / 1_000_000m, table.PriceUsd("claude-haiku-5-5", total));
        Assert.Equal((500 * 0.5m + 200 * 2.5m + 300_000 * 0.05m) / 1_000_000m, table.PriceRequestUsd("claude-haiku-5-5", total));
    }

    [Theory]
    [InlineData("anthropic/claude-opus-4.5", 5)]
    [InlineData("claude-opus-4-1-20250805", 15)]
    [InlineData("claude-opus-4-20250514", 15)]
    [InlineData("anthropic/claude-sonnet-5.5", 2)]
    [InlineData("claude-haiku-5.5", 0.1)]
    public void A_dotted_id_finds_the_same_row_as_the_hyphenated_one(string model, decimal input)
    {
        Assert.True(PriceCatalog.Shipped.TryGetValue(model, out var p));
        Assert.Equal(input, p!.Input);
    }

    [Fact]
    public void An_opus_4_minor_the_table_does_not_list_is_unknown_not_the_4_1_price()
    {
        Assert.False(PriceCatalog.Shipped.TryGetValue("claude-opus-4-10", out _));
    }

    [Fact]
    public void The_free_hy4_flash_route_does_not_take_the_paid_price()
    {
        Assert.False(PriceCatalog.Shipped.TryGetValue("opencode/hy4-flash-free", out _));
    }

    [Fact]
    public void A_model_with_no_row_is_unknown_not_free()
    {
        Assert.Null(Usd("provider/some-open-model", new TokenCounts(1000, 1000, 0, 0, 0)));
    }

    /// <summary>The same usage priced by wheelhouse's daemon must give the same number: the vectors are also in wheelhouse's tests (docs/adr/0110).</summary>
    [Theory]
    [InlineData("claude-sonnet-5-5", 1_000_000, 100_000, 0, 500_000, 200_000, "3.55")]
    [InlineData("claude-haiku-5-5", 50_000, 10_000, 0, 20_000, 10_000, "0.01145")]
    [InlineData("claude-haiku-5-5", 150_000, 10_000, 0, 20_000, 10_000, "0.10725")]
    public void Parity_vectors_cost_the_same_number_in_every_consumer(string model, long input, long output, long reasoning, long read, long write, string usd)
    {
        Assert.Equal(decimal.Parse(usd, System.Globalization.CultureInfo.InvariantCulture), new PriceTable(PriceCatalog.Shipped).PriceRequestUsd(model, new TokenCounts(input, output, reasoning, read, write)));
    }
}
