using System.Text.Json;
using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;

namespace Chargehand.Tests;

/// <summary>Every row <c>GET /v1/prices</c> serves has every field ADR 0110 names: a consumer that rejects a short row rejects the whole table.</summary>
public class PriceRowContractTests
{
    private const string Sheet = """
        {
          "babbage-test": {"mode": "completion", "source": "https://vendor.example/pricing", "input_cost_per_token": 4e-07, "output_cost_per_token": 4e-07},
          "claude-test-9": {"mode": "chat", "source": "https://vendor.example/pricing", "input_cost_per_token": 2e-06, "output_cost_per_token": 1e-05,
            "cache_read_input_token_cost": 2e-07, "cache_creation_input_token_cost": 2.5e-06,
            "input_cost_per_token_above_100k_tokens": 4e-06, "output_cost_per_token_above_100k_tokens": 2e-05},
          "gpt-test": {"mode": "chat", "source": "https://openai.example/pricing", "input_cost_per_token": 1e-06, "output_cost_per_token": 4e-06,
            "cache_read_input_token_cost": 1e-07}
        }
        """;

    private static readonly string[] Fields = ["id", "match", "input", "output", "cache_write", "cache_write_1h", "cache_read", "source_url", "as_of"];

    private static readonly string[] TierFields = ["over_tokens", "input", "output", "cache_write", "cache_write_1h", "cache_read"];

    private static void AssertComplete(string json)
    {
        using var doc = JsonDocument.Parse(json);
        foreach (var row in doc.RootElement.GetProperty("models").EnumerateArray())
        {
            foreach (var f in Fields)
                Assert.True(row.TryGetProperty(f, out _), $"{row.GetProperty("id").GetString()} has no {f}");
            Assert.NotEmpty(row.GetProperty("match").EnumerateArray());
            if (row.TryGetProperty("long_prompt", out var tier))
                foreach (var f in TierFields)
                    Assert.True(tier.TryGetProperty(f, out _), $"{row.GetProperty("id").GetString()} long_prompt has no {f}");
        }
    }

    [Fact]
    public void The_shipped_seed_serves_every_contract_field()
    {
        AssertComplete(PriceCatalog.Shipped.Json);
    }

    [Fact]
    public void A_datasheet_only_row_serves_a_match_of_its_own_id_and_a_one_hour_write()
    {
        var catalog = PriceCatalog.Parse(File.ReadAllText(Repo.Path("prices", "models.json")));
        catalog.Refresh(PriceDatasheet.Parse(Sheet, "2026-12-14"), new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero));

        AssertComplete(catalog.Json);
        using var doc = JsonDocument.Parse(catalog.Json);
        var rows = doc.RootElement.GetProperty("models").EnumerateArray().ToDictionary(r => r.GetProperty("id").GetString()!);
        Assert.Equal("^babbage-test$", rows["babbage-test"].GetProperty("match")[0].GetString());
        Assert.Equal(rows["claude-test-9"].GetProperty("cache_write").GetDecimal(), rows["claude-test-9"].GetProperty("cache_write_1h").GetDecimal());
    }

    [Fact]
    public void The_persisted_refresh_file_keeps_the_datasheet_rows_as_given()
    {
        var catalog = PriceCatalog.Parse(File.ReadAllText(Repo.Path("prices", "models.json")));
        catalog.Refresh(PriceDatasheet.Parse(Sheet, "2026-12-14"), new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero));

        using var doc = JsonDocument.Parse(catalog.RefreshedJson());
        var row = doc.RootElement.GetProperty("models").EnumerateArray().Single(r => r.GetProperty("id").GetString() == "babbage-test");
        Assert.False(row.TryGetProperty("match", out _));
        Assert.False(row.TryGetProperty("cache_write_1h", out _));
    }
}
