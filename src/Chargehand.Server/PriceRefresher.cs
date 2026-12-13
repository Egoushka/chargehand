using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Chargehand.Modules.Ledger.Api;
using Microsoft.Extensions.Hosting;

namespace Chargehand.Server;

/// <summary>Where the price datasheet is read from and where the last good copy is kept.</summary>
/// <param name="Url">A LiteLLM-format datasheet (see <see cref="PriceDatasheet"/>).</param>
/// <param name="Directory">Holds <c>prices.json</c> (the refreshed rows) and <c>prices-refresh.json</c> (the schedule); both survive a restart.</param>
public sealed record PriceRefreshSettings(string Url, string Directory);

/// <summary>
/// Keeps <see cref="PriceCatalog.Shipped"/> current (ADR 0110, amendment): restores the last good copy at start, fetches the datasheet when the
/// schedule says so (<see cref="PriceRefreshSchedule"/>), and applies it. A fetch that fails or does not parse leaves the previous rows in force and says so
/// on the log; a row the datasheet no longer lists keeps its last known price and its old <c>as_of</c>, so a refresh only adds or changes.
/// </summary>
public sealed class PriceRefresher(PriceCatalog catalog, PriceRefreshSettings settings, HttpClient http, Action<string> log, TimeProvider? clock = null) : BackgroundService
{
    /// <summary>The public LiteLLM-format datasheet Bifrost republishes; each row carries the vendor page its price came from.</summary>
    public const string DefaultDatasheet = "https://getbifrost.ai/datasheet";

    /// <summary>One client for the process; the time a fetch may take is the caller's token, not a number here.</summary>
    internal static readonly HttpClient Http = Client();

    private static HttpClient Client()
    {
        var c = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("chargehand-price-refresh");
        return c;
    }

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private string RowsFile => Path.Combine(settings.Directory, "prices.json");
    private string StateFile => Path.Combine(settings.Directory, "prices-refresh.json");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        catalog.Unknown += id => log($"price-refresh: no price for model '{id}': its cost is unknown, not free");
        var (state, due) = Restore();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var wait = due - _clock.GetUtcNow();
                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, _clock, stoppingToken).ConfigureAwait(false);
                (state, due) = await RefreshOnceAsync(state, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>One fetch and apply; returns the schedule after it. Public to the tests so a fake clock and handler can drive it.</summary>
    internal async Task<(PriceRefreshState? State, DateTimeOffset Due)> RefreshOnceAsync(PriceRefreshState? state, CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var now = _clock.GetUtcNow();
        try
        {
            var body = await http.GetStringAsync(settings.Url, ct).ConfigureAwait(false);
            var fresh = PriceDatasheet.Parse(body, now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var kept = catalog.Refreshed.Where(r => fresh.All(f => !string.Equals(f.Id, r.Id, StringComparison.OrdinalIgnoreCase)));
            var changes = catalog.Refresh([.. fresh, .. kept], now);
            Persist();
            Report(changes, fresh.Count);
            var next = PriceRefreshSchedule.Next(state, changes.Count > 0, now, Stopwatch.GetElapsedTime(started));
            SaveState(next, now + next.Wait);
            return (next, now + next.Wait);
        }
        catch (Exception e) when (e is (HttpRequestException or JsonException or InvalidDataException or IOException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            // The previous rows stay in force; the same wait again, so a source that is down is not hammered and not given up on.
            var wait = state?.Wait ?? Stopwatch.GetElapsedTime(started);
            log($"price-refresh: kept the previous prices ({(catalog.RefreshedAt is { } at ? $"from {at:u}" : "the shipped seed only")}): {e.GetType().Name}: {e.Message}");
            return (state, now + wait);
        }
    }

    private void Report(IReadOnlyList<PriceChange> changes, int rows)
    {
        var added = changes.Count(c => c.Old is null);
        log($"price-refresh: {rows} priced models read, {added} new, {changes.Count - added} changed");
        foreach (var c in changes.Where(c => c.Old is not null))
            log($"price-changed: {c.Id} input {c.Old!.Input}->{c.New.Input} output {c.Old.Output}->{c.New.Output} cache_read {c.Old.CacheRead}->{c.New.CacheRead} (USD per million tokens)");
    }

    /// <summary>Loads the last good copy and the schedule saved with it; no copy: fetch now.</summary>
    internal (PriceRefreshState? State, DateTimeOffset Due) Restore()
    {
        try
        {
            if (File.Exists(RowsFile))
            {
                var rows = PriceCatalog.ReadSourced(File.ReadAllText(RowsFile), out var at);
                catalog.Refresh(rows, at ?? _clock.GetUtcNow());
                log($"price-refresh: restored {rows.Count} prices from {at:u}");
            }
            if (File.Exists(StateFile))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(StateFile));
                var r = doc.RootElement;
                var state = new PriceRefreshState(TimeSpan.FromSeconds(r.GetProperty("wait_seconds").GetDouble()), Date(r, "last_change_at"),
                    r.TryGetProperty("change_gap_seconds", out var g) && g.ValueKind == JsonValueKind.Number ? TimeSpan.FromSeconds(g.GetDouble()) : null);
                return (state, Date(r, "next_due") ?? _clock.GetUtcNow());
            }
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or FormatException or KeyNotFoundException)
        {
            log($"price-refresh: the saved copy is unreadable, fetching afresh: {e.Message}");
        }
        return (null, _clock.GetUtcNow());
    }

    private static DateTimeOffset? Date(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? DateTimeOffset.Parse(v.GetString()!, CultureInfo.InvariantCulture) : null;

    private void Persist()
    {
        Directory.CreateDirectory(settings.Directory);
        Replace(RowsFile, catalog.RefreshedJson());
    }

    private void SaveState(PriceRefreshState s, DateTimeOffset due)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("wait_seconds", s.Wait.TotalSeconds);
            if (s.LastChangeAt is { } l)
                w.WriteString("last_change_at", l.ToString("O", CultureInfo.InvariantCulture));
            if (s.ChangeGap is { } g)
                w.WriteNumber("change_gap_seconds", g.TotalSeconds);
            w.WriteString("next_due", due.ToString("O", CultureInfo.InvariantCulture));
            w.WriteEndObject();
        }
        Replace(StateFile, System.Text.Encoding.UTF8.GetString(ms.ToArray()));
    }

    private static void Replace(string path, string text)
    {
        var tmp = path + ".new";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}
