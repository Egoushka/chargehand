using System.Net;
using Chargehand.Kernel;
using Chargehand.Modules.Ledger.Api;
using Chargehand.Server;

namespace Chargehand.Tests;

/// <summary>The price table refreshes itself from a live datasheet (ADR 0110, amendment): a model nobody listed becomes priced without a release.</summary>
public class PriceRefreshTests
{
    private const string Sheet = """
        {
          "sample_spec": {"mode": "chat"},
          "claude-test-9": {"mode": "chat", "source": "https://vendor.example/pricing", "input_cost_per_token": 2e-06, "output_cost_per_token": 1e-05,
            "cache_read_input_token_cost": 2e-07, "cache_creation_input_token_cost": 2.5e-06, "cache_creation_input_token_cost_above_1hr": 4e-06,
            "input_cost_per_token_above_100k_tokens": 4e-06, "output_cost_per_token_above_100k_tokens": 2e-05},
          "us.anthropic.claude-test-9": {"mode": "chat", "source": "https://aws.example/", "input_cost_per_token": 9e-06, "output_cost_per_token": 9e-05},
          "anthropic.claude-test-8": {"mode": "chat", "source": "https://aws.example/", "input_cost_per_token": 9e-06, "output_cost_per_token": 9e-05},
          "bedrock/claude-test-7": {"mode": "chat", "source": "https://aws.example/", "input_cost_per_token": 9e-06, "output_cost_per_token": 9e-05},
          "claude-test-6:0": {"mode": "chat", "source": "https://aws.example/", "input_cost_per_token": 9e-06, "output_cost_per_token": 9e-05},
          "claude-no-source": {"mode": "chat", "input_cost_per_token": 1e-06, "output_cost_per_token": 2e-06},
          "text-embedding-x": {"mode": "embedding", "source": "https://vendor.example/", "input_cost_per_token": 1e-07},
          "gpt-test": {"mode": "chat", "source": "https://openai.example/pricing", "input_cost_per_token": 1e-06, "output_cost_per_token": 4e-06}
        }
        """;

    private static PriceCatalog Fresh() => PriceCatalog.Parse(File.ReadAllText(Repo.Path("prices", "models.json")));

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_model_the_seed_never_listed_is_priced_after_one_refresh()
    {
        var catalog = Fresh();
        var table = new PriceTable(catalog);
        var tokens = new TokenCounts(1_000_000, 1_000_000, 0, 0, 0);
        Assert.Null(table.PriceUsd("claude-test-9", tokens));

        var changes = catalog.Refresh(PriceDatasheet.Parse(Sheet, "2026-12-14"), Now);

        Assert.Equal(12m, table.PriceUsd("claude-test-9", tokens));
        Assert.Equal(5m, table.PriceUsd("gpt-test", tokens));
        Assert.Contains(changes, c => c.Id == "claude-test-9" && c.Old is null);
        Assert.Equal(Now, catalog.RefreshedAt);
        using var doc = System.Text.Json.JsonDocument.Parse(catalog.Json);
        Assert.Equal("2026-12-14T09:00:00.0000000Z", doc.RootElement.GetProperty("refreshed_at").GetString());
        var row = doc.RootElement.GetProperty("models").EnumerateArray().Single(m => m.GetProperty("id").GetString() == "claude-test-9");
        Assert.Equal("https://vendor.example/pricing", row.GetProperty("source_url").GetString());
        Assert.Equal("2026-12-14", row.GetProperty("as_of").GetString());
    }

    [Fact]
    public void A_row_without_a_source_a_prefixed_key_and_a_non_token_mode_stay_unknown()
    {
        var ids = PriceDatasheet.Parse(Sheet, "2026-12-14").Select(r => r.Id).ToList();
        Assert.Equal(["claude-test-9", "gpt-test"], ids);
    }

    [Fact]
    public void The_long_prompt_tier_and_the_one_hour_cache_write_come_from_the_datasheet()
    {
        var price = PriceDatasheet.Parse(Sheet, "2026-12-14").Single(r => r.Id == "claude-test-9").Price;
        Assert.Equal(new ModelPrice(2m, 10m, 0.2m, 2.5m, 4m, new LongPromptPrice(100_000, 4m, 20m, 0.2m, 2.5m, 4m)), price);
    }

    [Fact]
    public void A_changed_price_is_reported_with_the_old_and_the_new_one()
    {
        var catalog = Fresh();
        catalog.Refresh(PriceDatasheet.Parse(Sheet, "2026-12-14"), Now);
        var cheaper = Sheet.Replace("\"input_cost_per_token\": 2e-06", "\"input_cost_per_token\": 1e-06");
        var changes = catalog.Refresh(PriceDatasheet.Parse(cheaper, "2026-12-15"), Now.AddDays(1));
        var c = Assert.Single(changes);
        Assert.Equal("claude-test-9", c.Id);
        Assert.Equal(2m, c.Old!.Input);
        Assert.Equal(1m, c.New.Input);
    }

