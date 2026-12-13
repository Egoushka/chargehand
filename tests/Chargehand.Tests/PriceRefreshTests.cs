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

    [Theory]
    [InlineData("<html>not json</html>")]
    [InlineData("{}")]
    [InlineData("""{"error": "rate limited"}""")]
    [InlineData("""{"claude-x": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 1e30, "output_cost_per_token": 1}}""")]
    public async Task A_failed_or_garbled_fetch_keeps_the_previous_prices_says_so_and_waits_longer(string garbage)
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var lines = new List<string>();
        var answer = Sheet;
        var clock = new MovingClock(Now);
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, lines.Add, clock);

        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        Assert.True(catalog.ContainsKey("claude-test-9"));
        Assert.True(File.Exists(Path.Combine(dir, "prices.json")));
        var at = catalog.RefreshedAt;

        answer = garbage;
        clock.Now = Now.AddHours(1);
        var (kept, due) = await refresher.RefreshOnceAsync(state, CancellationToken.None);
        Assert.True(catalog.ContainsKey("claude-test-9"));
        Assert.Equal(at, catalog.RefreshedAt);
        Assert.Contains(lines, l => l.Contains("kept the previous prices"));
        Assert.Equal(state!.Wait, kept!.Wait);
        Assert.Equal(1, kept.Failures);
        Assert.True(PriceRefreshSchedule.Delay(kept) > PriceRefreshSchedule.Delay(state), "a failure waits longer, it does not retry at once");
        Assert.Equal(clock.Now + PriceRefreshSchedule.Delay(kept), due);
    }

    [Fact]
    public async Task A_failure_of_any_kind_never_escapes_the_refresher()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        using var http = new HttpClient(new Stub(() => throw new InvalidOperationException("odd")));
        var refresher = new PriceRefresher(Fresh(), new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now));
        var (state, due) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        Assert.NotNull(state);
        Assert.True(due > Now);
    }

    [Fact]
    public async Task The_last_good_copy_and_its_schedule_are_restored_at_start()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        using var http = new HttpClient(new Stub(() => Sheet));
        var (saved, due) = await new PriceRefresher(Fresh(), new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now))
            .RefreshOnceAsync(null, CancellationToken.None);

        var restarted = Fresh();
        var (state, restoredDue) = new PriceRefresher(restarted, new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now.AddDays(1))).Restore();

        Assert.True(restarted.ContainsKey("claude-test-9"));
        Assert.Equal(Now, restarted.RefreshedAt);
        Assert.Equal(saved!.Wait, state!.Wait);
        Assert.Equal(saved.BodyBytes, state.BodyBytes);
        Assert.Equal(saved.LastFetchAt, state.LastFetchAt);
        Assert.Equal(due, restoredDue);
    }

    [Fact]
    public void Good_rows_with_a_corrupt_schedule_are_restored_and_the_schedule_starts_afresh()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var seed = Fresh();
        seed.Refresh(PriceDatasheet.Parse(Sheet, "2026-12-14"), Now);
        File.WriteAllText(Path.Combine(dir, "prices.json"), seed.RefreshedJson());
        File.WriteAllText(Path.Combine(dir, "prices-refresh.json"), "[1,");
        using var http = new HttpClient(new Stub(() => Sheet));
        var restarted = Fresh();
        var (state, due) = new PriceRefresher(restarted, new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now)).Restore();
        Assert.True(restarted.ContainsKey("claude-test-9"));
        Assert.Null(state);
        Assert.Equal(Now, due);
    }

    [Theory]
    [InlineData("0:00:00", "2026-12-15T09:00:00.0000000+00:00")]
    [InlineData("1.00:00:00", "2126-12-15T09:00:00.0000000+00:00")]
    [InlineData("99999.00:00:00", "2026-12-15T09:00:00.0000000+00:00")]
    public void A_saved_schedule_no_timer_could_keep_is_not_trusted(string wait, string due)
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        File.WriteAllText(Path.Combine(dir, "prices-refresh.json"), $$"""{"wait": "{{wait}}", "next_due": "{{due}}"}""");
        using var http = new HttpClient(new Stub(() => Sheet));
        var (state, restoredDue) = new PriceRefresher(Fresh(), new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now)).Restore();
        Assert.Null(state);
        Assert.Equal(Now, restoredDue);
    }

    [Theory]
    [InlineData("""{"wait": "0:00:10", "next_due": "2026-12-14T09:00:10+00:00", "body_bytes": 0}""")]
    [InlineData("""{"wait": "0:00:10", "next_due": "2026-12-14T09:00:10+00:00", "body_bytes": -5}""")]
    [InlineData("""{"wait": "0:00:10", "next_due": "2026-12-14T09:00:10+00:00", "failures": -1}""")]
    public void A_saved_schedule_with_a_size_or_count_no_fetch_could_have_made_is_not_trusted(string saved)
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        File.WriteAllText(Path.Combine(dir, "prices-refresh.json"), saved);
        using var http = new HttpClient(new Stub(() => Sheet));
        var (state, _) = new PriceRefresher(Fresh(), new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now)).Restore();
        Assert.Null(state);
    }

    [Fact]
    public async Task A_huge_run_of_failures_in_a_saved_schedule_does_not_spin_the_body_cap()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        File.WriteAllText(Path.Combine(dir, "prices-refresh.json"), """{"wait": "0:00:10", "next_due": "2026-12-14T09:00:10+00:00", "body_bytes": 9, "failures": 2147483647}""");
        using var http = new HttpClient(new Stub(() => Sheet));
        var refresher = new PriceRefresher(Fresh(), new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now));
        var (state, _) = refresher.Restore();
        var done = refresher.RefreshOnceAsync(state, CancellationToken.None);
        await done;
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1e-06")]
    [InlineData("1e20")]
    public void A_saved_row_with_a_rate_no_price_can_have_is_not_restored(string input)
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var seed = Fresh();
        seed.Refresh(PriceDatasheet.Parse(Sheet, "2026-12-14"), Now);
        File.WriteAllText(Path.Combine(dir, "prices.json"), seed.RefreshedJson().Replace("\"input\": 2", $"\"input\": {(input == "0" ? "0" : input == "1e20" ? "100000000000000000000" : "-0.000001")}"));
        using var http = new HttpClient(new Stub(() => Sheet));
        var restarted = Fresh();
        var before = restarted["claude-opus-4-6"].Input;
        new PriceRefresher(restarted, new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now)).Restore();
        Assert.Equal(before, restarted["claude-opus-4-6"].Input);
        var price = restarted.TryGetValue("claude-test-9", out var p) ? p.Input : (decimal?)null;
        Assert.True(price is null or > 0 and < 1_000_000m, $"restored input {price}");
    }

    [Fact]
    public void A_key_that_is_not_valid_text_skips_its_row_and_never_the_read()
    {
        const string sheet = "{\"bad\\ud800id\": {\"mode\": \"chat\", \"source\": \"https://v.example/\", \"input_cost_per_token\": 1e-06, \"output_cost_per_token\": 1e-06}, \"fine\": {\"mode\": \"chat\", \"source\": \"https://v.example/\", \"input_cost_per_token\": 1e-06, \"output_cost_per_token\": 1e-06}}";
        Assert.Equal(["fine"], PriceDatasheet.Parse(sheet, "2026-12-14").Select(r => r.Id));
    }

    [Theory]
    [InlineData("\"input_cost_per_token_above_100k_tokens\": 0")]
    [InlineData("\"cache_creation_input_token_cost_above_1hr\": 0")]
    [InlineData("\"output_cost_per_token_above_100k_tokens\": 0")]
    public async Task A_free_long_prompt_or_hour_rate_beside_a_priced_base_is_held_back(string zeroed)
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var lines = new List<string>();
        var answer = Sheet;
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, lines.Add, new MovingClock(Now));
        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        var key = zeroed[..zeroed.IndexOf(':')];
        var priced = key.Contains("above_1hr") ? "\"cache_creation_input_token_cost_above_1hr\": 4e-06" : key.Contains("output") ? "\"output_cost_per_token_above_100k_tokens\": 2e-05" : "\"input_cost_per_token_above_100k_tokens\": 4e-06";
        answer = Sheet.Replace(priced, zeroed);
        await refresher.RefreshOnceAsync(state, CancellationToken.None);
        Assert.Contains(lines, l => l.Contains("price-held: claude-test-9"));
        Assert.Equal(2m, catalog["claude-test-9"].Input);
    }

    [Fact]
    public async Task A_new_model_with_a_free_output_is_held_back_not_assumed_free()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        using var http = new HttpClient(new Stub(() => """{"half-free": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 1e-06, "output_cost_per_token": 0}}"""));
        await new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now)).RefreshOnceAsync(null, CancellationToken.None);
        Assert.False(catalog.ContainsKey("half-free"));
    }

    [Fact]
    public async Task The_service_fetches_at_start_then_waits_for_its_due_time_until_stopped()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var lines = new List<string>();
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Log(string line)
        {
            lock (lines)
                lines.Add(line);
            if (line.Contains("priced models read"))
                read.TrySetResult();
        }
        using var http = new HttpClient(new Stub(() => Sheet));
        using var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, Log, new MovingClock(Now));
        await refresher.StartAsync(CancellationToken.None);
        await read.Task;
        await refresher.StopAsync(CancellationToken.None);

        Assert.True(catalog.ContainsKey("claude-test-9"));
        Assert.Contains(lines, l => l.Contains("first fetch from datasheet.example"));
        Assert.Single(lines, l => l.Contains("priced models read"));
    }

    [Fact]
    public async Task A_body_far_bigger_than_the_last_good_one_is_refused()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var lines = new List<string>();
        var answer = Sheet;
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, lines.Add, new MovingClock(Now));
        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        answer = Sheet + new string(' ', Sheet.Length * 4);
        await refresher.RefreshOnceAsync(state, CancellationToken.None);
        Assert.Contains(lines, l => l.Contains("kept the previous prices") && l.Contains("bytes"));
    }

    [Fact]
    public async Task A_failure_message_cannot_forge_a_log_line()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var lines = new List<string>();
        using var http = new HttpClient(new Stub(() => throw new InvalidOperationException("x\u2028price-changed: forged\u202e\n")));
        await new PriceRefresher(Fresh(), new PriceRefreshSettings("https://datasheet.example/x", dir), http, lines.Add, new MovingClock(Now)).RefreshOnceAsync(null, CancellationToken.None);
        Assert.All(lines, l => Assert.DoesNotContain(l, c => c is '\u2028' or '\u202e' or '\n'));
        Assert.DoesNotContain(lines, l => l.StartsWith("price-changed:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_cache_rate_that_falls_to_zero_or_a_new_free_model_is_held_back()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var lines = new List<string>();
        var answer = Sheet;
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, lines.Add, new MovingClock(Now));
        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        answer = Sheet.Replace("\"cache_read_input_token_cost\": 2e-07", "\"cache_read_input_token_cost\": 0")
            .Replace("\"gpt-test\": {", "\"free-new\": {\"mode\": \"chat\", \"source\": \"https://v.example/\", \"input_cost_per_token\": 0, \"output_cost_per_token\": 0}, \"gpt-test\": {");
        await refresher.RefreshOnceAsync(state, CancellationToken.None);
        Assert.Equal(0.2m, catalog["claude-test-9"].CacheRead);
        Assert.False(catalog.ContainsKey("free-new"));
        Assert.Contains(lines, l => l.Contains("price-held: free-new"));
    }

    [Fact]
    public async Task An_unreadable_saved_copy_is_a_fresh_start_not_a_crash()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        File.WriteAllText(Path.Combine(dir, "prices.json"), "{ not json");
        File.WriteAllText(Path.Combine(dir, "prices-refresh.json"), """{"wait": "x"}""");
        using var http = new HttpClient(new Stub(() => Sheet));
        var (state, due) = new PriceRefresher(Fresh(), new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, new MovingClock(Now)).Restore();
        Assert.Null(state);
        Assert.Equal(Now, due);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_row_the_datasheet_stops_listing_keeps_its_last_price_and_date()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var answer = Sheet;
        var clock = new MovingClock(Now);
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, _ => { }, clock);
        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        answer = """{"gpt-test": {"mode": "chat", "source": "https://openai.example/pricing", "input_cost_per_token": 1e-06, "output_cost_per_token": 4e-06}}""";
        clock.Now = Now.AddDays(3);
        await refresher.RefreshOnceAsync(state, CancellationToken.None);

        Assert.Equal(2m, catalog["claude-test-9"].Input);
        using var doc = System.Text.Json.JsonDocument.Parse(catalog.Json);
        var rows = doc.RootElement.GetProperty("models").EnumerateArray().ToDictionary(m => m.GetProperty("id").GetString()!);
        Assert.Equal("2026-12-14", rows["claude-test-9"].GetProperty("as_of").GetString());
        Assert.Equal("2026-12-17", rows["gpt-test"].GetProperty("as_of").GetString());
    }

    [Fact]
    public async Task A_zero_price_for_a_model_that_has_one_is_held_back()
    {
        var dir = Directory.CreateTempSubdirectory("prices").FullName;
        var catalog = Fresh();
        var lines = new List<string>();
        var answer = Sheet;
        using var http = new HttpClient(new Stub(() => answer));
        var refresher = new PriceRefresher(catalog, new PriceRefreshSettings("https://datasheet.example/x", dir), http, lines.Add, new MovingClock(Now));
        var (state, _) = await refresher.RefreshOnceAsync(null, CancellationToken.None);
        answer = Sheet.Replace("\"input_cost_per_token\": 2e-06, \"output_cost_per_token\": 1e-05", "\"input_cost_per_token\": 0, \"output_cost_per_token\": 0");
        await refresher.RefreshOnceAsync(state, CancellationToken.None);
        Assert.Equal(2m, catalog["claude-test-9"].Input);
        Assert.Contains(lines, l => l.Contains("price-held: claude-test-9"));
    }

    [Fact]
    public void A_value_no_price_can_have_skips_that_row_and_never_the_whole_read()
    {
        const string odd = """
            {
              "huge": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 1e30, "output_cost_per_token": 1},
              "overflow": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 1e23, "output_cost_per_token": 1},
              "absurd": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 5000, "output_cost_per_token": 1},
              "negative": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": -1, "output_cost_per_token": 1},
              "mode-number": {"mode": 1, "source": "https://v.example/", "input_cost_per_token": 1e-06, "output_cost_per_token": 1e-06},
              "tier-overflow": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 1e-06, "output_cost_per_token": 1e-06, "input_cost_per_token_above_99999999999999999999k_tokens": 1e-06},
              "ctrl\u0001id": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 1e-06, "output_cost_per_token": 1e-06},
              "fine": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 1e-06, "output_cost_per_token": 1e-06}
            }
            """;
        var rows = PriceDatasheet.Parse(odd, "2026-12-14");
        Assert.Equal(["fine", "tier-overflow"], rows.Select(r => r.Id).Order().ToList());
        Assert.Null(rows.Single(r => r.Id == "tier-overflow").Price.LongPrompt);
    }

    [Fact]
    public void A_provider_prefixed_id_and_a_differently_cased_id_find_the_vendors_row()
    {
        var catalog = Fresh();
        catalog.Refresh(PriceDatasheet.Parse(Sheet, "2026-12-14"), Now);
        Assert.Equal(2m, catalog["openrouter/CLAUDE-TEST-9"].Input);
        Assert.Equal(2m, catalog["Claude-Test-9"].Input);
    }

    [Fact]
    public void A_datasheet_row_for_a_model_the_seed_prices_by_pattern_is_a_change_not_a_new_model()
    {
        var catalog = Fresh();
        var before = catalog["claude-opus-4-6"];
        const string sheet = """{"claude-opus-4-6": {"mode": "chat", "source": "https://v.example/", "input_cost_per_token": 6e-06, "output_cost_per_token": 3e-05}}""";
        var change = Assert.Single(catalog.Refresh(PriceDatasheet.Parse(sheet, "2026-12-14"), Now));
        Assert.Equal(before, change.Old);
        Assert.Equal(6m, catalog["claude-opus-4-6"].Input);
    }

    [Fact]
    public void A_listener_that_throws_does_not_break_a_price_lookup()
    {
        var catalog = Fresh();
        catalog.Unknown += _ => throw new InvalidOperationException("boom");
        Assert.False(catalog.ContainsKey("brand-new-model"));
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
        var now = Now;
        var s = PriceRefreshSchedule.Next(null, changed: true, now, took);
        Assert.Equal(took, s.Wait);
        // Nothing changes at the next fetches: the wait doubles each time.
        for (var i = 0; i < 2; i++)
        {
            now += PriceRefreshSchedule.Delay(s);
            s = PriceRefreshSchedule.Next(s, changed: false, now, took);
        }
        Assert.Equal(took * 4, s.Wait);
        // A change caught after that wait sets the rhythm to that wait, however long nothing changes after it.
        now += PriceRefreshSchedule.Delay(s);
        s = PriceRefreshSchedule.Next(s, changed: true, now, took);
        Assert.Equal(took * 4, s.ChangeGap);
        for (var i = 0; i < 5; i++)
        {
            now += PriceRefreshSchedule.Delay(s);
            s = PriceRefreshSchedule.Next(s, changed: false, now, took);
        }
        Assert.Equal(took * 4, s.Wait);
    }

    [Fact]
    public void A_change_after_a_long_outage_counts_the_wait_that_was_asked_for_not_the_downtime()
    {
        var took = TimeSpan.FromSeconds(1);
        var s = PriceRefreshSchedule.Next(null, changed: false, Now, took);
        s = PriceRefreshSchedule.Next(s, changed: false, Now + s.Wait, took);
        var asked = s.Wait;
        s = PriceRefreshSchedule.Next(s, changed: true, Now.AddDays(30), took);
        Assert.Equal(asked, s.ChangeGap);
    }

    [Fact]
    public void A_fetch_is_given_twice_the_delay_just_waited_and_the_first_only_the_platform_limit()
    {
        Assert.Equal(PriceRefreshSchedule.Limit, PriceRefreshSchedule.Timeout(null));
        var s = new PriceRefreshState(TimeSpan.FromSeconds(5), null, null);
        Assert.Equal(TimeSpan.FromSeconds(10), PriceRefreshSchedule.Timeout(s));
        Assert.Equal(TimeSpan.FromSeconds(20), PriceRefreshSchedule.Timeout(s with { Failures = 1 }));
        Assert.Equal(PriceRefreshSchedule.Limit, PriceRefreshSchedule.Timeout(s with { Wait = PriceRefreshSchedule.Limit }));
    }

    [Fact]
    public void A_failure_keeps_the_rhythm_and_doubles_the_delay_and_a_success_ends_the_run_of_failures()
    {
        var took = TimeSpan.FromSeconds(2);
        var first = PriceRefreshSchedule.Failed(null, took);
        Assert.Equal(1, first.Failures);
        Assert.Equal(took * 2, PriceRefreshSchedule.Delay(first));
        var second = PriceRefreshSchedule.Failed(first, took);
        Assert.Equal(first.Wait, second.Wait);
        Assert.Equal(took * 4, PriceRefreshSchedule.Delay(second));
        Assert.Equal(0, PriceRefreshSchedule.Next(second, changed: false, Now, took).Failures);
    }

    [Fact]
    public void No_delay_goes_past_what_a_timer_takes_however_long_the_run_of_failures()
    {
        var s = new PriceRefreshState(PriceRefreshSchedule.Limit, null, null, null, int.MaxValue);
        Assert.Equal(PriceRefreshSchedule.Limit, PriceRefreshSchedule.Delay(s));
        s = PriceRefreshSchedule.Next(s with { Failures = 0 }, changed: false, Now, TimeSpan.FromSeconds(1));
        Assert.True(s.Wait <= PriceRefreshSchedule.Limit);
        Assert.True(PriceRefreshSchedule.Delay(s with { Wait = TimeSpan.FromDays(40), Failures = 9 }) <= PriceRefreshSchedule.Limit);
    }

    [Fact]
    public void A_source_that_flips_on_every_fetch_cannot_shrink_the_wait_to_nothing()
    {
        var took = TimeSpan.FromSeconds(1);
        var s = new PriceRefreshState(TimeSpan.FromHours(8), Now, TimeSpan.FromHours(8));
        for (var i = 1; i <= 6; i++)
            s = PriceRefreshSchedule.Next(s, changed: true, Now.AddSeconds(i), took);
        Assert.True(s.Wait >= TimeSpan.FromHours(8) / 64);
    }

    private sealed class Stub(Func<string> body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body()) });
    }

    private sealed class MovingClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        /// <summary>By default no timer ever fires (a wait or a fetch timeout ends only when its token is cancelled), so a test never races a real timer.</summary>
        public bool Quiet { get; init; } = true;

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            Quiet ? new NoTimer() : base.CreateTimer(callback, state, dueTime, period);

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