    [Fact]
    public void A_refresh_agrees_with_the_seed_except_where_a_difference_is_named_here()
    {
        // The datasheet as recorded for the seed's own models (first-party rows, 2026-12-13).
        var recorded = File.ReadAllText(Repo.Path("tests", "fixtures", "price-datasheet.json"));
        var catalog = Fresh();
        var seed = Fresh().ToDictionary(kv => kv.Key, kv => kv.Value);
        var changes = catalog.Refresh(PriceDatasheet.Parse(recorded, "2026-12-13"), Now);
        var differing = changes.Where(c => c.Old is not null).Select(c => c.Id).Order().ToList();
        Assert.Equal(KnownDifferences, differing);
        Assert.All(seed, kv => Assert.True(catalog.ContainsKey(kv.Key)));
    }

    /// <summary>Seed rows whose price the datasheet states differently (the datasheet wins; the seed is only the offline start). Filled from the first run's output.</summary>
    private static readonly string[] KnownDifferences = [];

    [Fact]
    public async Task A_failed_or_garbled_fetch_keeps_the_previous_prices_and_says_so()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var lines = new List<string>();
        var answer = Sheet;
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, lines.Add, new FixedClock(Now));

        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        Assert.True(catalog.ContainsKey("claude-test-9"));
        Assert.True(File.Exists(Path.Combine(dir, "prices.json")));
        var at = catalog.RefreshedAt;

        answer = "<html>not json</html>";
        var (kept, due) = await refresher.RefreshOnceAsync(state, CancellationToken.None);
        Assert.True(catalog.ContainsKey("claude-test-9"));
        Assert.Equal(at, catalog.RefreshedAt);
        Assert.Contains(lines, l => l.Contains("kept the previous prices"));
        Assert.Equal(state, kept);
        Assert.True(due > Now);
    }

    [Fact]
    public async Task The_last_good_copy_is_restored_at_start_with_its_age()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        using var http = new HttpClient(new Stub(() => Sheet));
        var first = Fresh();
        await new PriceRefresher(first, new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new FixedClock(Now)).RefreshOnceAsync(null, CancellationToken.None);

        var restarted = Fresh();
        using var down = new HttpClient(new Stub(() => throw new HttpRequestException("offline")));
        var lines = new List<string>();
        var refresher = new PriceRefresher(restarted, new PriceRefreshSettings("https://datasheet.example/x", dir), down, lines.Add, new FixedClock(Now.AddDays(1)));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await refresher.StartAsync(cts.Token);
        await refresher.StopAsync(CancellationToken.None);

        Assert.True(restarted.ContainsKey("claude-test-9"));
        Assert.Equal(Now, restarted.RefreshedAt);
    }

    [Fact]
    public async Task A_row_the_datasheet_stops_listing_keeps_its_last_price_and_date()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var answer = Sheet;
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new FixedClock(Now));
        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        answer = """{"gpt-test": {"mode": "chat", "source": "https://openai.example/pricing", "input_cost_per_token": 1e-06, "output_cost_per_token": 4e-06}}""";
        await refresher.RefreshOnceAsync(state, CancellationToken.None);
        Assert.True(catalog.ContainsKey("claude-test-9"));
    }

    [Fact]
    public void An_unknown_model_is_announced_once_and_stays_unknown_not_free()
    {
        var catalog = Fresh();
        var seen = new List<string>();
        catalog.Unknown += seen.Add;
        Assert.False(catalog.ContainsKey("brand-new-model"));
        Assert.False(catalog.ContainsKey("brand-new-model"));
        Assert.Equal(["brand-new-model"], seen);
        Assert.Null(new PriceTable(catalog).PriceUsd("brand-new-model", new TokenCounts(10, 10, 0, 0, 0)));
    }

    [Fact]
    public void The_schedule_follows_the_data_and_has_no_interval_of_its_own()
    {
        var took = TimeSpan.FromSeconds(3);
        var s = PriceRefreshSchedule.Next(null, changed: true, Now, took);
        Assert.Equal(took, s.Wait);
        s = PriceRefreshSchedule.Next(s, changed: false, Now.AddSeconds(3), took);
        s = PriceRefreshSchedule.Next(s, changed: false, Now.AddSeconds(9), took);
        Assert.Equal(took * 4, s.Wait);
        // A change after two days sets the rhythm: that gap, and no longer, however long nothing changes after it.
        s = PriceRefreshSchedule.Next(s, changed: true, Now.AddDays(2), took);
        Assert.Equal(TimeSpan.FromDays(2), s.ChangeGap);
        Assert.Equal(TimeSpan.FromDays(2), s.Wait);
        s = PriceRefreshSchedule.Next(s, changed: false, Now.AddDays(4), took);
        Assert.Equal(TimeSpan.FromDays(2), s.Wait);
    }

    private sealed class Stub(Func<string> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body()) });
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
